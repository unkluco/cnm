from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import secrets

from fastapi.testclient import TestClient

from app.config import Settings
from app.main import create_app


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
