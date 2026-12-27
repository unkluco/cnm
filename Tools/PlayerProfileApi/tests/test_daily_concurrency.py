"""Concurrent SQLite WAL load test for Daily Run submit and leaderboard endpoints."""

from __future__ import annotations

from concurrent.futures import ThreadPoolExecutor, as_completed
from datetime import datetime, timezone
import os
import sys
import tempfile
import threading
import time

_API_ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
if _API_ROOT not in sys.path:
    sys.path.insert(0, _API_ROOT)

from fastapi.testclient import TestClient

from app.adafruit import AdafruitIOClient
from app.config import Settings
from app.main import create_app
from app.rate_limit import LoginRateLimiter
from app.replay import (
    CURRENT_FORMAT_VERSION,
    EVENT_BOSS_DEFEATED,
    EVENT_ENEMY_DEFEATED,
    EVENT_ROOM_CLEARED,
    EVENT_ROOM_ENTERED,
    EVENT_RUN_ENDED,
    EVENT_RUN_START,
    compute_checkpoint_hash,
    compute_final_digest,
    compute_genesis_hash,
    derive_daily_seed,
)
from app.security import create_access_token, hash_password

TARGET_DAY = "2026-12-20"


def _build_replay(utc_day: str, score: int, end_tick: int, rng_cursor: int, enemy_kills: int = 0) -> dict:
    seed = derive_daily_seed(utc_day)
    clear_tick = max(15, end_tick - 5)
    events = [
        {"tick": 0, "kind": EVENT_RUN_START, "arg0": 0, "arg1": 0},
        {"tick": 5, "kind": EVENT_ROOM_ENTERED, "arg0": 0, "arg1": 0},
    ]
    for k in range(enemy_kills):
        events.append({"tick": 6 + (k % max(1, clear_tick - 9)), "kind": EVENT_ENEMY_DEFEATED, "arg0": k + 1, "arg1": 1})
    events.extend([
        {"tick": clear_tick - 2, "kind": EVENT_BOSS_DEFEATED, "arg0": 1, "arg1": 0},
        {"tick": clear_tick, "kind": EVENT_ROOM_CLEARED, "arg0": 0, "arg1": score},
        {"tick": end_tick, "kind": EVENT_RUN_ENDED, "arg0": 1, "arg1": score},
    ])
    prev_hash = compute_genesis_hash(CURRENT_FORMAT_VERSION, utc_day, seed)
    rolling = compute_checkpoint_hash(prev_hash, clear_tick, 0, 90, score, rng_cursor)
    checkpoints = [
        {
            "tick": clear_tick,
            "roomIndex": 0,
            "hp": 90,
            "score": score,
            "rngCursor": rng_cursor,
            "rollingHash": rolling,
        }
    ]
    final_digest = compute_final_digest(rolling, len(events), end_tick)
    return {
        "formatVersion": CURRENT_FORMAT_VERSION,
        "gameVersion": "1.0.0",
        "saveVersion": 1,
        "utcDay": utc_day,
        "seed": seed,
        "isDailyRun": True,
        "events": events,
        "checkpoints": checkpoints,
        "finalDigest": final_digest,
    }


def _percentile(values: list[float], pct: float) -> float:
    ordered = sorted(values)
    idx = min(len(ordered) - 1, max(0, int(round((pct / 100.0) * (len(ordered) - 1)))))
    return ordered[idx]


def test_daily_sqlite_wal_60_concurrent_ops() -> None:
    with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmpdir:
        settings = Settings(
            ADAFRUIT_IO_USERNAME="",
            ADAFRUIT_IO_KEY="",
            JWT_SECRET="concurrency-test-jwt-secret-key-at-least-32-chars",
            ACCESS_TOKEN_TTL_SECONDS=3600,
            SQLITE_DB_PATH=os.path.join(tmpdir, "daily_load.db"),
        )
        aio = AdafruitIOClient(
            username="",
            api_key="",
            base_url=settings.adafruit_io_base_url,
            timeout_seconds=1.0,
            configured=False,
        )
        app = create_app(
            custom_settings=settings,
            custom_adafruit=aio,
            custom_rate_limiter=LoginRateLimiter(50, 60),
            utc_now_provider=lambda: datetime(2026, 12, 20, 12, 0, 0, tzinfo=timezone.utc),
        )

        # Register 10 distinct players and build deterministic best/lower/duplicate runs.
        players: list[dict] = []
        expected_bests: dict[str, tuple[int, int]] = {}
        for i in range(10):
            pid = f"load_p_{i:02d}"
            record = app.state.container.db.create_player(
                player_id=pid,
                username=f"load_user_{i:02d}",
                display_name=f"Player {i:02d}",
                password_hash=hash_password("StrongPass123!"),
                feed_key=f"light-souls-{pid}",
            )
            token, _ = create_access_token(
                player_id=record.player_id,
                username=record.username,
                ttl_seconds=3600,
                secret=settings.jwt_secret,
            )
            base_kills = i
            best_kills = i + 4
            # Server-recomputed score: 100 (room) + 25*kills + 500 (boss) + 300 (victory) + 90 (hp)
            base_score = 990 + base_kills * 25
            base_tick = 120 - (i % 5) * 5
            best_score = 990 + best_kills * 25
            best_tick = base_tick - 10
            expected_bests[pid] = (best_score, best_tick)
            players.append(
                {
                    "player_id": pid,
                    "headers": {"Authorization": f"Bearer {token}"},
                    "initial": _build_replay(TARGET_DAY, base_score, base_tick, 100 + i, enemy_kills=base_kills),
                    "better": _build_replay(TARGET_DAY, best_score, best_tick, 200 + i, enemy_kills=best_kills),
                }
            )

        # Build exactly 60 mixed operations:
        # 10 initial + 10 better (PB) + 20 duplicate retries + 20 leaderboard GETs = 60 ops.
        ops: list[tuple[str, dict | None, dict | None, str | None]] = []
        for p in players:
            ops.append(("submit", p["headers"], p["initial"], p["initial"]["finalDigest"]))
            ops.append(("submit", p["headers"], p["better"], p["better"]["finalDigest"]))
            ops.append(("submit", p["headers"], p["initial"], p["initial"]["finalDigest"]))
            ops.append(("submit", p["headers"], p["better"], p["better"]["finalDigest"]))
            ops.append(("leaderboard", None, None, None))
            ops.append(("leaderboard", None, None, None))
        assert len(ops) == 60

        local_state = threading.local()

        def get_client() -> TestClient:
            client = getattr(local_state, "client", None)
            if client is None:
                client = TestClient(app, raise_server_exceptions=False)
                local_state.client = client
            return client

        def run_op(op: tuple[str, dict | None, dict | None, str | None]) -> dict:
            kind, headers, payload, digest = op
            client = get_client()
            start = time.perf_counter()
            if kind == "submit":
                resp = client.post("/v1/daily/submit", headers=headers, json=payload)
            else:
                resp = client.get(f"/v1/daily/leaderboard?utcDay={TARGET_DAY}&limit=20")
            elapsed_ms = (time.perf_counter() - start) * 1000.0
            body = resp.json() if resp.headers.get("content-type", "").startswith("application/json") else {}
            return {
                "kind": kind,
                "status": resp.status_code,
                "elapsed_ms": elapsed_ms,
                "digest": digest,
                "body": body,
                "text": resp.text,
            }

        results: list[dict] = []
        with ThreadPoolExecutor(max_workers=12) as pool:
            futures = [pool.submit(run_op, op) for op in ops]
            for fut in as_completed(futures):
                results.append(fut.result())

        latencies = [r["elapsed_ms"] for r in results]
        errors = [
            r
            for r in results
            if r["status"] >= 500 or "database is locked" in r["text"].lower() or r["status"] != 200
        ]
        p50 = _percentile(latencies, 50)
        p95 = _percentile(latencies, 95)
        print(f"[SQLITE_LOAD] ops={len(results)} p50={p50:.1f}ms p95={p95:.1f}ms errors={len(errors)}")

        assert len(errors) == 0, f"Unexpected errors under load: {errors[:3]}"

        # Verify 100% idempotency per unique digest: exactly one non-duplicate and one duplicate.
        by_digest: dict[str, list[dict]] = {}
        for r in results:
            if r["kind"] == "submit":
                assert r["body"].get("accepted") is True, f"Rejected replay: {r['body']}"
                by_digest.setdefault(r["digest"], []).append(r["body"])

        assert len(by_digest) == 20
        for digest, responses in by_digest.items():
            assert len(responses) == 2, f"Expected 2 submissions for digest {digest}"
            dup_flags = sorted(bool(item["duplicate"]) for item in responses)
            assert dup_flags == [False, True], f"Non-idempotent flags for {digest}: {dup_flags}"

        # Verify final leaderboard has exact 10 rows in exact score DESC, ticks ASC, submitted_at ASC order.
        with TestClient(app) as final_client:
            lb_resp = final_client.get(f"/v1/daily/leaderboard?utcDay={TARGET_DAY}&limit=20")
            assert lb_resp.status_code == 200
            entries = lb_resp.json()["entries"]

        assert len(entries) == 10
        for entry in entries:
            pid = entry["playerId"]
            assert (entry["bestScore"], entry["bestTicks"]) == expected_bests[pid], (
                f"Wrong PB for {pid}: got {(entry['bestScore'], entry['bestTicks'])}, "
                f"expected {expected_bests[pid]}"
            )

        sort_keys = [(-e["bestScore"], e["bestTicks"], e["submittedAt"]) for e in entries]
        assert sort_keys == sorted(sort_keys), f"Leaderboard ordering mismatch: {sort_keys}"
        assert [e["rank"] for e in entries] == list(range(1, 11))
