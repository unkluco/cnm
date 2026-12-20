from pathlib import Path
import secrets

from fastapi.testclient import TestClient

from app.config import Settings
from app.main import create_app


def _make_client(tmp_path: Path) -> TestClient:
    settings = Settings(
        _env_file=None,
        JWT_SECRET=secrets.token_urlsafe(48),
        SQLITE_DB_PATH=str(tmp_path / "progression.db"),
    )
    return TestClient(create_app(custom_settings=settings))


def _register_and_login(client: TestClient, username: str) -> str:
    reg = client.post(
        "/auth/register",
        json={"username": username, "password": "StrongPassword!123", "displayName": username},
    )
    assert reg.status_code == 201
    login = client.post("/auth/login", json={"username": username, "password": "StrongPassword!123"})
    assert login.status_code == 200
    return login.json()["accessToken"]


def test_progression_requires_auth_and_sets_no_store_header(tmp_path: Path) -> None:
    with _make_client(tmp_path) as client:
        res = client.get("/v1/me/progression")
        assert res.status_code == 401
        assert res.headers.get("cache-control") == "no-store"


def test_progression_roundtrip_monotonic_merge_and_occ_conflict(tmp_path: Path) -> None:
    with _make_client(tmp_path) as client:
        tok_a = _register_and_login(client, "player_prog_a")
        tok_b = _register_and_login(client, "player_prog_b")
        hdr_a = {"Authorization": f"Bearer {tok_a}"}
        hdr_b = {"Authorization": f"Bearer {tok_b}"}

        initial = client.get("/v1/me/progression", headers=hdr_a)
        assert initial.status_code == 200
        assert initial.headers.get("cache-control") == "no-store"
        assert initial.json()["hasProgression"] is False
        assert initial.json()["progressionVersion"] == 0

        first = client.put(
            "/v1/me/progression",
            headers=hdr_a,
            json={
                "roomsCleared": 3,
                "bossesDefeated": 1,
                "dailyRunsCompleted": 0,
                "runeMastery": [{"glyphId": "slash", "castCount": 12}],
                "unlockedAchievementIds": ["boss_slayer"],
                "progressionVersion": 0,
            },
        )
        assert first.status_code == 200
        assert first.json()["progressionVersion"] == 1
        assert first.json()["roomsCleared"] == 3

        # Stale version 0 must trigger HTTP 409 Conflict.
        stale = client.put(
            "/v1/me/progression",
            headers=hdr_a,
            json={"roomsCleared": 10, "progressionVersion": 0},
        )
        assert stale.status_code == 409
        assert stale.json()["error"]["code"] == "PROGRESSION_VERSION_CONFLICT"

        # Submitting lower numbers with current version preserves monotonic max-merge.
        merged = client.put(
            "/v1/me/progression",
            headers=hdr_a,
            json={
                "roomsCleared": 1,
                "bossesDefeated": 0,
                "dailyRunsCompleted": 2,
                "runeMastery": [
                    {"glyphId": "slash", "castCount": 4},
                    {"glyphId": "ring", "castCount": 7},
                ],
                "unlockedAchievementIds": ["daily_warrior"],
                "progressionVersion": 1,
            },
        )
        assert merged.status_code == 200
        body = merged.json()
        assert body["progressionVersion"] == 2
        assert body["roomsCleared"] == 3
        assert body["bossesDefeated"] == 1
        assert body["dailyRunsCompleted"] == 2
        mastery = {item["glyphId"]: item["castCount"] for item in body["runeMastery"]}
        assert mastery == {"ring": 7, "slash": 12}
        assert set(body["unlockedAchievementIds"]) == {"boss_slayer", "daily_warrior"}

        # Cross-account isolation: player B remains empty.
        other = client.get("/v1/me/progression", headers=hdr_b)
        assert other.status_code == 200
        assert other.json()["hasProgression"] is False
        assert other.json()["roomsCleared"] == 0
