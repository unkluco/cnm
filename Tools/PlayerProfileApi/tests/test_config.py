import secrets

import pytest
from pydantic import ValidationError

from app.config import Settings


def test_jwt_secret_is_required(monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.delenv("JWT_SECRET", raising=False)
    with pytest.raises(ValidationError, match="JWT_SECRET"):
        Settings(_env_file=None)


@pytest.mark.parametrize(
    "secret",
    [
        "short",
        " " * 40,
        "dev-only-change-jwt-secret-min-32-chars",
        "replace-with-a-long-random-secret-key-min-32-chars",
    ],
)
def test_rejects_short_or_public_jwt_secrets(secret: str) -> None:
    with pytest.raises(ValidationError, match="JWT_SECRET"):
        Settings(_env_file=None, JWT_SECRET=secret)


def test_accepts_private_jwt_secret() -> None:
    secret = secrets.token_urlsafe(48)
    settings = Settings(_env_file=None, JWT_SECRET=secret)
    assert settings.jwt_secret == secret
    assert secret not in repr(settings)
