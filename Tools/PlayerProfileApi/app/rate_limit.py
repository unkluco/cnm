from collections import defaultdict, deque
import math
import threading
import time
from typing import Callable


class LoginRateLimiter:
    """Giới hạn số lần đăng nhập sai theo cửa sổ trượt (thread-safe)."""

    def __init__(
        self,
        max_attempts: int,
        window_seconds: int,
        clock: Callable[[], float] = time.monotonic,
    ) -> None:
        self._max_attempts = max(1, max_attempts)
        self._window_seconds = max(1, window_seconds)
        self._clock = clock
        self._failures: dict[str, deque[float]] = defaultdict(deque)
        self._lock = threading.Lock()

    def _prune(self, bucket: deque[float], now: float) -> None:
        cutoff = now - self._window_seconds
        while bucket and bucket[0] <= cutoff:
            bucket.popleft()

    def check_allowed(self, key: str) -> tuple[bool, int]:
        """Kiểm tra key có được phép thử đăng nhập tiếp không; trả về (allowed, retry_after)."""
        now = self._clock()
        with self._lock:
            bucket = self._failures[key]
            self._prune(bucket, now)
            if len(bucket) >= self._max_attempts:
                retry_after = max(1, math.ceil(self._window_seconds - (now - bucket[0])))
                return False, retry_after
            return True, 0

    def record_failure(self, key: str) -> None:
        """Ghi nhận một lần đăng nhập sai."""
        now = self._clock()
        with self._lock:
            bucket = self._failures[key]
            self._prune(bucket, now)
            bucket.append(now)

    def reset(self, key: str) -> None:
        """Xóa lịch sử đăng nhập sai khi đăng nhập thành công."""
        with self._lock:
            self._failures.pop(key, None)
