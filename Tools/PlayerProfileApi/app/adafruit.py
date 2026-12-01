import json
from typing import Any, Optional
import httpx


class AdafruitError(Exception):
    """Lỗi cơ sở khi giao tiếp với Adafruit IO."""

    def __init__(
        self,
        code: str,
        message: str,
        status_code: int,
        retryable: bool,
        retry_after: Optional[int] = None,
    ) -> None:
        super().__init__(message)
        self.code = code
        self.message = message
        self.status_code = status_code
        self.retryable = retryable
        self.retry_after = retry_after


class AdafruitConfigError(AdafruitError):
    """Chưa cấu hình tài khoản hoặc khóa API Adafruit IO."""

    def __init__(self) -> None:
        super().__init__(
            code="ADAFRUIT_NOT_CONFIGURED",
            message="Adafruit IO credentials are not configured on the server.",
            status_code=503,
            retryable=False,
        )


class AdafruitTimeoutError(AdafruitError):
    """Hết thời gian chờ khi gọi Adafruit IO."""

    def __init__(self) -> None:
        super().__init__(
            code="ADAFRUIT_TIMEOUT",
            message="Timed out while communicating with Adafruit IO. Please retry.",
            status_code=504,
            retryable=True,
        )


class AdafruitRateLimitError(AdafruitError):
    """Vượt giới hạn lượt gọi Adafruit IO (HTTP 429)."""

    def __init__(self, retry_after: Optional[int] = None) -> None:
        super().__init__(
            code="ADAFRUIT_RATE_LIMITED",
            message="Adafruit IO rate limit exceeded. Please retry later.",
            status_code=429,
            retryable=True,
            retry_after=retry_after,
        )


class AdafruitUnavailableError(AdafruitError):
    """Không kết nối được tới Adafruit IO hoặc dịch vụ tạm gián đoạn."""

    def __init__(self, message: str = "Adafruit IO is temporarily unavailable. Please retry.") -> None:
        super().__init__(
            code="ADAFRUIT_UNAVAILABLE",
            message=message,
            status_code=503,
            retryable=True,
        )


class AdafruitAuthError(AdafruitError):
    """Thông tin xác thực Adafruit IO của dịch vụ không hợp lệ."""

    def __init__(self) -> None:
        super().__init__(
            code="ADAFRUIT_AUTH_FAILED",
            message="Adafruit IO rejected service credentials.",
            status_code=502,
            retryable=False,
        )


class AdafruitIOClient:
    """Client bất đồng bộ gọi REST API v2 của Adafruit IO cho các feed riêng tư."""

    def __init__(
        self,
        username: str,
        api_key: str,
        base_url: str = "https://io.adafruit.com",
        timeout_seconds: float = 8.0,
        configured: bool = True,
        transport: Optional[httpx.AsyncBaseTransport] = None,
    ) -> None:
        self._username = username.strip()
        self._api_key = api_key.strip()
        self._base_url = base_url.rstrip("/")
        self._configured = configured and bool(self._username) and bool(self._api_key)
        self._client = httpx.AsyncClient(
            base_url=self._base_url,
            timeout=httpx.Timeout(timeout_seconds),
            headers={
                "X-AIO-Key": self._api_key,
                "Accept": "application/json",
                "Content-Type": "application/json",
            },
            transport=transport,
        )

    @property
    def is_configured(self) -> bool:
        return self._configured

    async def close(self) -> None:
        await self._client.aclose()

    def _require_configured(self) -> None:
        if not self._configured:
            raise AdafruitConfigError()

    async def _request(self, method: str, path: str, json_body: Optional[dict[str, Any]] = None) -> httpx.Response:
        self._require_configured()
        try:
            response = await self._client.request(method, path, json=json_body)
        except httpx.TimeoutException as exc:
            raise AdafruitTimeoutError() from exc
        except httpx.RequestError as exc:
            raise AdafruitUnavailableError(
                "Could not reach Adafruit IO. Please check network connectivity and retry."
            ) from exc

        if response.status_code in (401, 403):
            raise AdafruitAuthError()
        if response.status_code == 429:
            retry_after_header = response.headers.get("Retry-After")
            retry_after = int(retry_after_header) if retry_after_header and retry_after_header.isdigit() else None
            raise AdafruitRateLimitError(retry_after=retry_after)
        if response.status_code >= 500:
            raise AdafruitUnavailableError()

        return response

    async def ensure_private_feed(self, feed_key: str, display_name: str) -> None:
        """Đảm bảo feed riêng tư theo playerId đã tồn tại trên Adafruit IO."""
        get_path = f"/api/v2/{self._username}/feeds/{feed_key}"
        resp = await self._request("GET", get_path)
        if resp.status_code == 200:
            return
        if resp.status_code != 404:
            raise AdafruitUnavailableError(f"Unexpected status {resp.status_code} when checking feed.")

        create_path = f"/api/v2/{self._username}/feeds"
        payload = {
            "feed": {
                "name": feed_key,
                "key": feed_key,
                "description": f"Light Souls private profile feed for {display_name}",
                "visibility": "private",
            }
        }
        create_resp = await self._request("POST", create_path, json_body=payload)
        if create_resp.status_code in (200, 201):
            return
        if create_resp.status_code == 422:
            # Feed đã tồn tại (do gọi đồng thời hoặc trùng key)
            return
        raise AdafruitUnavailableError(
            f"Unexpected status {create_resp.status_code} when creating private feed."
        )

    async def get_latest_profile(self, feed_key: str, display_name: str) -> Optional[dict[str, Any]]:
        """Đọc bản thống kê JSON mới nhất trực tiếp từ feed riêng tư của người chơi."""
        data_path = f"/api/v2/{self._username}/feeds/{feed_key}/data/last"
        resp = await self._request("GET", data_path)

        if resp.status_code == 404:
            # Đảm bảo feed tồn tại (phân biệt feed chưa có dữ liệu với lỗi kết nối/mất feed)
            await self.ensure_private_feed(feed_key, display_name)
            return None

        if resp.status_code != 200:
            raise AdafruitUnavailableError(f"Unexpected status {resp.status_code} when reading feed.")

        body = resp.json()
        raw_value = body.get("value")
        if raw_value is None or raw_value == "":
            return None

        if isinstance(raw_value, dict):
            return raw_value

        try:
            parsed = json.loads(str(raw_value))
        except json.JSONDecodeError as exc:
            raise AdafruitUnavailableError("Corrupted profile JSON payload on Adafruit IO.") from exc

        if not isinstance(parsed, dict):
            raise AdafruitUnavailableError("Unexpected profile payload format on Adafruit IO.")
        return parsed

    async def save_profile_snapshot(
        self,
        feed_key: str,
        display_name: str,
        snapshot: dict[str, Any],
    ) -> dict[str, Any]:
        """Ghi bản thống kê JSON lên feed riêng tư và chỉ xác nhận khi Adafruit IO trả về thành công."""
        await self.ensure_private_feed(feed_key, display_name)

        data_path = f"/api/v2/{self._username}/feeds/{feed_key}/data"
        serialized_value = json.dumps(snapshot, separators=(",", ":"), ensure_ascii=False)
        resp = await self._request("POST", data_path, json_body={"value": serialized_value})

        if resp.status_code not in (200, 201):
            raise AdafruitUnavailableError(f"Unexpected status {resp.status_code} when writing feed.")

        return snapshot
