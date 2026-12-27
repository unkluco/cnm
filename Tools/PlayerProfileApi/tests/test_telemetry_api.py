from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import secrets

import pytest
from fastapi.testclient import TestClient

from app.config import Settings
from app.main import create_app
from app.rate_limit import LoginRateLimiter


def _make_app(tmp_path: Path):
    settings = Settings(
        _env_file=None,
        JWT_SECRET=secrets.token_urlsafe(48),
        SQLITE_DB_PATH=str(tmp_path / "telemetry.db"),
    )
    return create_app(custom_settings=settings)


def test_telemetry_batch_ingestion_and_summary(tmp_path: Path) -> None:
    app = _make_app(tmp_path)
    with TestClient(app) as client:
        batch = {
            "sessionId": "sess-alpha",
            "clientVersion": "1.0.0",
            "events": [
                {"eventType": "session_start", "status": "ok"},
                {"eventType": "rune_cast", "status": "Accepted", "metricMs": 14.2},
                {"eventType": "rune_cast", "status": "BelowThreshold", "metricMs": 0.4},
                {"eventType": "room_cleared", "status": "ok"},
                {"eventType": "boss_defeated", "status": "ok"},
                {"eventType": "player_died", "status": "defeat"},
                {"eventType": "daily_completed", "status": "victory"},
                {"eventType": "crash_breadcrumb", "status": "Error", "detail": "sample"},
            ],
        }
        res = client.post("/v1/telemetry/events", json=batch)
        assert res.status_code == 200
        assert res.headers.get("cache-control") == "no-store"
        assert res.json()["accepted"] == 8

        summary = client.get("/v1/telemetry/summary?days=7")
        assert summary.status_code == 200
        assert summary.headers.get("cache-control") == "no-store"
        data = summary.json()
        assert data["totalEvents"] == 8
        assert data["uniqueSessions"] == 1
        assert data["runeCastByStatus"] == {"Accepted": 1, "BelowThreshold": 1}
        assert data["roomsCleared"] == 1
        assert data["bossesDefeated"] == 1
        assert data["playerDeaths"] == 1
        assert data["dailyCompleted"] == 1
        assert data["crashBreadcrumbs"] == 1


def test_telemetry_rejects_oversized_excess_events_unknown_type_and_pii(tmp_path: Path) -> None:
    app = _make_app(tmp_path)
    with TestClient(app) as client:
        oversized = '{"sessionId":"s","events":[{"eventType":"session_start","detail":"' + ("x" * 33000) + '"}]}'
        r413 = client.post("/v1/telemetry/events", content=oversized, headers={"Content-Type": "application/json"})
        assert r413.status_code == 413

        too_many = {
            "sessionId": "s",
            "events": [{"eventType": "rune_cast", "status": "Accepted"} for _ in range(51)],
        }
        r_many = client.post("/v1/telemetry/events", json=too_many)
        assert r_many.status_code == 422

        bad_type = {
            "sessionId": "s",
            "events": [{"eventType": "raw_keylogger"}],
        }
        r_type = client.post("/v1/telemetry/events", json=bad_type)
        assert r_type.status_code == 422

        pii = {
            "sessionId": "s",
            "events": [{"eventType": "rune_cast", "points": [[0.1, 0.2]]}],
        }
        r_pii = client.post("/v1/telemetry/events", json=pii)
        assert r_pii.status_code == 422
        assert r_pii.json()["error"]["code"] == "TELEMETRY_PII_REJECTED"


def test_telemetry_sqlite_wal_40_concurrent_batches(tmp_path: Path) -> None:
    app = _make_app(tmp_path)
    with TestClient(app) as client:
        def _send(i: int) -> int:
            r = client.post(
                "/v1/telemetry/events",
                json={
                    "sessionId": f"sess-{i % 5}",
                    "events": [{"eventType": "rune_cast", "status": "Accepted", "metricMs": 12.0}],
                },
            )
            return r.status_code

        with ThreadPoolExecutor(max_workers=8) as pool:
            statuses = list(pool.map(_send, range(40)))

        assert all(code == 200 for code in statuses), f"Unexpected codes: {statuses}"
        summary = client.get("/v1/telemetry/summary?days=7").json()
        assert summary["totalEvents"] == 40
        assert summary["uniqueSessions"] == 5


@pytest.mark.parametrize(
    "bad_detail",
    [
        "contact alice@example.com for logs",
        "Authorization: Bearer eyJhbGciOiJIUzI1NiJ9.payload123.sig",
        "token eyJhbGciOiJIUzI1NiJ9.abcdef123456.xyz",
        "key=aio_1234567890abcdef",
        "password=SuperSecretValue123",
        "-----BEGIN PRIVATE KEY----- MIIE",
        "client IP 192.168.1.42 failed",
        "call me at +1 (415) 555-0199",
        "card 4532 0151 1283 0366 declined",
    ],
)
def test_telemetry_rejects_sensitive_free_text_and_secrets(tmp_path: Path, bad_detail: str) -> None:
    app = _make_app(tmp_path)
    with TestClient(app) as client:
        resp = client.post(
            "/v1/telemetry/events",
            json={
                "sessionId": "sess-pii-check",
                "events": [{"eventType": "crash_breadcrumb", "detail": bad_detail}],
            },
        )
        assert resp.status_code == 422, f"Expected 422 for {bad_detail!r}, got {resp.status_code}: {resp.text}"
        assert resp.json()["error"]["code"] == "TELEMETRY_PII_REJECTED"


def test_telemetry_strict_regex_and_rate_limit(tmp_path: Path) -> None:
    settings = Settings(
        _env_file=None,
        JWT_SECRET=secrets.token_urlsafe(48),
        SQLITE_DB_PATH=str(tmp_path / "telemetry_rl.db"),
    )
    app = create_app(
        custom_settings=settings,
        custom_telemetry_rate_limiter=LoginRateLimiter(max_attempts=2, window_seconds=60),
    )
    with TestClient(app) as client:
        ok = {
            "sessionId": "sess_ok-1.0",
            "clientVersion": "1.2.3+build4",
            "events": [{"eventType": "session_start", "occurredAtUtc": "2026-12-27T07:00:00Z"}],
        }
        assert client.post("/v1/telemetry/events", json=ok).status_code == 200

        bad_sess = {**ok, "sessionId": "bad session!"}
        assert client.post("/v1/telemetry/events", json=bad_sess).status_code == 422

        # 3rd request hits IP rate limit (max 2)
        limited = client.post("/v1/telemetry/events", json=ok)
        assert limited.status_code == 429
        assert limited.json()["error"]["code"] == "TELEMETRY_RATE_LIMITED"
        assert "Retry-After" in limited.headers

    # Separate app verifying summary endpoint rate limit and occurredAtUtc / clientVersion regexes
    settings2 = Settings(
        _env_file=None,
        JWT_SECRET=secrets.token_urlsafe(48),
        SQLITE_DB_PATH=str(tmp_path / "telemetry_rl2.db"),
    )
    app2 = create_app(
        custom_settings=settings2,
        custom_telemetry_rate_limiter=LoginRateLimiter(max_attempts=2, window_seconds=60),
    )
    with TestClient(app2) as client2:
        bad_ver = {"sessionId": "s1", "clientVersion": "1.0 bad", "events": [{"eventType": "session_start"}]}
        assert client2.post("/v1/telemetry/events", json=bad_ver).status_code == 422
        bad_ts = {"sessionId": "s1", "events": [{"eventType": "session_start", "occurredAtUtc": "not-a-timestamp"}]}
        assert client2.post("/v1/telemetry/events", json=bad_ts).status_code == 422

        assert client2.get("/v1/telemetry/summary").status_code == 200
        assert client2.get("/v1/telemetry/summary").status_code == 200
        sum_limited = client2.get("/v1/telemetry/summary")
        assert sum_limited.status_code == 429
        assert sum_limited.json()["error"]["code"] == "TELEMETRY_RATE_LIMITED"
