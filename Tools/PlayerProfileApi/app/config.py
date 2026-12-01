from functools import lru_cache
from pydantic import Field
from pydantic_settings import BaseSettings, SettingsConfigDict


class Settings(BaseSettings):
    """Cấu hình dịch vụ đọc từ biến môi trường hoặc file .env."""

    model_config = SettingsConfigDict(
        env_file=".env",
        env_file_encoding="utf-8",
        extra="ignore",
    )

    adafruit_io_username: str = Field(default="", alias="ADAFRUIT_IO_USERNAME")
    adafruit_io_key: str = Field(default="", alias="ADAFRUIT_IO_KEY")
    adafruit_io_base_url: str = Field(default="https://io.adafruit.com", alias="ADAFRUIT_IO_BASE_URL")
    adafruit_io_timeout_seconds: float = Field(default=8.0, alias="ADAFRUIT_IO_TIMEOUT_SECONDS")
    adafruit_io_feed_prefix: str = Field(default="", alias="ADAFRUIT_IO_FEED_PREFIX")

    jwt_secret: str = Field(
        default="dev-only-change-jwt-secret-min-32-chars",
        alias="JWT_SECRET",
    )
    access_token_ttl_seconds: int = Field(default=3600, alias="ACCESS_TOKEN_TTL_SECONDS")

    login_rate_limit_max_attempts: int = Field(default=5, alias="LOGIN_RATE_LIMIT_MAX_ATTEMPTS")
    login_rate_limit_window_seconds: int = Field(default=60, alias="LOGIN_RATE_LIMIT_WINDOW_SECONDS")

    sqlite_db_path: str = Field(default="/data/player_profiles.db", alias="SQLITE_DB_PATH")
    log_level: str = Field(default="INFO", alias="LOG_LEVEL")

    @property
    def adafruit_configured(self) -> bool:
        """Kiểm tra đã cấu hình thông tin Adafruit IO thật hay chưa."""
        username = self.adafruit_io_username.strip()
        key = self.adafruit_io_key.strip()
        if not username or not key:
            return False
        if username == "your_adafruit_username" or key.startswith("aio_replace_"):
            return False
        return True


@lru_cache
def get_settings() -> Settings:
    """Trả về cấu hình singleton cho tiến trình API."""
    return Settings()
