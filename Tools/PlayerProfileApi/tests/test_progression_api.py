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


def test_progression_gcounter_multidevice_merge_and_version_jump_rejected(tmp_path: Path) -> None:
    with _make_client(tmp_path) as client:
        tok = _register_and_login(client, "player_gcounter")
        hdr = {"Authorization": f"Bearer {tok}"}

        # Legacy baseline of 10 rooms cleared (stored into "_legacy" bucket on merge).
        base = client.put(
            "/v1/me/progression",
            headers=hdr,
            json={
                "roomsCleared": 10,
                "bossesDefeated": 2,
                "dailyRunsCompleted": 1,
                "runeMastery": [{"glyphId": "slash", "castCount": 10}],
                "progressionVersion": 0,
            },
        )
        assert base.status_code == 200
        assert base.json()["roomsCleared"] == 10
        assert base.json()["progressionVersion"] == 1

        # Version jump (expected_version > current_version) must be rejected with 409.
        jump = client.put(
            "/v1/me/progression",
            headers=hdr,
            json={"roomsCleared": 11, "progressionVersion": 99},
        )
        assert jump.status_code == 409
        assert jump.json()["error"]["code"] == "PROGRESSION_VERSION_CONFLICT"

        # Device A reports +3 on top of baseline 10.
        dev_a = client.put(
            "/v1/me/progression",
            headers=hdr,
            json={
                "roomsCleared": 13,
                "deviceCounters": [
                    {
                        "deviceId": "devA",
                        "roomsCleared": 3,
                        "bossesDefeated": 1,
                        "dailyRunsCompleted": 0,
                        "runeMastery": [{"glyphId": "slash", "castCount": 3}],
                    }
                ],
                "progressionVersion": 1,
            },
        )
        assert dev_a.status_code == 200
        assert dev_a.json()["roomsCleared"] == 13
        assert dev_a.json()["bossesDefeated"] == 3
        assert dev_a.json()["progressionVersion"] == 2

        # Device B reports +4 on top of baseline 10 -> merged total MUST be 10 + 3 + 4 = 17.
        dev_b = client.put(
            "/v1/me/progression",
            headers=hdr,
            json={
                "roomsCleared": 14,
                "deviceCounters": [
                    {
                        "deviceId": "devB",
                        "roomsCleared": 4,
                        "bossesDefeated": 0,
                        "dailyRunsCompleted": 2,
                        "runeMastery": [{"glyphId": "slash", "castCount": 4}],
                    }
                ],
                "progressionVersion": 2,
            },
        )
        assert dev_b.status_code == 200
        body = dev_b.json()
        assert body["roomsCleared"] == 17
        assert body["bossesDefeated"] == 3
        assert body["dailyRunsCompleted"] == 3
        mastery = {m["glyphId"]: m["castCount"] for m in body["runeMastery"]}
        assert mastery["slash"] == 17
        assert body["progressionVersion"] == 3

        # Idempotent retry from devA does not double-count.
        retry = client.put(
            "/v1/me/progression",
            headers=hdr,
            json={
                "roomsCleared": 13,
                "deviceCounters": [
                    {
                        "deviceId": "devA",
                        "roomsCleared": 3,
                        "bossesDefeated": 1,
                        "dailyRunsCompleted": 0,
                        "runeMastery": [{"glyphId": "slash", "castCount": 3}],
                    }
                ],
                "progressionVersion": 3,
            },
        )
        assert retry.status_code == 200
        assert retry.json()["roomsCleared"] == 17
        assert retry.json()["progressionVersion"] == 4
        assert {dc["deviceId"]: dc["roomsCleared"] for dc in retry.json()["deviceCounters"]} == {
            "_legacy": 10,
            "devA": 3,
            "devB": 4,
        }
