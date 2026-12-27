"""Pytest suite for /v1/daily/submit and /v1/daily/leaderboard endpoints."""

from __future__ import annotations

import copy
from datetime import datetime, timezone
import os
import sys
import tempfile

import pytest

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

DAY_A = "2026-12-20"
DAY_B = "2026-12-21"


def build_replay(
    utc_day: str = DAY_A,
    score: int = 250,
    end_tick: int = 40,
    rng_cursor: int = 42,
    hp: int = 90,
    enemy_kills: int = 0,
) -> dict:
    seed = derive_daily_seed(utc_day)
    clear_tick = max(15, end_tick - 5)
    events = [
        {"tick": 0, "kind": EVENT_RUN_START, "arg0": 0, "arg1": 0},
        {"tick": 5, "kind": EVENT_ROOM_ENTERED, "arg0": 0, "arg1": 0},
    ]
    for i in range(enemy_kills):
        events.append({"tick": 6 + (i % max(1, clear_tick - 9)), "kind": EVENT_ENEMY_DEFEATED, "arg0": i + 1, "arg1": 1})
    events.extend([
        {"tick": clear_tick - 2, "kind": EVENT_BOSS_DEFEATED, "arg0": 1, "arg1": 0},
        {"tick": clear_tick, "kind": EVENT_ROOM_CLEARED, "arg0": 0, "arg1": score},
        {"tick": end_tick, "kind": EVENT_RUN_ENDED, "arg0": 1, "arg1": score},
    ])
    prev_hash = compute_genesis_hash(CURRENT_FORMAT_VERSION, utc_day, seed)
    rolling = compute_checkpoint_hash(prev_hash, clear_tick, 0, hp, score, rng_cursor)
    checkpoints = [
        {
            "tick": clear_tick,
            "roomIndex": 0,
            "hp": hp,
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


def make_env(tmpdir: str, server_day: str = DAY_B):
    settings = Settings(
        ADAFRUIT_IO_USERNAME="",
        ADAFRUIT_IO_KEY="",
        JWT_SECRET="unit-test-jwt-secret-key-at-least-32-chars",
        ACCESS_TOKEN_TTL_SECONDS=3600,
        SQLITE_DB_PATH=os.path.join(tmpdir, "daily_lb.db"),
    )
    aio = AdafruitIOClient(
        username="",
        api_key="",
        base_url=settings.adafruit_io_base_url,
        timeout_seconds=1.0,
        configured=False,
    )
    fixed_dt = datetime.fromisoformat(f"{server_day}T12:00:00+00:00")
    app = create_app(
        custom_settings=settings,
        custom_adafruit=aio,
        custom_rate_limiter=LoginRateLimiter(10, 60),
        utc_now_provider=lambda: fixed_dt,
    )

    def add_player(player_id: str, username: str, display_name: str) -> dict[str, str]:
        player = app.state.container.db.create_player(
            player_id=player_id,
            username=username,
            display_name=display_name,
            password_hash=hash_password("StrongPass123!"),
            feed_key=f"light-souls-{player_id}",
        )
        token, _ = create_access_token(
            player_id=player.player_id,
            username=player.username,
            ttl_seconds=3600,
            secret=settings.jwt_secret,
        )
        return {"Authorization": f"Bearer {token}"}

    return app, add_player


def test_submit_requires_bearer_token() -> None:
    with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmpdir:
        app, _ = make_env(tmpdir)
        with TestClient(app) as client:
            resp = client.post("/v1/daily/submit", json=build_replay())
            assert resp.status_code == 401


def test_personal_best_idempotency_and_cross_player_conflict() -> None:
    with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmpdir:
        app, add_player = make_env(tmpdir)
        p1_headers = add_player("ply_1", "runner1", "Runner One")
        p2_headers = add_player("ply_2", "runner2", "Runner Two")

        with TestClient(app) as client:
            # 1 room(100) + 4 enemies(100) + 1 boss(500) + victory(300) + hp 90 = 1090
            # Client claims 300, server stores authoritative computedScore = 1090
            first_payload = build_replay(score=300, end_tick=50, rng_cursor=1, enemy_kills=4)
            r1 = client.post("/v1/daily/submit", headers=p1_headers, json=first_payload)
            assert r1.status_code == 200
            b1 = r1.json()
            assert b1["accepted"] is True
            assert b1["rank"] == 1
            assert b1["isPersonalBest"] is True
            assert b1["duplicate"] is False
            assert b1["computedScore"] == 1090
            assert b1["score"] == 1090
            assert b1["bestScore"] == 1090
            assert b1["bestTicks"] == 50
            assert b1["experimental"] is True
            assert b1["verificationMode"] == "experimental_server_recomputed"
            assert b1["serverUtcDay"] == DAY_B

            # Lower computed score (0 enemies -> 990) must NOT overwrite personal best (1090).
            lower_payload = build_replay(score=1500, end_tick=30, rng_cursor=2, enemy_kills=0)
            r2 = client.post("/v1/daily/submit", headers=p1_headers, json=lower_payload)
            assert r2.status_code == 200
            b2 = r2.json()
            assert b2["accepted"] is True
            assert b2["isPersonalBest"] is False
            assert b2["duplicate"] is False
            assert b2["computedScore"] == 990
            assert b2["bestScore"] == 1090
            assert b2["bestTicks"] == 50

            # Equal computed score (1090) with fewer ticks (35) MUST overwrite personal best.
            faster_payload = build_replay(score=300, end_tick=35, rng_cursor=3, enemy_kills=4)
            r3 = client.post("/v1/daily/submit", headers=p1_headers, json=faster_payload)
            assert r3.status_code == 200
            b3 = r3.json()
            assert b3["accepted"] is True
            assert b3["isPersonalBest"] is True
            assert b3["duplicate"] is False
            assert b3["bestScore"] == 1090
            assert b3["bestTicks"] == 35

            # Exact duplicate retry is idempotent.
            r_dup = client.post("/v1/daily/submit", headers=p1_headers, json=faster_payload)
            assert r_dup.status_code == 200
            b_dup = r_dup.json()
            assert b_dup["accepted"] is True
            assert b_dup["duplicate"] is True
            assert b_dup["isPersonalBest"] is False
            assert b_dup["bestScore"] == 1090
            assert b_dup["bestTicks"] == 35
            assert b_dup["rank"] == 1

            # Cross-player reuse of same finalDigest returns 409.
            r_conflict = client.post("/v1/daily/submit", headers=p2_headers, json=faster_payload)
            assert r_conflict.status_code == 409


def test_tampered_replay_rejected_and_not_stored() -> None:
    with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmpdir:
        app, add_player = make_env(tmpdir)
        headers = add_player("ply_t", "tamper", "Tamper")

        with TestClient(app) as client:
            tampered = copy.deepcopy(build_replay(score=500, end_tick=40))
            tampered["checkpoints"][0]["score"] += 1

            resp = client.post("/v1/daily/submit", headers=headers, json=tampered)
            assert resp.status_code == 200
            assert resp.json()["accepted"] is False

            lb = client.get(f"/v1/daily/leaderboard?utcDay={DAY_A}")
            assert lb.status_code == 200
            assert lb.json()["totalEntries"] == 0
            assert lb.json()["entries"] == []


def test_leaderboard_tie_breaking_day_isolation_and_query_validation() -> None:
    with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmpdir:
        app, add_player = make_env(tmpdir)
        p1 = add_player("ply_a", "alpha", "Alpha")
        p2 = add_player("ply_b", "bravo", "Bravo")
        p3 = add_player("ply_c", "charlie", "Charlie")
        p4 = add_player("ply_d", "delta", "Delta")

        with TestClient(app) as client:
            # p1: 0 enemies -> 990 / 60 (slower)
            # p2: 0 enemies -> 990 / 45 (faster -> beats p1)
            # p3: 4 enemies -> 1090 / 90 (highest computed score -> rank 1)
            # p4: 0 enemies -> 990 / 45 (same score & ticks as p2, submitted later -> behind p2)
            assert client.post("/v1/daily/submit", headers=p1, json=build_replay(DAY_A, 400, 60, 10, enemy_kills=0)).status_code == 200
            assert client.post("/v1/daily/submit", headers=p2, json=build_replay(DAY_A, 400, 45, 11, enemy_kills=0)).status_code == 200
            assert client.post("/v1/daily/submit", headers=p3, json=build_replay(DAY_A, 500, 90, 12, enemy_kills=4)).status_code == 200
            assert client.post("/v1/daily/submit", headers=p4, json=build_replay(DAY_A, 400, 45, 13, enemy_kills=0)).status_code == 200

            # Separate UTC day must stay isolated.
            assert client.post("/v1/daily/submit", headers=p1, json=build_replay(DAY_B, 999, 20, 99, enemy_kills=2)).status_code == 200

            # Ensure tie order between p2 and p4 has deterministic earlier submitted_at for p2.
            lb_a = client.get(f"/v1/daily/leaderboard?utcDay={DAY_A}")
            assert lb_a.status_code == 200
            body_a = lb_a.json()
            assert body_a["utcDay"] == DAY_A
            assert body_a["experimental"] is True
            assert body_a["verificationMode"] == "experimental_server_recomputed"
            assert body_a["serverUtcDay"] == DAY_B
            assert body_a["totalEntries"] == 4
            assert [e["playerId"] for e in body_a["entries"]] == ["ply_c", "ply_b", "ply_d", "ply_a"]
            assert [e["rank"] for e in body_a["entries"]] == [1, 2, 3, 4]

            lb_limited = client.get(f"/v1/daily/leaderboard?utcDay={DAY_A}&limit=2")
            assert lb_limited.status_code == 200
            assert len(lb_limited.json()["entries"]) == 2

            lb_b = client.get(f"/v1/daily/leaderboard?utcDay={DAY_B}")
            assert lb_b.status_code == 200
            assert [e["playerId"] for e in lb_b.json()["entries"]] == ["ply_a"]

            # Query bounds and utcDay validation.
            assert client.get(f"/v1/daily/leaderboard?utcDay={DAY_A}&limit=0").status_code == 422
            assert client.get(f"/v1/daily/leaderboard?utcDay={DAY_A}&limit=101").status_code == 422
            assert client.get("/v1/daily/leaderboard?utcDay=2026-13-01").status_code == 422
            assert client.get("/v1/daily/leaderboard?utcDay=not-a-date").status_code == 422
