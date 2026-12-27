from contextlib import asynccontextmanager
from datetime import datetime, timezone
import base64
import json
import re
from typing import Callable, Optional

from fastapi import Depends, FastAPI, Header, HTTPException, Query, Request, status
from fastapi.responses import JSONResponse
from pydantic import ValidationError

from app.adafruit import AdafruitError, AdafruitIOClient
from app.config import Settings, get_settings
from app.database import (
    DailyDigestConflictError,
    DuplicateUsernameError,
    PlayerDatabase,
    PlayerRecord,
    ProgressionVersionConflictError,
    SaveVersionConflictError,
)
from app.logging_utils import configure_logging
from app.rate_limit import LoginRateLimiter
from app.replay import MAX_PAYLOAD_BYTES, VERIFICATION_MODE, _is_valid_utc_day, verify_daily_replay
from app.schemas import (
    DailyGhostEntryResponse,
    DailyGhostListResponse,
    DailyLeaderboardEntryResponse,
    DailyLeaderboardResponse,
    DeviceProgressionCounter,
    ErrorDetail,
    ErrorResponse,
    GravestoneEntryResponse,
    GravestoneListResponse,
    HealthResponse,
    LoginRequest,
    LoginResponse,
    PlayerIdentity,
    PlayerProfileResponse,
    PlayerProgressionResponse,
    PlayerSaveResponse,
    PlayerStats,
    RegisterRequest,
    RegisterResponse,
    RuneMasteryEntry,
    SCHEMA_VERSION,
    SaveSlotRecord,
    SubmitDailyReplayResponse,
    TelemetryBatchRequest,
    TelemetryBatchResponse,
    TelemetrySummaryResponse,
    UpdatePlayerProgressionRequest,
    UpdatePlayerSaveRequest,
    UpdateStatsRequest,
    UploadDailyGhostRequest,
    UploadDailyGhostResponse,
    UploadGravestoneRequest,
    UploadGravestoneResponse,
    VerifyDailyReplayRequest,
    VerifyDailyReplayResponse,
)
from app.security import (
    DUMMY_PASSWORD_HASH,
    TokenVerificationError,
    create_access_token,
    decode_access_token,
    generate_player_id,
    hash_password,
    verify_password,
)


APP_VERSION = "1.0.0"

_NO_CACHE_PREFIXES = ("/auth/", "/me/", "/v1/daily/", "/v1/me/", "/v1/telemetry/", "/v1/ghosts/", "/v1/gravestones/")
_MAX_TELEMETRY_BYTES = 32768
_MAX_GHOST_WIRE_BYTES = 16384
_MAX_GRAVESTONE_WIRE_BYTES = 2048
_DUNGEON_ID_RE = re.compile(r"^[a-zA-Z0-9_.-]{1,48}$")
_FORBIDDEN_TELEMETRY_KEYS = frozenset({
    "points", "strokes", "rawstroke", "rawstrokes", "rawpoints",
    "email", "emailaddress", "password", "passwd", "pwd",
    "token", "accesstoken", "refreshtoken", "idtoken", "jwt",
    "secret", "apikey", "api_key", "authorization", "cookie",
    "privatekey", "private_key", "phone", "phonenumber",
    "ip", "ipaddress", "address", "username", "playername",
    "creditcard", "cardnumber", "ssn",
})
_FORBIDDEN_SOCIAL_KEYS = _FORBIDDEN_TELEMETRY_KEYS

_EMAIL_RE = re.compile(r"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b")
_BEARER_VALUE_RE = re.compile(r"\bBearer\s+[A-Za-z0-9\-_\.=]{8,}", re.IGNORECASE)
_JWT_RE = re.compile(r"\beyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}")
_API_KEY_RE = re.compile(
    r"\b(?:aio_[A-Za-z0-9]{8,}|AKIA[0-9A-Z]{16}|ghp_[A-Za-z0-9]{20,}|sk_live_[A-Za-z0-9]{10,}|sk-[A-Za-z0-9_-]{16,})\b"
)
_SECRET_KV_VALUE_RE = re.compile(
    r"\b(?:password|passwd|pwd|secret|token|accesstoken|api[_-]?key|authorization|cookie|private[_-]?key)\s*[:=]\s*\S+",
    re.IGNORECASE,
)
_PEM_KEY_RE = re.compile(r"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----")
_IPV4_RE = re.compile(r"\b(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)\b")
_PHONE_CANDIDATE_RE = re.compile(r"(?<!\w)(?:\+?\d[\d\s().-]{8,18}\d)(?!\w)")
_CC_CANDIDATE_RE = re.compile(r"(?<!\d)(?:\d[ -]?){12,18}\d(?!\d)")


def _passes_luhn(digits: str) -> bool:
    total = 0
    reverse_digits = digits[::-1]
    for idx, ch in enumerate(reverse_digits):
        n = int(ch)
        if idx % 2 == 1:
            n *= 2
            if n > 9:
                n -= 9
        total += n
    return total % 10 == 0


def _detect_sensitive_text(text: str) -> Optional[str]:
    if not text:
        return None
    if _PEM_KEY_RE.search(text):
        return "private_key"
    if _EMAIL_RE.search(text):
        return "email"
    if _BEARER_VALUE_RE.search(text) or _JWT_RE.search(text):
        return "jwt_or_bearer"
    if _API_KEY_RE.search(text):
        return "api_key"
    if _SECRET_KV_VALUE_RE.search(text):
        return "secret_kv"
    if _IPV4_RE.search(text):
        return "ipv4"
    for match in _CC_CANDIDATE_RE.finditer(text):
        digits = "".join(ch for ch in match.group(0) if ch.isdigit())
        if 13 <= len(digits) <= 19 and _passes_luhn(digits):
            return "credit_card"
    for match in _PHONE_CANDIDATE_RE.finditer(text):
        candidate = match.group(0)
        digits = "".join(ch for ch in candidate if ch.isdigit())
        if 10 <= len(digits) <= 15:
            return "phone"
    return None


def _contains_sensitive_telemetry_value(obj) -> Optional[str]:
    if isinstance(obj, str):
        return _detect_sensitive_text(obj)
    if isinstance(obj, dict):
        for v in obj.values():
            found = _contains_sensitive_telemetry_value(v)
            if found is not None:
                return found
    elif isinstance(obj, list):
        for item in obj:
            found = _contains_sensitive_telemetry_value(item)
            if found is not None:
                return found
    return None


def _contains_forbidden_key(obj, forbidden_keys) -> Optional[str]:
    if isinstance(obj, dict):
        for k, v in obj.items():
            if isinstance(k, str) and k.strip().lower() in forbidden_keys:
                return k
            found = _contains_forbidden_key(v, forbidden_keys)
            if found is not None:
                return found
    elif isinstance(obj, list):
        for item in obj:
            found = _contains_forbidden_key(item, forbidden_keys)
            if found is not None:
                return found
    return None


def _contains_forbidden_telemetry_key(obj) -> Optional[str]:
    return _contains_forbidden_key(obj, _FORBIDDEN_TELEMETRY_KEYS)


class SecurityHeadersMiddleware:
    """Pure ASGI middleware adding defensive HTTP response headers without body buffering."""

    def __init__(self, app) -> None:
        self.app = app

    async def __call__(self, scope, receive, send) -> None:
        if scope.get("type") != "http":
            await self.app(scope, receive, send)
            return

        path = scope.get("path", "")
        no_cache = path.startswith(_NO_CACHE_PREFIXES)

        async def send_with_headers(message) -> None:
            if message.get("type") == "http.response.start":
                raw_headers = list(message.get("headers") or [])
                existing = {name.lower() for name, _ in raw_headers}
                defaults = [
                    (b"x-content-type-options", b"nosniff"),
                    (b"x-frame-options", b"DENY"),
                    (b"referrer-policy", b"no-referrer"),
                ]
                if no_cache:
                    defaults.append((b"cache-control", b"no-store"))
                for key, value in defaults:
                    if key not in existing:
                        raw_headers.append((key, value))
                message = {**message, "headers": raw_headers}
            await send(message)

        await self.app(scope, receive, send_with_headers)


class AppStateContainer:
    """Chứa các dependency dùng chung trong vòng đời ứng dụng."""

    def __init__(
        self,
        settings: Settings,
        db: PlayerDatabase,
        adafruit: AdafruitIOClient,
        rate_limiter: LoginRateLimiter,
        register_rate_limiter: LoginRateLimiter,
        social_rate_limiter: LoginRateLimiter,
        telemetry_ip_rate_limiter: LoginRateLimiter,
        telemetry_session_rate_limiter: LoginRateLimiter,
        utc_now_provider: Callable[[], datetime],
        logger,
    ) -> None:
        self.settings = settings
        self.db = db
        self.adafruit = adafruit
        self.rate_limiter = rate_limiter
        self.register_rate_limiter = register_rate_limiter
        self.social_rate_limiter = social_rate_limiter
        self.telemetry_ip_rate_limiter = telemetry_ip_rate_limiter
        self.telemetry_session_rate_limiter = telemetry_session_rate_limiter
        self.utc_now_provider = utc_now_provider
        self.logger = logger


def _raise_api_error(
    status_code: int,
    code: str,
    message: str,
    retryable: bool = False,
    headers: Optional[dict[str, str]] = None,
) -> None:
    raise HTTPException(
        status_code=status_code,
        detail={"code": code, "message": message, "retryable": retryable},
        headers=headers,
    )


def create_app(
    custom_settings: Optional[Settings] = None,
    custom_adafruit: Optional[AdafruitIOClient] = None,
    custom_rate_limiter: Optional[LoginRateLimiter] = None,
    custom_register_rate_limiter: Optional[LoginRateLimiter] = None,
    custom_social_rate_limiter: Optional[LoginRateLimiter] = None,
    custom_telemetry_rate_limiter: Optional[LoginRateLimiter] = None,
    custom_telemetry_session_rate_limiter: Optional[LoginRateLimiter] = None,
    utc_now_provider: Optional[Callable[[], datetime]] = None,
) -> FastAPI:
    """Khởi tạo ứng dụng FastAPI (hỗ trợ inject cấu hình/transport khi test)."""
    settings = custom_settings or get_settings()
    logger = configure_logging(
        settings.log_level,
        extra_secrets=[settings.adafruit_io_key, settings.jwt_secret],
    )
    db = PlayerDatabase(settings.sqlite_db_path)
    db.init_db()

    adafruit = custom_adafruit or AdafruitIOClient(
        username=settings.adafruit_io_username,
        api_key=settings.adafruit_io_key,
        base_url=settings.adafruit_io_base_url,
        timeout_seconds=settings.adafruit_io_timeout_seconds,
        configured=settings.adafruit_configured,
    )
    rate_limiter = custom_rate_limiter or LoginRateLimiter(
        max_attempts=settings.login_rate_limit_max_attempts,
        window_seconds=settings.login_rate_limit_window_seconds,
    )
    register_rate_limiter = custom_register_rate_limiter or LoginRateLimiter(
        max_attempts=settings.register_rate_limit_max_attempts,
        window_seconds=settings.register_rate_limit_window_seconds,
    )
    social_rate_limiter = custom_social_rate_limiter or LoginRateLimiter(
        max_attempts=30,
        window_seconds=60,
    )
    telemetry_ip_rate_limiter = custom_telemetry_rate_limiter or LoginRateLimiter(
        max_attempts=settings.telemetry_ip_rate_limit_max_requests,
        window_seconds=settings.telemetry_rate_limit_window_seconds,
    )
    telemetry_session_rate_limiter = (
        custom_telemetry_session_rate_limiter
        or custom_telemetry_rate_limiter
        or LoginRateLimiter(
            max_attempts=settings.telemetry_session_rate_limit_max_requests,
            window_seconds=settings.telemetry_rate_limit_window_seconds,
        )
    )
    now_provider = utc_now_provider or (lambda: datetime.now(timezone.utc))

    state = AppStateContainer(
        settings=settings,
        db=db,
        adafruit=adafruit,
        rate_limiter=rate_limiter,
        register_rate_limiter=register_rate_limiter,
        social_rate_limiter=social_rate_limiter,
        telemetry_ip_rate_limiter=telemetry_ip_rate_limiter,
        telemetry_session_rate_limiter=telemetry_session_rate_limiter,
        utc_now_provider=now_provider,
        logger=logger,
    )

    @asynccontextmanager
    async def lifespan(_: FastAPI):
        db.init_db()
        logger.info("Player Profile API started (adafruitConfigured=%s)", adafruit.is_configured)
        try:
            yield
        finally:
            await adafruit.close()
            logger.info("Player Profile API stopped")

    app = FastAPI(
        title="Light Souls Player Profile Cloud API",
        description="API đăng ký, đăng nhập và đồng bộ hồ sơ thống kê người chơi với Docker SQLite + Adafruit IO.",
        version=APP_VERSION,
        lifespan=lifespan,
    )
    app.add_middleware(SecurityHeadersMiddleware)
    app.state.container = state

    @app.exception_handler(HTTPException)
    async def http_exception_handler(_: Request, exc: HTTPException) -> JSONResponse:
        if isinstance(exc.detail, dict) and "code" in exc.detail:
            detail_obj = ErrorDetail(
                code=str(exc.detail["code"]),
                message=str(exc.detail.get("message", "Request failed.")),
                retryable=bool(exc.detail.get("retryable", False)),
            )
        else:
            detail_obj = ErrorDetail(
                code=f"HTTP_{exc.status_code}",
                message=str(exc.detail),
                retryable=False,
            )

        body = ErrorResponse(detail=detail_obj.message, error=detail_obj).model_dump()
        return JSONResponse(status_code=exc.status_code, content=body, headers=exc.headers)

    @app.exception_handler(AdafruitError)
    async def adafruit_error_handler(_: Request, exc: AdafruitError) -> JSONResponse:
        logger.warning("Adafruit IO error code=%s status=%s retryable=%s", exc.code, exc.status_code, exc.retryable)
        headers = {"Retry-After": str(exc.retry_after)} if exc.retry_after else None
        body = ErrorResponse(
            detail=exc.message,
            error=ErrorDetail(code=exc.code, message=exc.message, retryable=exc.retryable),
        ).model_dump()
        return JSONResponse(status_code=exc.status_code, content=body, headers=headers)

    def get_container() -> AppStateContainer:
        return app.state.container

    def get_current_player(
        authorization: Optional[str] = Header(default=None),
        container: AppStateContainer = Depends(get_container),
    ) -> PlayerRecord:
        if not authorization or not authorization.startswith("Bearer "):
            _raise_api_error(
                status.HTTP_401_UNAUTHORIZED,
                "MISSING_BEARER_TOKEN",
                "Missing or malformed Authorization Bearer token.",
                headers={"WWW-Authenticate": "Bearer"},
            )

        token = authorization[len("Bearer ") :].strip()
        if not token:
            _raise_api_error(
                status.HTTP_401_UNAUTHORIZED,
                "MISSING_BEARER_TOKEN",
                "Missing or malformed Authorization Bearer token.",
                headers={"WWW-Authenticate": "Bearer"},
            )

        try:
            payload = decode_access_token(token, container.settings.jwt_secret)
        except TokenVerificationError as exc:
            _raise_api_error(
                status.HTTP_401_UNAUTHORIZED,
                exc.code,
                exc.message,
                headers={"WWW-Authenticate": "Bearer"},
            )

        player = container.db.get_player_by_id(payload.player_id)
        if player is None:
            _raise_api_error(
                status.HTTP_401_UNAUTHORIZED,
                "PLAYER_NOT_FOUND",
                "Authenticated player account no longer exists.",
                headers={"WWW-Authenticate": "Bearer"},
            )
        return player

    @app.get("/health", response_model=HealthResponse, tags=["System"])
    async def health(container: AppStateContainer = Depends(get_container)) -> HealthResponse:
        return HealthResponse(
            status="ok",
            service="light-souls-player-profile-api",
            version=APP_VERSION,
            adafruitConfigured=container.adafruit.is_configured,
            timestamp=datetime.now(timezone.utc).isoformat(),
        )

    @app.post(
        "/auth/register",
        response_model=RegisterResponse,
        status_code=status.HTTP_201_CREATED,
        tags=["Auth"],
    )
    async def register(
        request: Request,
        request_body: RegisterRequest,
        container: AppStateContainer = Depends(get_container),
    ) -> RegisterResponse:
        client_host = request.client.host if request.client else "unknown"
        allowed, retry_after = container.register_rate_limiter.allow_and_record(f"reg_ip:{client_host}")
        if not allowed:
            container.logger.warning("Register rate limited client=%s", client_host)
            _raise_api_error(
                status.HTTP_429_TOO_MANY_REQUESTS,
                "TOO_MANY_REGISTER_ATTEMPTS",
                "Too many registration attempts. Please try again later.",
                retryable=True,
                headers={"Retry-After": str(retry_after)},
            )

        player_id = generate_player_id()
        feed_key = f"{container.settings.adafruit_io_feed_prefix.strip()}{player_id}"
        password_hash = hash_password(request_body.password)

        try:
            record = container.db.create_player(
                player_id=player_id,
                username=request_body.username,
                display_name=request_body.displayName,
                password_hash=password_hash,
                feed_key=feed_key,
            )
        except DuplicateUsernameError:
            container.logger.info("Register rejected: duplicate username")
            _raise_api_error(
                status.HTTP_409_CONFLICT,
                "USERNAME_TAKEN",
                "Username is already taken.",
            )

        # Tạo sẵn feed riêng tư trên Adafruit IO nếu dịch vụ đã cấu hình; nếu tạm gián đoạn sẽ tự tạo ở lần đọc/ghi đầu
        if container.adafruit.is_configured:
            try:
                await container.adafruit.ensure_private_feed(record.feed_key, record.display_name)
            except AdafruitError as exc:
                container.logger.warning(
                    "Deferred private feed creation for playerId=%s due to upstream error code=%s",
                    record.player_id,
                    exc.code,
                )

        container.logger.info("Registered player playerId=%s", record.player_id)
        return RegisterResponse(
            playerId=record.player_id,
            username=record.username,
            displayName=record.display_name,
            feedKey=record.feed_key,
        )

    @app.post("/auth/login", response_model=LoginResponse, tags=["Auth"])
    async def login(
        request: Request,
        request_body: LoginRequest,
        container: AppStateContainer = Depends(get_container),
    ) -> LoginResponse:
        client_host = request.client.host if request.client else "unknown"
        normalized_username = request_body.username.strip().lower()
        ip_key = f"ip:{client_host}"
        user_key = f"ip_user:{client_host}:{normalized_username}"

        for key in (ip_key, user_key):
            allowed, retry_after = container.rate_limiter.check_allowed(key)
            if not allowed:
                container.logger.warning("Login rate limited client=%s", client_host)
                _raise_api_error(
                    status.HTTP_429_TOO_MANY_REQUESTS,
                    "TOO_MANY_LOGIN_ATTEMPTS",
                    "Too many failed login attempts. Please try again later.",
                    retryable=True,
                    headers={"Retry-After": str(retry_after)},
                )

        player = container.db.get_player_by_username(request_body.username)
        if player is None:
            verify_password(request_body.password, DUMMY_PASSWORD_HASH)
            is_valid = False
        else:
            is_valid = verify_password(request_body.password, player.password_hash)
        if not is_valid:
            container.rate_limiter.record_failure(ip_key)
            container.rate_limiter.record_failure(user_key)
            container.logger.info("Login failed for client=%s", client_host)
            _raise_api_error(
                status.HTTP_401_UNAUTHORIZED,
                "INVALID_CREDENTIALS",
                "Invalid username or password.",
            )

        # Keep ip_key failures to prevent spray attacks resetting IP quota via a valid account
        container.rate_limiter.reset(user_key)

        ttl = container.settings.access_token_ttl_seconds
        token, expires_at = create_access_token(
            player_id=player.player_id,
            username=player.username,
            ttl_seconds=ttl,
            secret=container.settings.jwt_secret,
        )

        container.logger.info("Login succeeded for playerId=%s", player.player_id)
        return LoginResponse(
            accessToken=token,
            tokenType="Bearer",
            expiresAt=expires_at.isoformat(),
            expiresInSeconds=ttl,
            player=PlayerIdentity(
                playerId=player.player_id,
                username=player.username,
                displayName=player.display_name,
            ),
        )

    @app.get("/me/profile", response_model=PlayerProfileResponse, tags=["Profile"])
    async def get_my_profile(
        player: PlayerRecord = Depends(get_current_player),
        container: AppStateContainer = Depends(get_container),
    ) -> PlayerProfileResponse:
        latest = await container.adafruit.get_latest_profile(player.feed_key, player.display_name)
        if latest is None:
            return PlayerProfileResponse(
                schemaVersion=SCHEMA_VERSION,
                playerId=player.player_id,
                displayName=player.display_name,
                stats=PlayerStats(),
                updatedAt=None,
            )

        raw_stats = latest.get("stats") or {}
        stats = PlayerStats(
            runsCompleted=max(0, int(raw_stats.get("runsCompleted", 0))),
            dungeonsEntered=max(0, int(raw_stats.get("dungeonsEntered", 0))),
            combatRoomsCleared=max(0, int(raw_stats.get("combatRoomsCleared", 0))),
            bossesDefeated=max(0, int(raw_stats.get("bossesDefeated", 0))),
        )
        return PlayerProfileResponse(
            schemaVersion=int(latest.get("schemaVersion", SCHEMA_VERSION)),
            playerId=player.player_id,
            displayName=player.display_name,
            stats=stats,
            updatedAt=latest.get("updatedAt"),
        )

    @app.put("/me/stats", response_model=PlayerProfileResponse, tags=["Profile"])
    async def update_my_stats(
        request_body: UpdateStatsRequest,
        player: PlayerRecord = Depends(get_current_player),
        container: AppStateContainer = Depends(get_container),
    ) -> PlayerProfileResponse:
        # Đọc bản mới nhất từ Adafruit IO để bảo toàn tổng tích lũy đơn điệu (gửi lại cùng dữ liệu -> cùng tổng)
        latest = await container.adafruit.get_latest_profile(player.feed_key, player.display_name)
        prev_stats = (latest or {}).get("stats") or {}

        merged_stats = PlayerStats(
            runsCompleted=max(int(prev_stats.get("runsCompleted", 0)), request_body.runsCompleted),
            dungeonsEntered=max(int(prev_stats.get("dungeonsEntered", 0)), request_body.dungeonsEntered),
            combatRoomsCleared=max(int(prev_stats.get("combatRoomsCleared", 0)), request_body.combatRoomsCleared),
            bossesDefeated=max(int(prev_stats.get("bossesDefeated", 0)), request_body.bossesDefeated),
        )

        now_iso = datetime.now(timezone.utc).isoformat()
        snapshot = PlayerProfileResponse(
            schemaVersion=SCHEMA_VERSION,
            playerId=player.player_id,
            displayName=player.display_name,
            stats=merged_stats,
            updatedAt=now_iso,
        )

        await container.adafruit.save_profile_snapshot(
            feed_key=player.feed_key,
            display_name=player.display_name,
            snapshot=snapshot.model_dump(),
        )
        container.logger.info("Saved profile stats for playerId=%s", player.player_id)
        return snapshot

    @app.get("/me/save", response_model=PlayerSaveResponse, tags=["Save"])
    async def get_my_save(
        player: PlayerRecord = Depends(get_current_player),
        container: AppStateContainer = Depends(get_container),
    ) -> PlayerSaveResponse:
        saved = container.db.get_player_save(player.player_id)
        if saved is None:
            return PlayerSaveResponse(
                schemaVersion=SCHEMA_VERSION,
                playerId=player.player_id,
                coins=0,
                inventorySlots=[],
                hasSave=False,
                saveVersion=0,
                updatedAt=None,
            )

        parsed_slots = [SaveSlotRecord(**slot) for slot in saved.inventory_slots]
        return PlayerSaveResponse(
            schemaVersion=SCHEMA_VERSION,
            playerId=player.player_id,
            coins=saved.coins,
            inventorySlots=parsed_slots,
            hasSave=True,
            saveVersion=saved.save_version,
            updatedAt=saved.updated_at,
        )

    @app.put("/me/save", response_model=PlayerSaveResponse, tags=["Save"])
    async def update_my_save(
        request_body: UpdatePlayerSaveRequest,
        player: PlayerRecord = Depends(get_current_player),
        container: AppStateContainer = Depends(get_container),
    ) -> PlayerSaveResponse:
        slot_dicts = [slot.model_dump() for slot in request_body.inventorySlots]
        try:
            saved = container.db.upsert_player_save(
                player_id=player.player_id,
                coins=request_body.coins,
                inventory_slots=slot_dicts,
                expected_version=request_body.saveVersion,
            )
        except SaveVersionConflictError as exc:
            _raise_api_error(
                status_code=status.HTTP_409_CONFLICT,
                code="SAVE_VERSION_CONFLICT",
                message=f"Server has newer save (v{exc.current_version}). Refresh /me/save first.",
                retryable=False,
            )

        container.logger.info(
            "Saved inventory & coins for playerId=%s (coins=%s, slots=%s, v=%s)",
            player.player_id,
            saved.coins,
            len(slot_dicts),
            saved.save_version,
        )
        return PlayerSaveResponse(
            schemaVersion=SCHEMA_VERSION,
            playerId=player.player_id,
            coins=saved.coins,
            inventorySlots=request_body.inventorySlots,
            hasSave=True,
            saveVersion=saved.save_version,
            updatedAt=saved.updated_at,
        )

    async def _parse_and_verify_daily_replay(request: Request, container: AppStateContainer):
        raw_body = await request.body()
        if len(raw_body) > MAX_PAYLOAD_BYTES:
            _raise_api_error(
                status_code=413,
                code="REPLAY_PAYLOAD_TOO_LARGE",
                message=f"Replay payload exceeds {MAX_PAYLOAD_BYTES} bytes.",
                retryable=False,
            )

        try:
            raw_payload = json.loads(raw_body.decode("utf-8"))
        except (UnicodeDecodeError, json.JSONDecodeError):
            _raise_api_error(
                status_code=status.HTTP_400_BAD_REQUEST,
                code="INVALID_REPLAY_JSON",
                message="Replay body must be valid UTF-8 JSON.",
                retryable=False,
            )

        if not isinstance(raw_payload, dict):
            _raise_api_error(
                status_code=status.HTTP_400_BAD_REQUEST,
                code="INVALID_REPLAY_JSON",
                message="Replay JSON must be an object.",
                retryable=False,
            )

        try:
            validated = VerifyDailyReplayRequest.model_validate(raw_payload)
        except ValidationError as exc:
            _raise_api_error(
                status_code=status.HTTP_422_UNPROCESSABLE_ENTITY,
                code="INVALID_REPLAY_SCHEMA",
                message=f"Invalid replay payload schema: {exc.error_count()} validation error(s).",
                retryable=False,
            )

        server_utc_day = container.utc_now_provider().astimezone(timezone.utc).strftime("%Y-%m-%d")
        result = verify_daily_replay(
            validated.model_dump(),
            raw_byte_length=len(raw_body),
            server_utc_day=server_utc_day,
            grace_days=container.settings.daily_submit_grace_days,
        )
        return validated, result, server_utc_day

    @app.post("/v1/daily/verify", response_model=VerifyDailyReplayResponse, tags=["Daily"])
    async def verify_daily_run(
        request: Request,
        player: PlayerRecord = Depends(get_current_player),
        container: AppStateContainer = Depends(get_container),
    ) -> VerifyDailyReplayResponse:
        _, result, server_utc_day = await _parse_and_verify_daily_replay(request, container)
        container.logger.info(
            "Verified daily replay for playerId=%s utcDay=%s accepted=%s reason=%s computedScore=%s",
            player.player_id,
            result.utc_day,
            result.accepted,
            result.reason,
            result.computed_score,
        )
        return VerifyDailyReplayResponse(
            accepted=result.accepted,
            utcDay=result.utc_day,
            seed=result.seed,
            reason=result.reason,
            eventsCount=result.events_count,
            checkpointsCount=result.checkpoints_count,
            finalDigest=result.final_digest,
            experimental=True,
            verificationMode=result.verification_mode,
            computedScore=result.computed_score,
            serverUtcDay=server_utc_day,
        )

    @app.post("/v1/daily/submit", response_model=SubmitDailyReplayResponse, tags=["Daily"])
    async def submit_daily_run(
        request: Request,
        player: PlayerRecord = Depends(get_current_player),
        container: AppStateContainer = Depends(get_container),
    ) -> SubmitDailyReplayResponse:
        validated, result, server_utc_day = await _parse_and_verify_daily_replay(request, container)
        if not result.accepted:
            container.logger.info(
                "Rejected daily submit for playerId=%s utcDay=%s reason=%s",
                player.player_id,
                result.utc_day,
                result.reason,
            )
            return SubmitDailyReplayResponse(
                accepted=False,
                utcDay=result.utc_day,
                seed=result.seed,
                reason=result.reason,
                eventsCount=result.events_count,
                checkpointsCount=result.checkpoints_count,
                finalDigest=result.final_digest,
                experimental=True,
                verificationMode=result.verification_mode,
                computedScore=0,
                serverUtcDay=server_utc_day,
            )

        # Store server-recomputed authoritative score (never trust client checkpoint score)
        score = result.computed_score
        last_event_tick = validated.events[-1].tick if validated.events else 0
        last_checkpoint_tick = validated.checkpoints[-1].tick if validated.checkpoints else 0
        ticks = max(last_event_tick, last_checkpoint_tick)

        try:
            saved = container.db.submit_daily_run(
                utc_day=result.utc_day,
                player_id=player.player_id,
                display_name=player.display_name,
                score=score,
                ticks=ticks,
                final_digest=result.final_digest,
            )
        except DailyDigestConflictError as exc:
            _raise_api_error(
                status_code=status.HTTP_409_CONFLICT,
                code="DAILY_DIGEST_CONFLICT",
                message=str(exc),
                retryable=False,
            )

        container.logger.info(
            "Submitted daily replay for playerId=%s utcDay=%s score=%s ticks=%s best=%s rank=%s pb=%s dup=%s",
            player.player_id,
            saved.utc_day,
            saved.score,
            saved.ticks,
            saved.best_score,
            saved.rank,
            saved.is_personal_best,
            saved.duplicate,
        )
        return SubmitDailyReplayResponse(
            accepted=True,
            utcDay=result.utc_day,
            seed=result.seed,
            reason=result.reason,
            eventsCount=result.events_count,
            checkpointsCount=result.checkpoints_count,
            finalDigest=result.final_digest,
            score=saved.score,
            ticks=saved.ticks,
            bestScore=saved.best_score,
            bestTicks=saved.best_ticks,
            rank=saved.rank,
            isPersonalBest=saved.is_personal_best,
            duplicate=saved.duplicate,
            submittedAt=saved.submitted_at,
            experimental=True,
            verificationMode=result.verification_mode,
            computedScore=result.computed_score,
            serverUtcDay=server_utc_day,
        )

    @app.get("/v1/daily/leaderboard", response_model=DailyLeaderboardResponse, tags=["Daily"])
    async def get_daily_leaderboard(
        utcDay: Optional[str] = Query(default=None),
        limit: int = Query(default=20, ge=1, le=100),
        container: AppStateContainer = Depends(get_container),
    ) -> DailyLeaderboardResponse:
        server_utc_day = container.utc_now_provider().astimezone(timezone.utc).strftime("%Y-%m-%d")
        target_day = utcDay if utcDay is not None else server_utc_day
        if not _is_valid_utc_day(target_day):
            _raise_api_error(
                status_code=status.HTTP_422_UNPROCESSABLE_ENTITY,
                code="INVALID_UTC_DAY",
                message="utcDay must be a valid YYYY-MM-DD calendar date.",
                retryable=False,
            )

        entries = container.db.get_daily_leaderboard(target_day, limit=limit)
        return DailyLeaderboardResponse(
            utcDay=target_day,
            entries=[
                DailyLeaderboardEntryResponse(
                    rank=entry.rank,
                    playerId=entry.player_id,
                    displayName=entry.display_name,
                    bestScore=entry.best_score,
                    bestTicks=entry.best_ticks,
                    finalDigest=entry.final_digest,
                    submittedAt=entry.submitted_at,
                )
                for entry in entries
            ],
            totalEntries=len(entries),
            experimental=True,
            verificationMode=VERIFICATION_MODE,
            serverUtcDay=server_utc_day,
        )

    @app.get("/v1/me/progression", response_model=PlayerProgressionResponse, tags=["Progression"])
    async def get_my_progression(
        player: PlayerRecord = Depends(get_current_player),
        container: AppStateContainer = Depends(get_container),
    ) -> PlayerProgressionResponse:
        prog = container.db.get_player_progression(player.player_id)
        if prog is None:
            return PlayerProgressionResponse(
                schemaVersion=SCHEMA_VERSION,
                playerId=player.player_id,
                hasProgression=False,
                progressionVersion=0,
            )

        return PlayerProgressionResponse(
            schemaVersion=SCHEMA_VERSION,
            playerId=player.player_id,
            roomsCleared=prog.rooms_cleared,
            bossesDefeated=prog.bosses_defeated,
            dailyRunsCompleted=prog.daily_runs_completed,
            runeMastery=[RuneMasteryEntry(**item) for item in prog.rune_mastery],
            unlockedAchievementIds=prog.unlocked_achievement_ids,
            deviceCounters=[DeviceProgressionCounter(**dc) for dc in prog.device_counters],
            hasProgression=True,
            progressionVersion=prog.progression_version,
            updatedAt=prog.updated_at,
        )

    @app.put("/v1/me/progression", response_model=PlayerProgressionResponse, tags=["Progression"])
    async def update_my_progression(
        request_body: UpdatePlayerProgressionRequest,
        player: PlayerRecord = Depends(get_current_player),
        container: AppStateContainer = Depends(get_container),
    ) -> PlayerProgressionResponse:
        mastery_dicts = [entry.model_dump() for entry in request_body.runeMastery]
        device_counter_dicts = [entry.model_dump() for entry in request_body.deviceCounters]
        try:
            saved = container.db.upsert_player_progression(
                player_id=player.player_id,
                rooms_cleared=request_body.roomsCleared,
                bosses_defeated=request_body.bossesDefeated,
                daily_runs_completed=request_body.dailyRunsCompleted,
                rune_mastery=mastery_dicts,
                unlocked_achievement_ids=request_body.unlockedAchievementIds,
                expected_version=request_body.progressionVersion,
                device_counters=device_counter_dicts,
            )
        except ProgressionVersionConflictError as exc:
            _raise_api_error(
                status_code=status.HTTP_409_CONFLICT,
                code="PROGRESSION_VERSION_CONFLICT",
                message=f"Server has newer progression (v{exc.current_version}). Refresh /v1/me/progression first.",
                retryable=False,
            )

        container.logger.info(
            "Updated progression for playerId=%s (rooms=%s, bosses=%s, dailies=%s, v=%s)",
            player.player_id,
            saved.rooms_cleared,
            saved.bosses_defeated,
            saved.daily_runs_completed,
            saved.progression_version,
        )
        return PlayerProgressionResponse(
            schemaVersion=SCHEMA_VERSION,
            playerId=player.player_id,
            roomsCleared=saved.rooms_cleared,
            bossesDefeated=saved.bosses_defeated,
            dailyRunsCompleted=saved.daily_runs_completed,
            runeMastery=[RuneMasteryEntry(**item) for item in saved.rune_mastery],
            unlockedAchievementIds=saved.unlocked_achievement_ids,
            deviceCounters=[DeviceProgressionCounter(**dc) for dc in saved.device_counters],
            hasProgression=True,
            progressionVersion=saved.progression_version,
            updatedAt=saved.updated_at,
        )

    @app.post("/v1/telemetry/events", response_model=TelemetryBatchResponse, tags=["Telemetry"])
    async def ingest_telemetry_events(
        request: Request,
        container: AppStateContainer = Depends(get_container),
    ) -> TelemetryBatchResponse:
        client_host = request.client.host if request.client else "unknown"
        allowed_ip, retry_ip = container.telemetry_ip_rate_limiter.allow_and_record(f"tel_ip:{client_host}")
        if not allowed_ip:
            _raise_api_error(
                status.HTTP_429_TOO_MANY_REQUESTS,
                "TELEMETRY_RATE_LIMITED",
                "Too many telemetry requests. Please try again later.",
                retryable=True,
                headers={"Retry-After": str(retry_ip)},
            )

        raw_body = await request.body()
        if len(raw_body) > _MAX_TELEMETRY_BYTES:
            _raise_api_error(
                status_code=413,
                code="TELEMETRY_PAYLOAD_TOO_LARGE",
                message=f"Telemetry payload exceeds {_MAX_TELEMETRY_BYTES} bytes.",
                retryable=False,
            )

        try:
            raw_payload = json.loads(raw_body.decode("utf-8"))
        except (UnicodeDecodeError, json.JSONDecodeError):
            _raise_api_error(
                status_code=status.HTTP_400_BAD_REQUEST,
                code="INVALID_TELEMETRY_JSON",
                message="Telemetry body must be valid UTF-8 JSON.",
                retryable=False,
            )

        forbidden = _contains_forbidden_telemetry_key(raw_payload)
        if forbidden is not None:
            _raise_api_error(
                status_code=status.HTTP_422_UNPROCESSABLE_ENTITY,
                code="TELEMETRY_PII_REJECTED",
                message=f"Forbidden field rejected for privacy: {forbidden}.",
                retryable=False,
            )

        sensitive_val = _contains_sensitive_telemetry_value(raw_payload)
        if sensitive_val is not None:
            _raise_api_error(
                status_code=status.HTTP_422_UNPROCESSABLE_ENTITY,
                code="TELEMETRY_PII_REJECTED",
                message=f"Sensitive content rejected for privacy: {sensitive_val}.",
                retryable=False,
            )

        try:
            validated = TelemetryBatchRequest.model_validate(raw_payload)
        except ValidationError as exc:
            _raise_api_error(
                status_code=status.HTTP_422_UNPROCESSABLE_ENTITY,
                code="INVALID_TELEMETRY_SCHEMA",
                message=f"Invalid telemetry payload: {exc.error_count()} validation error(s).",
                retryable=False,
            )

        allowed_sess, retry_sess = container.telemetry_session_rate_limiter.allow_and_record(
            f"tel_sess:{validated.sessionId}"
        )
        if not allowed_sess:
            _raise_api_error(
                status.HTTP_429_TOO_MANY_REQUESTS,
                "TELEMETRY_RATE_LIMITED",
                "Too many telemetry requests for this session. Please try again later.",
                retryable=True,
                headers={"Retry-After": str(retry_sess)},
            )

        accepted, received_at = container.db.insert_telemetry_batch(
            session_id=validated.sessionId,
            client_version=validated.clientVersion,
            events=[ev.model_dump() for ev in validated.events],
        )
        return TelemetryBatchResponse(accepted=accepted, receivedAt=received_at)

    @app.get("/v1/telemetry/summary", response_model=TelemetrySummaryResponse, tags=["Telemetry"])
    async def telemetry_summary(
        request: Request,
        days: int = Query(default=7, ge=1, le=90),
        container: AppStateContainer = Depends(get_container),
    ) -> TelemetrySummaryResponse:
        client_host = request.client.host if request.client else "unknown"
        allowed_ip, retry_ip = container.telemetry_ip_rate_limiter.allow_and_record(f"tel_sum_ip:{client_host}")
        if not allowed_ip:
            _raise_api_error(
                status.HTTP_429_TOO_MANY_REQUESTS,
                "TELEMETRY_RATE_LIMITED",
                "Too many telemetry summary requests. Please try again later.",
                retryable=True,
                headers={"Retry-After": str(retry_ip)},
            )

        summary = container.db.get_telemetry_summary(days=days)
        return TelemetrySummaryResponse(**summary)

    def _enforce_social_write_rate(player_id: str, request: Request, container: AppStateContainer) -> None:
        client_host = request.client.host if request.client else "unknown"
        key = f"social:{player_id}:{client_host}"
        allowed, retry_after = container.social_rate_limiter.check_allowed(key)
        if not allowed:
            _raise_api_error(
                status.HTTP_429_TOO_MANY_REQUESTS,
                "SOCIAL_RATE_LIMITED",
                "Too many async social uploads. Please try again later.",
                retryable=True,
                headers={"Retry-After": str(retry_after)},
            )
        container.social_rate_limiter.record_failure(key)

    async def _read_social_json_body(request: Request, max_bytes: int, error_prefix: str) -> dict:
        raw_body = await request.body()
        if len(raw_body) > max_bytes:
            _raise_api_error(
                status_code=413,
                code=f"{error_prefix}_PAYLOAD_TOO_LARGE",
                message=f"Payload exceeds {max_bytes} bytes.",
                retryable=False,
            )
        try:
            raw_payload = json.loads(raw_body.decode("utf-8"))
        except (UnicodeDecodeError, json.JSONDecodeError):
            _raise_api_error(
                status_code=status.HTTP_400_BAD_REQUEST,
                code=f"INVALID_{error_prefix}_JSON",
                message="Request body must be valid UTF-8 JSON.",
                retryable=False,
            )
        if not isinstance(raw_payload, dict):
            _raise_api_error(
                status_code=status.HTTP_400_BAD_REQUEST,
                code=f"INVALID_{error_prefix}_JSON",
                message="Request JSON must be an object.",
                retryable=False,
            )
        forbidden = _contains_forbidden_key(raw_payload, _FORBIDDEN_SOCIAL_KEYS)
        if forbidden is not None:
            _raise_api_error(
                status_code=status.HTTP_422_UNPROCESSABLE_ENTITY,
                code=f"{error_prefix}_PII_REJECTED",
                message=f"Forbidden field rejected for privacy: {forbidden}.",
                retryable=False,
            )
        return raw_payload

    @app.post("/v1/ghosts/daily/{seed}", response_model=UploadDailyGhostResponse, tags=["Social"])
    async def upload_daily_ghost(
        seed: int,
        request: Request,
        player: PlayerRecord = Depends(get_current_player),
        container: AppStateContainer = Depends(get_container),
    ) -> UploadDailyGhostResponse:
        if seed <= 0 or seed > 2_147_483_647:
            _raise_api_error(
                status_code=status.HTTP_422_UNPROCESSABLE_ENTITY,
                code="INVALID_SEED",
                message="Seed must be a positive 31-bit integer.",
                retryable=False,
            )
        _enforce_social_write_rate(player.player_id, request, container)
        raw_payload = await _read_social_json_body(request, _MAX_GHOST_WIRE_BYTES, "GHOST")
        try:
            validated = UploadDailyGhostRequest.model_validate(raw_payload)
        except ValidationError as exc:
            _raise_api_error(
                status_code=status.HTTP_422_UNPROCESSABLE_ENTITY,
                code="INVALID_GHOST_SCHEMA",
                message=f"Invalid ghost payload: {exc.error_count()} validation error(s).",
                retryable=False,
            )

        payload_bytes = len(base64.b64decode(validated.payloadBase64, validate=True))
        saved = container.db.upsert_daily_ghost(
            seed=seed,
            player_id=player.player_id,
            display_name=player.display_name,
            score=validated.score,
            duration_ms=validated.durationMs,
            payload_b64=validated.payloadBase64,
            payload_bytes=payload_bytes,
        )
        return UploadDailyGhostResponse(
            accepted=saved.accepted,
            keptInTop=saved.kept_in_top,
            seed=saved.seed,
            rank=saved.rank,
            totalForSeed=saved.total_for_seed,
            expiresAt=saved.expires_at,
        )

    @app.get("/v1/ghosts/daily/{seed}", response_model=DailyGhostListResponse, tags=["Social"])
    async def list_daily_ghosts(
        seed: int,
        limit: int = Query(default=5, ge=1, le=5),
        container: AppStateContainer = Depends(get_container),
    ) -> DailyGhostListResponse:
        if seed <= 0 or seed > 2_147_483_647:
            _raise_api_error(
                status_code=status.HTTP_422_UNPROCESSABLE_ENTITY,
                code="INVALID_SEED",
                message="Seed must be a positive 31-bit integer.",
                retryable=False,
            )
        rows = container.db.get_daily_ghosts(seed=seed, limit=limit)
        ghosts = [
            DailyGhostEntryResponse(
                rank=idx + 1,
                seed=row.seed,
                displayName=row.display_name,
                score=row.score,
                durationMs=row.duration_ms,
                payloadBase64=row.payload_b64,
                payloadBytes=row.payload_bytes,
                createdAt=row.created_at,
                expiresAt=row.expires_at,
            )
            for idx, row in enumerate(rows)
        ]
        return DailyGhostListResponse(seed=seed, ghosts=ghosts, totalReturned=len(ghosts))

    @app.post("/v1/gravestones/dungeon/{dungeon_id}", response_model=UploadGravestoneResponse, tags=["Social"])
    async def upload_gravestone(
        dungeon_id: str,
        request: Request,
        player: PlayerRecord = Depends(get_current_player),
        container: AppStateContainer = Depends(get_container),
    ) -> UploadGravestoneResponse:
        if not _DUNGEON_ID_RE.match(dungeon_id):
            _raise_api_error(
                status_code=status.HTTP_422_UNPROCESSABLE_ENTITY,
                code="INVALID_DUNGEON_ID",
                message="dungeon_id must match ^[a-zA-Z0-9_.-]{1,48}$.",
                retryable=False,
            )
        _enforce_social_write_rate(player.player_id, request, container)
        raw_payload = await _read_social_json_body(request, _MAX_GRAVESTONE_WIRE_BYTES, "GRAVESTONE")
        try:
            validated = UploadGravestoneRequest.model_validate(raw_payload)
        except ValidationError as exc:
            _raise_api_error(
                status_code=status.HTTP_422_UNPROCESSABLE_ENTITY,
                code="INVALID_GRAVESTONE_SCHEMA",
                message=f"Invalid gravestone payload: {exc.error_count()} validation error(s).",
                retryable=False,
            )

        saved = container.db.insert_gravestone(
            dungeon_id=dungeon_id,
            player_id=player.player_id,
            epitaph_code=validated.epitaphCode,
            cause_code=validated.causeCode,
            floor_depth=validated.floorDepth,
            room_index=validated.roomIndex,
            pos_x=validated.posX,
            pos_z=validated.posZ,
            dominant_glyph=validated.dominantGlyph,
        )
        return UploadGravestoneResponse(
            accepted=True,
            gravestone=GravestoneEntryResponse(
                gravestoneId=str(saved.gravestone_id),
                dungeonId=saved.dungeon_id,
                epitaphCode=saved.epitaph_code,
                causeCode=saved.cause_code,
                floorDepth=saved.floor_depth,
                roomIndex=saved.room_index,
                posX=saved.pos_x,
                posZ=saved.pos_z,
                dominantGlyph=saved.dominant_glyph,
                createdAt=saved.created_at,
            ),
        )

    @app.get("/v1/gravestones/dungeon/{dungeon_id}", response_model=GravestoneListResponse, tags=["Social"])
    async def list_dungeon_gravestones(
        dungeon_id: str,
        limit: int = Query(default=3, ge=1, le=3),
        container: AppStateContainer = Depends(get_container),
    ) -> GravestoneListResponse:
        if not _DUNGEON_ID_RE.match(dungeon_id):
            _raise_api_error(
                status_code=status.HTTP_422_UNPROCESSABLE_ENTITY,
                code="INVALID_DUNGEON_ID",
                message="dungeon_id must match ^[a-zA-Z0-9_.-]{1,48}$.",
                retryable=False,
            )
        rows = container.db.get_random_gravestones(dungeon_id=dungeon_id, limit=limit)
        items = [
            GravestoneEntryResponse(
                gravestoneId=str(row.gravestone_id),
                dungeonId=row.dungeon_id,
                epitaphCode=row.epitaph_code,
                causeCode=row.cause_code,
                floorDepth=row.floor_depth,
                roomIndex=row.room_index,
                posX=row.pos_x,
                posZ=row.pos_z,
                dominantGlyph=row.dominant_glyph,
                createdAt=row.created_at,
            )
            for row in rows
        ]
        return GravestoneListResponse(dungeonId=dungeon_id, gravestones=items, totalReturned=len(items))

    return app


app = create_app()
