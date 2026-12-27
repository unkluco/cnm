import json
from pathlib import Path
import time

from fastapi.testclient import TestClient
import httpx
import pytest

from app.adafruit import AdafruitIOClient
from app.config import Settings
from app.database import PlayerDatabase
from app.logging_utils import redact_sensitive_text
from app.main import create_app
from app.rate_limit import LoginRateLimiter
from app.security import create_access_token


class InMemoryAdafruitTransport(httpx.AsyncBaseTransport):
    """Transport giả lập REST API v2 của Adafruit IO để test luồng ghi/đọc và lỗi mạng."""

    def __init__(self, expected_username: str = "test_aio_user", expected_key: str = "aio_test_secret_key_12345") -> None:
        self.expected_username = expected_username
        self.expected_key = expected_key
        self.feeds: dict[str, dict] = {}
        self.feed_data: dict[str, list[dict]] = {}
        self.mode: str = "normal"  # normal | timeout | network_error | rate_limit | server_error

    async def handle_async_request(self, request: httpx.Request) -> httpx.Response:
        if self.mode == "timeout":
            raise httpx.ReadTimeout("Simulated timeout", request=request)
        if self.mode == "network_error":
            raise httpx.ConnectError("Simulated disconnect", request=request)
        if self.mode == "rate_limit":
            return httpx.Response(429, headers={"Retry-After": "12"}, json={"error": "rate limit"})
        if self.mode == "server_error":
            return httpx.Response(503, json={"error": "upstream down"})

        if request.headers.get("X-AIO-Key") != self.expected_key:
            return httpx.Response(401, json={"error": "unauthorized"})

        parts = request.url.path.strip("/").split("/")
        # /api/v2/{username}/feeds...
        if len(parts) < 4 or parts[0] != "api" or parts[1] != "v2" or parts[2] != self.expected_username or parts[3] != "feeds":
            return httpx.Response(404, json={"error": "not found"})

        if request.method == "POST" and len(parts) == 4:
            payload = json.loads(request.content.decode("utf-8"))
            feed = payload["feed"]
            key = feed["key"]
            if key in self.feeds:
                return httpx.Response(422, json={"error": "key already taken"})
            self.feeds[key] = feed
            self.feed_data.setdefault(key, [])
            return httpx.Response(201, json=feed)

        if len(parts) == 5 and request.method == "GET":
            feed_key = parts[4]
            if feed_key not in self.feeds:
                return httpx.Response(404, json={"error": "feed not found"})
            return httpx.Response(200, json=self.feeds[feed_key])

        if len(parts) == 6 and parts[5] == "data" and request.method == "POST":
            feed_key = parts[4]
            if feed_key not in self.feeds:
                return httpx.Response(404, json={"error": "feed not found"})
            payload = json.loads(request.content.decode("utf-8"))
            entry = {"id": f"dp_{len(self.feed_data[feed_key]) + 1}", "value": payload["value"]}
            self.feed_data[feed_key].append(entry)
            return httpx.Response(201, json=entry)

        if len(parts) == 7 and parts[5] == "data" and parts[6] == "last" and request.method == "GET":
            feed_key = parts[4]
            entries = self.feed_data.get(feed_key)
            if not entries:
                return httpx.Response(404, json={"error": "no data"})
            return httpx.Response(200, json=entries[-1])

        return httpx.Response(404, json={"error": "unknown endpoint"})


def build_test_app(
    tmp_path: Path,
    transport: InMemoryAdafruitTransport | None = None,
    adafruit_configured: bool = True,
    max_login_attempts: int = 5,
):
    db_path = str(tmp_path / "player_profiles.db")
    settings = Settings(
        ADAFRUIT_IO_USERNAME="test_aio_user" if adafruit_configured else "",
        ADAFRUIT_IO_KEY="aio_test_secret_key_12345" if adafruit_configured else "",
        ADAFRUIT_IO_BASE_URL="https://io.adafruit.com",
        ADAFRUIT_IO_TIMEOUT_SECONDS=2.0,
        JWT_SECRET="unit-test-jwt-secret-key-at-least-32-chars",
        ACCESS_TOKEN_TTL_SECONDS=3600,
        LOGIN_RATE_LIMIT_MAX_ATTEMPTS=max_login_attempts,
        LOGIN_RATE_LIMIT_WINDOW_SECONDS=60,
        SQLITE_DB_PATH=db_path,
    )
    aio_client = AdafruitIOClient(
        username=settings.adafruit_io_username,
        api_key=settings.adafruit_io_key,
        base_url=settings.adafruit_io_base_url,
        timeout_seconds=settings.adafruit_io_timeout_seconds,
        configured=adafruit_configured,
        transport=transport,
    )
    app = create_app(
        custom_settings=settings,
        custom_adafruit=aio_client,
        custom_rate_limiter=LoginRateLimiter(max_login_attempts, 60),
    )
    return app, settings, db_path


def test_health_endpoint(tmp_path: Path) -> None:
    transport = InMemoryAdafruitTransport()
    app, _, _ = build_test_app(tmp_path, transport=transport)
    with TestClient(app) as client:
        resp = client.get("/health")
    assert resp.status_code == 200
    data = resp.json()
    assert data["status"] == "ok"
    assert data["adafruitConfigured"] is True


def test_register_argon2id_unique_salts_and_duplicate_check(tmp_path: Path) -> None:
    transport = InMemoryAdafruitTransport()
    app, _, db_path = build_test_app(tmp_path, transport=transport)

    with TestClient(app) as client:
        r1 = client.post(
            "/auth/register",
            json={"username": "HeroOne", "password": "SameStrongPassword123!", "displayName": "Hiệp Sĩ 1"},
        )
        r2 = client.post(
            "/auth/register",
            json={"username": "HeroTwo", "password": "SameStrongPassword123!", "displayName": "Hiệp Sĩ 2"},
        )
        dup = client.post(
            "/auth/register",
            json={"username": "heroone", "password": "AnotherPassword123!", "displayName": "Trùng Tên"},
        )

    assert r1.status_code == 201
    assert r2.status_code == 201
    assert r1.json()["playerId"] != r2.json()["playerId"]
    assert dup.status_code == 409
    assert dup.json()["error"]["code"] == "USERNAME_TAKEN"

    # Kiểm tra Argon2id và salt riêng trong SQLite
    db = PlayerDatabase(db_path)
    p1 = db.get_player_by_username("HeroOne")
    p2 = db.get_player_by_username("HeroTwo")
    assert p1 is not None and p2 is not None
    assert p1.password_hash.startswith("$argon2id$")
    assert p2.password_hash.startswith("$argon2id$")
    assert p1.password_hash != p2.password_hash

    # Kiểm tra đã tạo feed riêng tư trên Adafruit IO theo playerId
    assert transport.feeds[p1.feed_key]["visibility"] == "private"
    assert transport.feeds[p2.feed_key]["visibility"] == "private"


def test_login_generic_error_and_rate_limit(tmp_path: Path) -> None:
    transport = InMemoryAdafruitTransport()
    app, _, _ = build_test_app(tmp_path, transport=transport, max_login_attempts=3)

    with TestClient(app) as client:
        client.post(
            "/auth/register",
            json={"username": "Khai", "password": "Password123!", "displayName": "Khải"},
        )

        wrong_pass = client.post("/auth/login", json={"username": "Khai", "password": "WrongPassword"})
        wrong_user = client.post("/auth/login", json={"username": "UnknownUser", "password": "WrongPassword"})
        assert wrong_pass.status_code == 401
        assert wrong_user.status_code == 401
        assert wrong_pass.json()["detail"] == wrong_user.json()["detail"] == "Invalid username or password."

        # Lần sai thứ 3 vượt ngưỡng -> lần thứ 4 bị chặn 429
        client.post("/auth/login", json={"username": "Khai", "password": "WrongPassword"})
        blocked = client.post("/auth/login", json={"username": "Khai", "password": "Password123!"})
        assert blocked.status_code == 429
        assert blocked.json()["error"]["code"] == "TOO_MANY_LOGIN_ATTEMPTS"
        assert blocked.json()["error"]["retryable"] is True
        assert "Retry-After" in blocked.headers


def test_expired_and_invalid_tokens(tmp_path: Path) -> None:
    transport = InMemoryAdafruitTransport()
    app, settings, _ = build_test_app(tmp_path, transport=transport)

    with TestClient(app) as client:
        reg = client.post(
            "/auth/register",
            json={"username": "TokenTester", "password": "Password123!", "displayName": "Tester"},
        ).json()

        expired_token, _ = create_access_token(
            player_id=reg["playerId"],
            username="TokenTester",
            ttl_seconds=-30,
            secret=settings.jwt_secret,
        )
        res_expired = client.get("/me/profile", headers={"Authorization": f"Bearer {expired_token}"})
        res_invalid = client.get("/me/profile", headers={"Authorization": "Bearer not.a.jwt"})
        res_missing = client.get("/me/profile")

    assert res_expired.status_code == 401
    assert res_expired.json()["error"]["code"] == "TOKEN_EXPIRED"
    assert res_invalid.status_code == 401
    assert res_missing.status_code == 401


def test_independent_feeds_and_cross_account_isolation(tmp_path: Path) -> None:
    transport = InMemoryAdafruitTransport()
    app, _, _ = build_test_app(tmp_path, transport=transport)

    with TestClient(app) as client:
        reg_a = client.post(
            "/auth/register",
            json={"username": "player_a", "password": "PasswordA123!", "displayName": "Người Chơi A"},
        ).json()
        reg_b = client.post(
            "/auth/register",
            json={"username": "player_b", "password": "PasswordB123!", "displayName": "Người Chơi B"},
        ).json()

        token_a = client.post("/auth/login", json={"username": "player_a", "password": "PasswordA123!"}).json()["accessToken"]
        token_b = client.post("/auth/login", json={"username": "player_b", "password": "PasswordB123!"}).json()["accessToken"]

        # Tài khoản mới chưa lưu có chỉ số bằng 0
        initial_a = client.get("/me/profile", headers={"Authorization": f"Bearer {token_a}"})
        assert initial_a.status_code == 200
        assert initial_a.json()["stats"] == {
            "runsCompleted": 0,
            "dungeonsEntered": 0,
            "combatRoomsCleared": 0,
            "bossesDefeated": 0,
        }
        assert initial_a.json()["updatedAt"] is None

        # Dùng token A nhưng cố gửi kèm playerId của B trong body -> vẫn chỉ thao tác trên hồ sơ A
        save_a = client.put(
            "/me/stats",
            headers={"Authorization": f"Bearer {token_a}"},
            json={
                "playerId": reg_b["playerId"],
                "runsCompleted": 4,
                "dungeonsEntered": 7,
                "combatRoomsCleared": 19,
                "bossesDefeated": 2,
            },
        )
        assert save_a.status_code == 200
        assert save_a.json()["playerId"] == reg_a["playerId"]
        assert save_a.json()["displayName"] == "Người Chơi A"

        # Kiểm tra hồ sơ B vẫn nguyên trạng bằng 0 (không bị A ghi đè)
        prof_b = client.get("/me/profile", headers={"Authorization": f"Bearer {token_b}"})
        assert prof_b.status_code == 200
        assert prof_b.json()["playerId"] == reg_b["playerId"]
        assert prof_b.json()["stats"]["runsCompleted"] == 0

        # Lưu thống kê riêng cho B
        save_b = client.put(
            "/me/stats",
            headers={"Authorization": f"Bearer {token_b}"},
            json={
                "runsCompleted": 1,
                "dungeonsEntered": 2,
                "combatRoomsCleared": 5,
                "bossesDefeated": 0,
            },
        )
        assert save_b.status_code == 200

        # Đọc lại cả 2 tài khoản khớp hoàn toàn với 2 feed độc lập
        final_a = client.get("/me/profile", headers={"Authorization": f"Bearer {token_a}"}).json()
        final_b = client.get("/me/profile", headers={"Authorization": f"Bearer {token_b}"}).json()
        assert final_a["stats"]["runsCompleted"] == 4
        assert final_b["stats"]["runsCompleted"] == 1
        assert len(transport.feed_data[reg_a["feedKey"]]) == 1
        assert len(transport.feed_data[reg_b["feedKey"]]) == 1


def test_cumulative_stats_idempotency_and_validation(tmp_path: Path) -> None:
    transport = InMemoryAdafruitTransport()
    app, _, _ = build_test_app(tmp_path, transport=transport)

    with TestClient(app) as client:
        client.post(
            "/auth/register",
            json={"username": "Runner", "password": "Password123!", "displayName": "Runner"},
        )
        token = client.post("/auth/login", json={"username": "Runner", "password": "Password123!"}).json()["accessToken"]
        headers = {"Authorization": f"Bearer {token}"}

        payload = {
            "runsCompleted": 5,
            "dungeonsEntered": 9,
            "combatRoomsCleared": 30,
            "bossesDefeated": 3,
        }
        first = client.put("/me/stats", headers=headers, json=payload)
        second = client.put("/me/stats", headers=headers, json=payload)
        stale = client.put(
            "/me/stats",
            headers=headers,
            json={"runsCompleted": 2, "dungeonsEntered": 4, "combatRoomsCleared": 10, "bossesDefeated": 1},
        )
        negative = client.put(
            "/me/stats",
            headers=headers,
            json={"runsCompleted": -1, "dungeonsEntered": 0, "combatRoomsCleared": 0, "bossesDefeated": 0},
        )

    assert first.status_code == 200
    assert second.status_code == 200
    assert first.json()["stats"] == second.json()["stats"] == payload
    assert stale.status_code == 200
    assert stale.json()["stats"] == payload
    assert negative.status_code == 422


def test_adafruit_outage_returns_retryable_errors(tmp_path: Path) -> None:
    transport = InMemoryAdafruitTransport()
    app, _, _ = build_test_app(tmp_path, transport=transport)

    with TestClient(app) as client:
        client.post(
            "/auth/register",
            json={"username": "CloudFail", "password": "Password123!", "displayName": "Cloud Fail"},
        )
        token = client.post("/auth/login", json={"username": "CloudFail", "password": "Password123!"}).json()["accessToken"]
        headers = {"Authorization": f"Bearer {token}"}
        payload = {"runsCompleted": 1, "dungeonsEntered": 1, "combatRoomsCleared": 1, "bossesDefeated": 0}

        transport.mode = "timeout"
        res_timeout = client.put("/me/stats", headers=headers, json=payload)
        assert res_timeout.status_code == 504
        assert res_timeout.json()["error"]["retryable"] is True

        transport.mode = "network_error"
        res_disconnect = client.get("/me/profile", headers=headers)
        assert res_disconnect.status_code == 503
        assert res_disconnect.json()["error"]["retryable"] is True

        transport.mode = "rate_limit"
        res_rate = client.put("/me/stats", headers=headers, json=payload)
        assert res_rate.status_code == 429
        assert res_rate.json()["error"]["retryable"] is True


def test_sqlite_persistence_across_container_recreation(tmp_path: Path) -> None:
    transport = InMemoryAdafruitTransport()
    app1, _, _ = build_test_app(tmp_path, transport=transport)

    with TestClient(app1) as client1:
        reg = client1.post(
            "/auth/register",
            json={"username": "PersistentHero", "password": "Password123!", "displayName": "Bền Bỉ"},
        ).json()
        tok1 = client1.post("/auth/login", json={"username": "PersistentHero", "password": "Password123!"}).json()["accessToken"]
        client1.put(
            "/me/stats",
            headers={"Authorization": f"Bearer {tok1}"},
            json={"runsCompleted": 2, "dungeonsEntered": 4, "combatRoomsCleared": 11, "bossesDefeated": 1},
        )

    # Giả lập tạo lại container mới gắn vào cùng file SQLite volume và cùng Adafruit cloud store
    app2, _, _ = build_test_app(tmp_path, transport=transport)
    with TestClient(app2) as client2:
        login_again = client2.post("/auth/login", json={"username": "PersistentHero", "password": "Password123!"})
        assert login_again.status_code == 200
        tok2 = login_again.json()["accessToken"]
        loaded = client2.get("/me/profile", headers={"Authorization": f"Bearer {tok2}"})
        assert loaded.status_code == 200
        assert loaded.json()["playerId"] == reg["playerId"]
        assert loaded.json()["stats"] == {
            "runsCompleted": 2,
            "dungeonsEntered": 4,
            "combatRoomsCleared": 11,
            "bossesDefeated": 1,
        }


def test_log_redaction_strips_sensitive_values() -> None:
    raw = 'Authorization: Bearer eyJhbGciOiJIUzI1NiJ9.abc.def key=aio_1234567890abcdef "password":"MySecret123"'
    masked = redact_sensitive_text(raw, extra_secrets=("MySecret123",))
    assert "eyJhbGciOiJIUzI1NiJ9" not in masked
    assert "aio_1234567890abcdef" not in masked
    assert "MySecret123" not in masked


def test_player_save_coins_items_materials_and_isolation(tmp_path: Path) -> None:
    transport = InMemoryAdafruitTransport()
    app1, _, _ = build_test_app(tmp_path, transport=transport)

    with TestClient(app1) as client1:
        reg_a = client1.post(
            "/auth/register",
            json={"username": "crafter_a", "password": "Password123!", "displayName": "Crafter A"},
        ).json()
        reg_b = client1.post(
            "/auth/register",
            json={"username": "crafter_b", "password": "Password123!", "displayName": "Crafter B"},
        ).json()
        tok_a = client1.post("/auth/login", json={"username": "crafter_a", "password": "Password123!"}).json()["accessToken"]
        tok_b = client1.post("/auth/login", json={"username": "crafter_b", "password": "Password123!"}).json()["accessToken"]

        # Chưa từng lưu -> hasSave=False, coins=0, inventorySlots=[]
        init_a = client1.get("/me/save", headers={"Authorization": f"Bearer {tok_a}"})
        assert init_a.status_code == 200
        assert init_a.json()["hasSave"] is False
        assert init_a.json()["coins"] == 0
        assert init_a.json()["inventorySlots"] == []

        # Lưu xu, vũ khí, trang bị và nguyên liệu (kèm playerId giả của B -> vẫn chỉ lưu cho A)
        payload_a = {
            "playerId": reg_b["playerId"],
            "coins": 350,
            "inventorySlots": [
                {"slotKey": "hotbar/0", "itemId": "weapon.iron_sword", "count": 1},
                {"slotKey": "equip/armor", "itemId": "armor.leather_vest", "count": 1},
                {"slotKey": "material/material.iron_shard", "itemId": "material.iron_shard", "count": 7},
            ],
        }
        put_a = client1.put("/me/save", headers={"Authorization": f"Bearer {tok_a}"}, json=payload_a)
        assert put_a.status_code == 200
        assert put_a.json()["hasSave"] is True
        assert put_a.json()["playerId"] == reg_a["playerId"]
        assert put_a.json()["coins"] == 350
        assert put_a.json()["saveVersion"] == 1
        assert len(put_a.json()["inventorySlots"]) == 3

        # Gửi với saveVersion=1 -> tăng lên v2; gửi bản cũ saveVersion=0 -> bị chặn 409 SAVE_VERSION_CONFLICT
        put_a_v2 = client1.put(
            "/me/save",
            headers={"Authorization": f"Bearer {tok_a}"},
            json={"coins": 410, "inventorySlots": payload_a["inventorySlots"], "saveVersion": 1},
        )
        assert put_a_v2.status_code == 200
        assert put_a_v2.json()["saveVersion"] == 2

        stale_put = client1.put(
            "/me/save",
            headers={"Authorization": f"Bearer {tok_a}"},
            json={"coins": 10, "inventorySlots": [], "saveVersion": 0},
        )
        assert stale_put.status_code == 409
        assert stale_put.json()["error"]["code"] == "SAVE_VERSION_CONFLICT"

        # Tài khoản B không bị ảnh hưởng
        get_b = client1.get("/me/save", headers={"Authorization": f"Bearer {tok_b}"})
        assert get_b.status_code == 200
        assert get_b.json()["hasSave"] is False
        assert get_b.json()["saveVersion"] == 0

        # Xu âm bị từ chối 422
        bad_save = client1.put(
            "/me/save",
            headers={"Authorization": f"Bearer {tok_a}"},
            json={"coins": -5, "inventorySlots": []},
        )
        assert bad_save.status_code == 422

    # Giả lập tạo lại container gắn cùng SQLite DB -> vẫn tải lại đúng xu, đồ, nguyên liệu và saveVersion
    app2, _, _ = build_test_app(tmp_path, transport=transport)
    with TestClient(app2) as client2:
        tok_a2 = client2.post("/auth/login", json={"username": "crafter_a", "password": "Password123!"}).json()["accessToken"]
        reloaded = client2.get("/me/save", headers={"Authorization": f"Bearer {tok_a2}"})
        assert reloaded.status_code == 200
        assert reloaded.json()["hasSave"] is True
        assert reloaded.json()["coins"] == 410
        assert reloaded.json()["saveVersion"] == 2
        assert reloaded.json()["inventorySlots"] == payload_a["inventorySlots"]


def test_save_version_jump_rejected_and_display_name_sanitized(tmp_path: Path) -> None:
    transport = InMemoryAdafruitTransport()
    app, _, _ = build_test_app(tmp_path, transport=transport)
    with TestClient(app) as client:
        for bad_name in ("<script>alert(1)</script>", "hero>one", "line1\nline2", "tab\there"):
            bad = client.post(
                "/auth/register",
                json={"username": "safe_user", "password": "Password123!", "displayName": bad_name},
            )
            assert bad.status_code == 422, f"Expected 422 for {bad_name!r}"

        reg = client.post(
            "/auth/register",
            json={"username": "occ_user", "password": "Password123!", "displayName": "OCC User"},
        )
        assert reg.status_code == 201
        tok = client.post("/auth/login", json={"username": "occ_user", "password": "Password123!"}).json()["accessToken"]
        hdr = {"Authorization": f"Bearer {tok}"}

        jump = client.put("/me/save", headers=hdr, json={"coins": 10, "inventorySlots": [], "saveVersion": 5})
        assert jump.status_code == 409
        assert jump.json()["error"]["code"] == "SAVE_VERSION_CONFLICT"


def test_register_rate_limit_and_login_ip_not_reset_on_success(tmp_path: Path) -> None:
    transport = InMemoryAdafruitTransport()
    settings = Settings(
        ADAFRUIT_IO_USERNAME="test_aio_user",
        ADAFRUIT_IO_KEY="aio_test_secret_key_12345",
        JWT_SECRET="unit-test-jwt-secret-key-at-least-32-chars",
        SQLITE_DB_PATH=str(tmp_path / "sec.db"),
    )
    aio = AdafruitIOClient(
        username=settings.adafruit_io_username,
        api_key=settings.adafruit_io_key,
        base_url=settings.adafruit_io_base_url,
        timeout_seconds=2.0,
        configured=True,
        transport=transport,
    )
    app = create_app(
        custom_settings=settings,
        custom_adafruit=aio,
        custom_rate_limiter=LoginRateLimiter(max_attempts=2, window_seconds=60),
        custom_register_rate_limiter=LoginRateLimiter(max_attempts=2, window_seconds=60),
    )
    with TestClient(app) as client:
        assert client.post(
            "/auth/register",
            json={"username": "u_one", "password": "Password123!", "displayName": "One"},
        ).status_code == 201
        assert client.post(
            "/auth/register",
            json={"username": "u_two", "password": "Password123!", "displayName": "Two"},
        ).status_code == 201
        reg_rl = client.post(
            "/auth/register",
            json={"username": "u_three", "password": "Password123!", "displayName": "Three"},
        )
        assert reg_rl.status_code == 429
        assert reg_rl.json()["error"]["code"] == "TOO_MANY_REGISTER_ATTEMPTS"

        # 1 failed attempt + 1 valid login MUST NOT reset ip_key failure count.
        assert client.post("/auth/login", json={"username": "u_one", "password": "WrongPassword"}).status_code == 401
        assert client.post("/auth/login", json={"username": "u_two", "password": "Password123!"}).status_code == 200
        assert client.post("/auth/login", json={"username": "u_one", "password": "WrongPassword"}).status_code == 401
        blocked = client.post("/auth/login", json={"username": "u_two", "password": "Password123!"})
        assert blocked.status_code == 429
        assert blocked.json()["error"]["code"] == "TOO_MANY_LOGIN_ATTEMPTS"

