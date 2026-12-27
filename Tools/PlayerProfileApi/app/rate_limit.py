from collections import deque
import math
import threading
import time
from typing import Callable


class LoginRateLimiter:
    """Giới hạn số lần request theo cửa sổ trượt (thread-safe, bounded memory)."""

    def __init__(
        self,
        max_attempts: int,
        window_seconds: int,
        clock: Callable[[], float] = time.monotonic,
        max_keys: int = 10_000,
    ) -> None:
        self._max_attempts = max(1, max_attempts)
        self._window_seconds = max(1, window_seconds)
        self._clock = clock
        self._max_keys = max(1, max_keys)
        self._failures: dict[str, deque[float]] = {}
        self._lock = threading.Lock()

    def _prune(self, bucket: deque[float], now: float) -> None:
        cutoff = now - self._window_seconds
        while bucket and bucket[0] <= cutoff:
            bucket.popleft()

    def _evict_if_needed(self, now: float) -> None:
        if len(self._failures) <= self._max_keys:
            return
        empty_keys = []
        for k, bucket in self._failures.items():
            self._prune(bucket, now)
            if not bucket:
                empty_keys.append(k)
        for k in empty_keys:
            self._failures.pop(k, None)
        while len(self._failures) > self._max_keys:
            oldest_key = next(iter(self._failures))
            self._failures.pop(oldest_key, None)

    def check_allowed(self, key: str) -> tuple[bool, int]:
        """Kiểm tra key có được phép tiếp tục không; trả về (allowed, retry_after)."""
        now = self._clock()
        with self._lock:
            bucket = self._failures.get(key)
            if bucket is None:
                return True, 0
            self._prune(bucket, now)
            if not bucket:
                self._failures.pop(key, None)
                return True, 0
            if len(bucket) >= self._max_attempts:
                retry_after = max(1, math.ceil(self._window_seconds - (now - bucket[0])))
                return False, retry_after
            return True, 0

    def record_failure(self, key: str) -> None:
        """Ghi nhận một sự kiện vào bucket của key."""
        now = self._clock()
        with self._lock:
            bucket = self._failures.pop(key, None)
            if bucket is None:
                bucket = deque()
            self._prune(bucket, now)
            bucket.append(now)
            self._failures[key] = bucket
            self._evict_if_needed(now)

    def allow_and_record(self, key: str) -> tuple[bool, int]:
        """Kiểm tra và ghi nhận nguyên tử trong cùng một lock; trả về (allowed, retry_after)."""
        now = self._clock()
        with self._lock:
            bucket = self._failures.get(key)
            if bucket is not None:
                self._prune(bucket, now)
                if len(bucket) >= self._max_attempts:
                    retry_after = max(1, math.ceil(self._window_seconds - (now - bucket[0])))
                    return False, retry_after
                self._failures.pop(key, None)
            else:
                bucket = deque()
            bucket.append(now)
            self._failures[key] = bucket
            self._evict_if_needed(now)
            return True, 0

    def reset(self, key: str) -> None:
        """Xóa lịch sử của key."""
        with self._lock:
            self._failures.pop(key, None)
