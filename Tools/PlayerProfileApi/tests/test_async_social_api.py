"""Tests for async social endpoints (daily ghosts & fallen gravestones) including SQLite WAL concurrency."""

from __future__ import annotations

import base64
from concurrent.futures import ThreadPoolExecutor, as_completed
from datetime import datetime, timedelta, timezone
import os
import sys
import tempfile
import threading

_API_ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
if _API_ROOT not in sys.path:
    sys.path.insert(0, _API_ROOT)

from fastapi.testclient import TestClient

from app.adafruit import AdafruitIOClient
from app.config import Settings
from app.main import create_app
from app.rate_limit import LoginRateLimiter
from app.security import create_access_token, hash_password


def _make_ghost_b64(tag: int = 1, body_len: int = 64) -> str:
    header = b"LSEC" + bytes([1, 0, 0, 0]) + tag.to_bytes(4, "little") + b"\x00" * 12
    raw = header + bytes([tag % 256]) * body_len
    return base64.b64encode(raw).decode("ascii")


def _build_app(tmpdir: str, social_max_writes: int = 100):
    settings = Settings(
        ADAFRUIT_IO_USERNAME="",
        ADAFRUIT_IO_KEY="",
        JWT_SECRET="async-social-test-secret-key-at-least-32-chars",
        ACCESS_TOKEN_TTL_SECONDS=3600,
        SQLITE_DB_PATH=os.path.join(tmpdir, "social.db"),
    )
    aio = AdafruitIOClient(
        username="",
        api_key="",
        base_url=settings.adafruit_io_base_url,
        timeout_seconds=1.0,
        configured=False,
    )
    return create_app(
        custom_settings=settings,
        custom_adafruit=aio,
        custom_rate_limiter=LoginRateLimiter(50, 60),
        custom_social_rate_limiter=LoginRateLimiter(social_max_writes, 60),
    ), settings


def _register_token(app, settings, idx: int) -> tuple[str, dict[str, str]]:
    pid = f"soc_p_{idx:02d}"
    rec = app.state.container.db.create_player(
        player_id=pid,
        username=f"soc_user_{idx:02d}",
        display_name=f"Soul {idx:02d}",
        password_hash=hash_password("StrongPass123!"),
        feed_key=f"light-souls-{pid}",
    )
    token, _ = create_access_token(
        player_id=rec.player_id,
        username=rec.username,
        ttl_seconds=3600,
        secret=settings.jwt_secret,
    )
    return pid, {"Authorization": f"Bearer {token}"}


def test_daily_ghosts_top5_retention_validation_and_rate_limit() -> None:
    with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmpdir:
        app, settings = _build_app(tmpdir, social_max_writes=10)
        seed = 20261227
        with TestClient(app) as client:
            tokens = [_register_token(app, settings, i) for i in range(8)]
            for i, (_, headers) in enumerate(tokens):
                resp = client.post(
                    f"/v1/ghosts/daily/{seed}",
                    headers=headers,
                    json={
                        "score": 1000 + i * 100,
                        "durationMs": 90000 - i * 1000,
                        "payloadBase64": _make_ghost_b64(i + 1),
                    },
                )
                assert resp.status_code == 200, resp.text

            get_resp = client.get(f"/v1/ghosts/daily/{seed}?limit=5")
            assert get_resp.status_code == 200
            ghosts = get_resp.json()["ghosts"]
            assert len(ghosts) == 5
            assert [g["score"] for g in ghosts] == [1700, 1600, 1500, 1400, 1300]
            assert [g["rank"] for g in ghosts] == [1, 2, 3, 4, 5]

            # Oversize payload -> 413
            _, h0 = tokens[0]
            big_b64 = base64.b64encode(b"X" * 13000).decode("ascii")
            resp_413 = client.post(
                f"/v1/ghosts/daily/{seed}",
                headers=h0,
                json={"score": 500, "durationMs": 10000, "payloadBase64": big_b64},
            )
            assert resp_413.status_code == 413

            # Forbidden PII/stroke field -> 422
            resp_pii = client.post(
                f"/v1/ghosts/daily/{seed}",
                headers=h0,
                json={
                    "score": 500,
                    "durationMs": 10000,
                    "payloadBase64": _make_ghost_b64(99),
                    "rawStrokes": [[1, 2]],
                },
            )
            assert resp_pii.status_code == 422

            # Invalid base64 -> 422
            resp_bad_b64 = client.post(
                f"/v1/ghosts/daily/{seed}",
                headers=h0,
                json={"score": 500, "durationMs": 10000, "payloadBase64": "not-valid-base64!!!"},
            )
            assert resp_bad_b64.status_code == 422

            # Valid base64 >= 24 bytes without LSEC magic header -> 422
            no_magic_b64 = base64.b64encode(b"NOPE" + b"\x00" * 32).decode("ascii")
            resp_no_magic = client.post(
                f"/v1/ghosts/daily/{seed}",
                headers=h0,
                json={"score": 500, "durationMs": 10000, "payloadBase64": no_magic_b64},
            )
            assert resp_no_magic.status_code == 422

            # TTL pruning hides expired rows.
            future = datetime.now(timezone.utc) + timedelta(days=10)
            assert app.state.container.db.get_daily_ghosts(seed, limit=5, now_utc=future) == []

        # Rate limiter triggers 429 on excessive uploads.
        app_rl, settings_rl = _build_app(tmpdir + "_rl", social_max_writes=2)
        with TestClient(app_rl) as client_rl:
            _, h = _register_token(app_rl, settings_rl, 1)
            payload = {"score": 100, "durationMs": 5000, "payloadBase64": _make_ghost_b64(1)}
            assert client_rl.post(f"/v1/ghosts/daily/{seed}", headers=h, json=payload).status_code == 200
            assert client_rl.post(f"/v1/ghosts/daily/{seed}", headers=h, json=payload).status_code == 200
            assert client_rl.post(f"/v1/ghosts/daily/{seed}", headers=h, json=payload).status_code == 429


def test_gravestones_random_sampling_zero_pii_and_ttl() -> None:
    with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmpdir:
        app, settings = _build_app(tmpdir)
        with TestClient(app) as client:
            _, headers = _register_token(app, settings, 1)
            for i in range(6):
                resp = client.post(
                    "/v1/gravestones/dungeon/crypt_alpha",
                    headers=headers,
                    json={
                        "epitaphCode": "guardian_fall",
                        "causeCode": "boss_strike",
                        "floorDepth": i + 1,
                        "roomIndex": i,
                        "posX": float(i),
                        "posZ": -float(i),
                        "dominantGlyph": "flame",
                    },
                )
                assert resp.status_code == 200, resp.text
                body = resp.json()["gravestone"]
                assert "playerId" not in body
                assert "username" not in body

            get_resp = client.get("/v1/gravestones/dungeon/crypt_alpha?limit=3")
            assert get_resp.status_code == 200
            data = get_resp.json()
            assert data["totalReturned"] == 3
            assert len(data["gravestones"]) == 3
            for item in data["gravestones"]:
                assert "playerId" not in item
                assert "username" not in item

            # Reject unknown epitaphCode and PII keys.
            bad_code = client.post(
                "/v1/gravestones/dungeon/crypt_alpha",
                headers=headers,
                json={
                    "epitaphCode": "custom_free_text",
                    "causeCode": "boss_strike",
                    "floorDepth": 1,
                    "roomIndex": 0,
                    "posX": 0.0,
                    "posZ": 0.0,
                    "dominantGlyph": "slash",
                },
            )
            assert bad_code.status_code == 422

            bad_pii = client.post(
                "/v1/gravestones/dungeon/crypt_alpha",
                headers=headers,
                json={
                    "epitaphCode": "ink_spent",
                    "causeCode": "enemy_swarm",
                    "floorDepth": 1,
                    "roomIndex": 0,
                    "posX": 0.0,
                    "posZ": 0.0,
                    "dominantGlyph": "slash",
                    "email": "a@b.com",
                },
            )
            assert bad_pii.status_code == 422

            # Oversize gravestone body -> 413
            oversize = {
                "epitaphCode": "ink_spent",
                "causeCode": "enemy_swarm",
                "floorDepth": 1,
                "roomIndex": 0,
                "posX": 0.0,
                "posZ": 0.0,
                "dominantGlyph": "slash",
                "pad": "x" * 2500,
            }
            assert client.post("/v1/gravestones/dungeon/crypt_alpha", headers=headers, json=oversize).status_code == 413

            # TTL pruning hides expired gravestones.
            future = datetime.now(timezone.utc) + timedelta(days=5)
            assert app.state.container.db.get_random_gravestones("crypt_alpha", limit=3, now_utc=future) == []


def test_async_social_sqlite_wal_concurrent_load() -> None:
    with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmpdir:
        app, settings = _build_app(tmpdir, social_max_writes=200)
        seed = 20261228
        players = [_register_token(app, settings, i) for i in range(10)]
        ops: list[tuple[str, dict[str, str] | None, dict | None]] = []
        for i, (_, headers) in enumerate(players):
            ops.append((
                "post_ghost",
                headers,
                {"score": 1000 + i * 50, "durationMs": 60000 - i * 500, "payloadBase64": _make_ghost_b64(i + 1)},
            ))
            ops.append(("get_ghost", None, None))
            ops.append((
                "post_grave",
                headers,
                {
                    "epitaphCode": "last_stand",
                    "causeCode": "enemy_swarm",
                    "floorDepth": 1 + (i % 5),
                    "roomIndex": i % 4,
                    "posX": float(i),
                    "posZ": float(-i),
                    "dominantGlyph": "lightning",
                },
            ))
            ops.append(("get_grave", None, None))
            ops.append(("get_ghost", None, None))
            ops.append(("get_grave", None, None))

        assert len(ops) == 60
        local = threading.local()

        def get_client() -> TestClient:
            c = getattr(local, "client", None)
            if c is None:
                c = TestClient(app, raise_server_exceptions=False)
                local.client = c
            return c

        def run_op(op):
            kind, headers, body = op
            c = get_client()
            if kind == "post_ghost":
                r = c.post(f"/v1/ghosts/daily/{seed}", headers=headers, json=body)
            elif kind == "get_ghost":
                r = c.get(f"/v1/ghosts/daily/{seed}?limit=5")
            elif kind == "post_grave":
                r = c.post("/v1/gravestones/dungeon/ember_hall", headers=headers, json=body)
            else:
                r = c.get("/v1/gravestones/dungeon/ember_hall?limit=3")
            return r.status_code, r.text

        with ThreadPoolExecutor(max_workers=12) as pool:
            results = [f.result() for f in as_completed([pool.submit(run_op, op) for op in ops])]

        bad = [r for r in results if r[0] != 200 or "database is locked" in r[1].lower()]
        print(f"[SOCIAL_WAL_LOAD] ops={len(results)} errors={len(bad)}")
        assert len(bad) == 0, bad[:3]

        with TestClient(app) as client:
            ghosts = client.get(f"/v1/ghosts/daily/{seed}?limit=5").json()["ghosts"]
            assert len(ghosts) == 5
            assert [g["score"] for g in ghosts] == [1450, 1400, 1350, 1300, 1250]
            graves = client.get("/v1/gravestones/dungeon/ember_hall?limit=3").json()["gravestones"]
            assert len(graves) == 3
