import logging
import re
from typing import Iterable


_BEARER_PATTERN = re.compile(r"(Bearer\s+)[A-Za-z0-9\-_\.=]+", re.IGNORECASE)
_AIO_KEY_PATTERN = re.compile(r"\baio_[A-Za-z0-9]{10,}\b")
_SECRET_KV_PATTERN = re.compile(
    r'("(?:password|passwordHash|accessToken|jwtSecret|adafruitIoKey|x-aio-key|api[_-]?key|secret|token|authorization)"\s*:\s*)"[^"]*"',
    re.IGNORECASE,
)
_SECRET_EQ_PATTERN = re.compile(
    r'(\b(?:password|passwd|pwd|passwordHash|accessToken|jwtSecret|adafruitIoKey|x-aio-key|api[_-]?key|secret|token|authorization)\s*[=:]\s*)(?!["\[])([^\s,&;]+)',
    re.IGNORECASE,
)


def redact_sensitive_text(text: str, extra_secrets: Iterable[str] = ()) -> str:
    """Che giấu token, khóa Adafruit IO, mật khẩu và hash khỏi chuỗi log."""
    if not text:
        return text

    masked = _BEARER_PATTERN.sub(r"\1[REDACTED]", text)
    masked = _AIO_KEY_PATTERN.sub("aio_[REDACTED]", masked)
    masked = _SECRET_KV_PATTERN.sub(r'\1"[REDACTED]"', masked)
    masked = _SECRET_EQ_PATTERN.sub(r"\1[REDACTED]", masked)

    for secret in extra_secrets:
        if secret and len(secret) >= 6:
            masked = masked.replace(secret, "[REDACTED]")
    return masked


class SecretRedactingFilter(logging.Filter):
    """Filter đảm bảo không có khóa bí mật hay token lọt ra log."""

    def __init__(self, extra_secrets: Iterable[str] = ()) -> None:
        super().__init__()
        self._extra_secrets = tuple(s for s in extra_secrets if s and len(s) >= 6)

    def filter(self, record: logging.LogRecord) -> bool:
        if isinstance(record.msg, str):
            record.msg = redact_sensitive_text(record.msg, self._extra_secrets)
        if record.args:
            if isinstance(record.args, dict):
                record.args = {
                    k: redact_sensitive_text(str(v), self._extra_secrets)
                    if isinstance(v, str)
                    else v
                    for k, v in record.args.items()
                }
            elif isinstance(record.args, tuple):
                record.args = tuple(
                    redact_sensitive_text(arg, self._extra_secrets)
                    if isinstance(arg, str)
                    else arg
                    for arg in record.args
                )
        return True


def configure_logging(level_name: str = "INFO", extra_secrets: Iterable[str] = ()) -> logging.Logger:
    """Cấu hình logger chuẩn có bộ lọc che thông tin nhạy cảm."""
    level = getattr(logging, level_name.upper(), logging.INFO)
    logging.basicConfig(
        level=level,
        format="%(asctime)s | %(levelname)s | %(name)s | %(message)s",
    )
    redacting_filter = SecretRedactingFilter(extra_secrets)
    root_logger = logging.getLogger()
    for handler in root_logger.handlers:
        handler.filters = [f for f in handler.filters if not isinstance(f, SecretRedactingFilter)]
        handler.addFilter(redacting_filter)

    # Tắt log chi tiết URL/header của httpx để tránh lộ đường dẫn hoặc header nếu có
    logging.getLogger("httpx").setLevel(logging.WARNING)
    logging.getLogger("httpcore").setLevel(logging.WARNING)
    return logging.getLogger("light_souls.profile_api")
