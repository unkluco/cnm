from pathlib import Path
import secrets

from fastapi.testclient import TestClient

from app.config import Settings
from app.main import create_app


API_ROOT = Path(__file__).resolve().parent.parent


def _make_settings(tmp_path: Path) -> Settings:
    return Settings(
        _env_file=None,
        JWT_SECRET=secrets.token_urlsafe(48),
        SQLITE_DB_PATH=str(tmp_path / "readiness.db"),
    )


def test_security_headers_applied_across_routes(tmp_path: Path) -> None:
    app = create_app(custom_settings=_make_settings(tmp_path))
    with TestClient(app) as client:
        health = client.get("/health")
        assert health.status_code == 200
        assert health.headers.get("x-content-type-options") == "nosniff"
        assert health.headers.get("x-frame-options") == "DENY"
        assert health.headers.get("referrer-policy") == "no-referrer"
        assert health.headers.get("cache-control") != "no-store"

        reg = client.post(
            "/auth/register",
            json={
                "username": "judge_ready",
                "password": "StrongPassword!123",
                "displayName": "Judge Ready",
            },
        )
        assert reg.status_code == 201
        assert reg.headers.get("x-content-type-options") == "nosniff"
        assert reg.headers.get("x-frame-options") == "DENY"
        assert reg.headers.get("cache-control") == "no-store"

        login = client.post(
            "/auth/login",
            json={"username": "judge_ready", "password": "StrongPassword!123"},
        )
        assert login.status_code == 200
        assert login.headers.get("cache-control") == "no-store"
        token = login.json()["accessToken"]

        unauth_profile = client.get("/me/profile")
        assert unauth_profile.status_code == 401
        assert unauth_profile.headers.get("cache-control") == "no-store"

        auth_profile = client.get("/me/profile", headers={"Authorization": f"Bearer {token}"})
        assert auth_profile.status_code == 503  # Adafruit IO intentionally unconfigured in smoke test
        assert auth_profile.headers.get("x-content-type-options") == "nosniff"
        assert auth_profile.headers.get("cache-control") == "no-store"

        auth_save = client.get("/me/save", headers={"Authorization": f"Bearer {token}"})
        assert auth_save.status_code == 200
        assert auth_save.headers.get("cache-control") == "no-store"

        board = client.get("/v1/daily/leaderboard")
        assert board.status_code == 200
        assert board.headers.get("x-content-type-options") == "nosniff"
        assert board.headers.get("cache-control") == "no-store"


def test_lifespan_startup_smoke_check(tmp_path: Path) -> None:
    app = create_app(custom_settings=_make_settings(tmp_path))
    with TestClient(app) as client:
        res = client.get("/health")
        assert res.status_code == 200
        payload = res.json()
        assert payload["status"] == "ok"
        assert payload["service"] == "light-souls-player-profile-api"


def test_dockerfile_compose_caddy_and_env_example_hardening() -> None:
    dockerfile = (API_ROOT / "Dockerfile").read_text(encoding="utf-8")
    assert "PYTHONDONTWRITEBYTECODE=1" in dockerfile
    assert "PYTHONUNBUFFERED=1" in dockerfile
    assert "USER appuser" in dockerfile
    assert "HEALTHCHECK" in dockerfile

    compose = (API_ROOT / "compose.yaml").read_text(encoding="utf-8")
    assert "JWT_SECRET: ${JWT_SECRET:?" in compose
    assert "127.0.0.1:${API_PORT:-8000}:8000" in compose
    assert "condition: service_healthy" in compose

    caddyfile = (API_ROOT / "Caddyfile").read_text(encoding="utf-8")
    assert "admin off" in caddyfile
    assert "https://" in caddyfile
    assert "reverse_proxy api:8000" in caddyfile

    env_example = (API_ROOT / ".env.example").read_text(encoding="utf-8")
    for line in env_example.splitlines():
        stripped = line.strip()
        if stripped.startswith("JWT_SECRET="):
            assert stripped == "JWT_SECRET=", ".env.example must not ship a hardcoded JWT_SECRET"
        if stripped.startswith("ADAFRUIT_IO_KEY="):
            value = stripped.split("=", 1)[1]
            assert value == "" or value.startswith("aio_replace_"), ".env.example must not ship a real Adafruit IO key"
