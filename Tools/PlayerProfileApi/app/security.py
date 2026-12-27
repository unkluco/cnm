from dataclasses import dataclass
from datetime import datetime, timedelta, timezone
import uuid

from argon2 import PasswordHasher, Type
from argon2.exceptions import InvalidHashError, VerifyMismatchError
import jwt
from jwt import ExpiredSignatureError, InvalidTokenError


# Sử dụng Argon2id (mặc định của argon2-cffi, salt ngẫu nhiên riêng cho từng mật khẩu)
_password_hasher = PasswordHasher(type=Type.ID)
# Pre-computed dummy hash to equalize login timing when username does not exist
DUMMY_PASSWORD_HASH = _password_hasher.hash("light-souls-dummy-timing-equalization-value")


class TokenVerificationError(Exception):
    """Token không hợp lệ hoặc đã hết hạn."""

    def __init__(self, code: str, message: str) -> None:
        super().__init__(message)
        self.code = code
        self.message = message


@dataclass(frozen=True)
class TokenPayload:
    """Thông tin giải mã từ access token hợp lệ."""

    player_id: str
    username: str
    expires_at: datetime


def generate_player_id() -> str:
    """Sinh mã playerId ngẫu nhiên, hợp lệ làm khóa feed Adafruit IO (chữ thường + gạch nối)."""
    return f"player-{uuid.uuid4().hex[:16]}"


def hash_password(plain_password: str) -> str:
    """Băm mật khẩu bằng Argon2id kèm salt ngẫu nhiên."""
    return _password_hasher.hash(plain_password)


def verify_password(plain_password: str, password_hash: str) -> bool:
    """Kiểm tra mật khẩu khớp với chuỗi băm Argon2id hay không."""
    try:
        return _password_hasher.verify(password_hash, plain_password)
    except (VerifyMismatchError, InvalidHashError):
        return False


def create_access_token(
    player_id: str,
    username: str,
    ttl_seconds: int,
    secret: str,
) -> tuple[str, datetime]:
    """Tạo JWT Bearer token có thời hạn."""
    now = datetime.now(timezone.utc)
    expires_at = now + timedelta(seconds=ttl_seconds)
    payload = {
        "sub": player_id,
        "username": username,
        "type": "access",
        "iat": int(now.timestamp()),
        "exp": int(expires_at.timestamp()),
    }
    token = jwt.encode(payload, secret, algorithm="HS256")
    return token, expires_at


def decode_access_token(token: str, secret: str) -> TokenPayload:
    """Xác thực JWT token và trả về thông tin người chơi."""
    try:
        payload = jwt.decode(token, secret, algorithms=["HS256"])
    except ExpiredSignatureError as exc:
        raise TokenVerificationError("TOKEN_EXPIRED", "Access token has expired.") from exc
    except InvalidTokenError as exc:
        raise TokenVerificationError("INVALID_TOKEN", "Invalid authentication token.") from exc

    if payload.get("type") != "access" or not payload.get("sub"):
        raise TokenVerificationError("INVALID_TOKEN", "Invalid authentication token.")

    return TokenPayload(
        player_id=str(payload["sub"]),
        username=str(payload.get("username", "")),
        expires_at=datetime.fromtimestamp(int(payload["exp"]), tz=timezone.utc),
    )
