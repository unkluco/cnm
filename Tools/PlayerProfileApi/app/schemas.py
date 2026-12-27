from datetime import datetime
from typing import Optional
from pydantic import BaseModel, ConfigDict, Field, StrictInt, field_validator

from app.replay import MAX_CHECKPOINTS, MAX_EVENTS, VERIFICATION_MODE


SCHEMA_VERSION = 1
MAX_INT32 = 2_147_483_647


class RegisterRequest(BaseModel):
    """Dữ liệu đầu vào khi đăng ký tài khoản người chơi."""

    username: str = Field(..., min_length=3, max_length=32, pattern=r"^[a-zA-Z0-9_.-]+$")
    password: str = Field(..., min_length=8, max_length=128)
    displayName: str = Field(..., min_length=1, max_length=40)

    @field_validator("username")
    @classmethod
    def normalize_username(cls, value: str) -> str:
        return value.strip()

    @field_validator("displayName")
    @classmethod
    def validate_display_name(cls, value: str) -> str:
        cleaned = value.strip()
        if not cleaned:
            raise ValueError("displayName must not be blank.")
        if "<" in cleaned or ">" in cleaned or any(ord(ch) < 0x20 or ord(ch) == 0x7F for ch in cleaned):
            raise ValueError("displayName contains forbidden control or markup characters.")
        return cleaned

    @field_validator("password")
    @classmethod
    def validate_password(cls, value: str) -> str:
        if not value.strip():
            raise ValueError("password must not be blank.")
        return value


class RegisterResponse(BaseModel):
    """Kết quả trả về khi đăng ký thành công."""

    playerId: str
    username: str
    displayName: str
    feedKey: str


class LoginRequest(BaseModel):
    """Dữ liệu đầu vào khi đăng nhập."""

    username: str = Field(..., min_length=1, max_length=64)
    password: str = Field(..., min_length=1, max_length=128)


class PlayerIdentity(BaseModel):
    """Thông tin định danh cơ bản của người chơi."""

    playerId: str
    username: str
    displayName: str


class LoginResponse(BaseModel):
    """Kết quả trả về khi đăng nhập thành công."""

    accessToken: str
    tokenType: str = "Bearer"
    expiresAt: str
    expiresInSeconds: int
    player: PlayerIdentity


class PlayerStats(BaseModel):
    """Các chỉ số thống kê tích lũy của người chơi."""

    runsCompleted: StrictInt = Field(default=0, ge=0, le=MAX_INT32)
    dungeonsEntered: StrictInt = Field(default=0, ge=0, le=MAX_INT32)
    combatRoomsCleared: StrictInt = Field(default=0, ge=0, le=MAX_INT32)
    bossesDefeated: StrictInt = Field(default=0, ge=0, le=MAX_INT32)


class UpdateStatsRequest(BaseModel):
    """Payload lưu thống kê tích lũy gửi từ Unity. Bỏ qua mọi playerId giả mạo nếu có."""

    model_config = ConfigDict(extra="ignore")

    runsCompleted: StrictInt = Field(..., ge=0, le=MAX_INT32)
    dungeonsEntered: StrictInt = Field(..., ge=0, le=MAX_INT32)
    combatRoomsCleared: StrictInt = Field(..., ge=0, le=MAX_INT32)
    bossesDefeated: StrictInt = Field(..., ge=0, le=MAX_INT32)


class PlayerProfileResponse(BaseModel):
    """Hồ sơ thống kê chuẩn lưu trên Adafruit IO và trả về cho Unity."""

    schemaVersion: int = SCHEMA_VERSION
    playerId: str
    displayName: str
    stats: PlayerStats
    updatedAt: Optional[str] = None


class SaveSlotRecord(BaseModel):
    """Một ô trong túi đồ, trang bị hoặc túi nguyên liệu của người chơi."""

    slotKey: str = Field(..., min_length=1, max_length=128)
    itemId: str = Field(..., min_length=1, max_length=128)
    count: StrictInt = Field(..., ge=1, le=MAX_INT32)


class UpdatePlayerSaveRequest(BaseModel):
    """Payload lưu xu, món đồ và nguyên liệu gửi từ Unity. Bỏ qua mọi playerId giả mạo nếu có."""

    model_config = ConfigDict(extra="ignore")

    coins: StrictInt = Field(..., ge=0, le=MAX_INT32)
    inventorySlots: list[SaveSlotRecord] = Field(default_factory=list, max_length=256)
    saveVersion: Optional[StrictInt] = Field(default=None, ge=0, le=MAX_INT32)


class PlayerSaveResponse(BaseModel):
    """Trạng thái lưu túi đồ, nguyên liệu và tiền xu trong SQLite của tài khoản."""

    schemaVersion: int = SCHEMA_VERSION
    playerId: str
    coins: int = 0
    inventorySlots: list[SaveSlotRecord] = Field(default_factory=list)
    hasSave: bool = False
    saveVersion: int = 0
    updatedAt: Optional[str] = None


class HealthResponse(BaseModel):
    """Trạng thái sức khỏe dịch vụ API."""

    status: str
    service: str
    version: str
    adafruitConfigured: bool
    timestamp: str


class ErrorDetail(BaseModel):
    """Chi tiết lỗi chuẩn hóa giúp Unity đọc mã lỗi và cờ retryable dễ dàng."""

    code: str
    message: str
    retryable: bool = False


class ErrorResponse(BaseModel):
    """Cấu trúc lỗi JSON thống nhất."""

    detail: str
    error: ErrorDetail


class ReplayEventRecord(BaseModel):
    """Một sự kiện trong nhật ký replay của lượt chơi."""

    tick: StrictInt = Field(..., ge=0, le=MAX_INT32)
    kind: StrictInt = Field(..., ge=0, le=MAX_INT32)
    arg0: StrictInt = Field(default=0, ge=-MAX_INT32, le=MAX_INT32)
    arg1: StrictInt = Field(default=0, ge=-MAX_INT32, le=MAX_INT32)


class RoomCheckpointRecord(BaseModel):
    """Checkpoint trạng thái phòng gắn chuỗi băm SHA-256."""

    tick: StrictInt = Field(..., ge=0, le=MAX_INT32)
    roomIndex: StrictInt = Field(..., ge=0, le=MAX_INT32)
    hp: StrictInt = Field(..., ge=0, le=MAX_INT32)
    score: StrictInt = Field(..., ge=0, le=MAX_INT32)
    rngCursor: StrictInt = Field(..., ge=-MAX_INT32, le=MAX_INT32)
    rollingHash: str = Field(..., min_length=64, max_length=64)


class VerifyDailyReplayRequest(BaseModel):
    """Payload xác thực replay Daily Run gửi từ Unity."""

    formatVersion: StrictInt = Field(..., ge=0, le=MAX_INT32)
    gameVersion: str = Field(default="", max_length=64)
    saveVersion: StrictInt = Field(default=0, ge=0, le=MAX_INT32)
    utcDay: str = Field(..., min_length=10, max_length=10)
    seed: StrictInt = Field(..., ge=0, le=MAX_INT32)
    isDailyRun: bool
    events: list[ReplayEventRecord] = Field(default_factory=list, max_length=MAX_EVENTS)
    checkpoints: list[RoomCheckpointRecord] = Field(default_factory=list, max_length=MAX_CHECKPOINTS)
    finalDigest: str = Field(..., min_length=64, max_length=64)


class VerifyDailyReplayResponse(BaseModel):
    """Kết quả xác thực toàn vẹn và độ hợp lý của replay Daily Run."""

    accepted: bool
    utcDay: str
    seed: int
    reason: str
    eventsCount: int
    checkpointsCount: int
    finalDigest: str
    experimental: bool = True
    verificationMode: str = VERIFICATION_MODE
    computedScore: int = 0
    serverUtcDay: str = ""


class SubmitDailyReplayResponse(BaseModel):
    """Kết quả gửi và lưu bảng xếp hạng Daily Run."""

    accepted: bool
    utcDay: str
    seed: int
    reason: str
    eventsCount: int
    checkpointsCount: int
    finalDigest: str
    score: int = 0
    ticks: int = 0
    bestScore: int = 0
    bestTicks: int = 0
    rank: Optional[int] = None
    isPersonalBest: bool = False
    duplicate: bool = False
    submittedAt: Optional[str] = None
    experimental: bool = True
    verificationMode: str = VERIFICATION_MODE
    computedScore: int = 0
    serverUtcDay: str = ""


class DailyLeaderboardEntryResponse(BaseModel):
    """Một dòng trên bảng xếp hạng Daily Run."""

    rank: int
    playerId: str
    displayName: str
    bestScore: int
    bestTicks: int
    finalDigest: str
    submittedAt: str


class DailyLeaderboardResponse(BaseModel):
    """Bảng xếp hạng Daily Run theo ngày UTC."""

    utcDay: str
    entries: list[DailyLeaderboardEntryResponse] = Field(default_factory=list)
    totalEntries: int
    experimental: bool = True
    verificationMode: str = VERIFICATION_MODE
    serverUtcDay: str = ""


class RuneMasteryEntry(BaseModel):
    """Số lần thi triển tích lũy của một cổ ngữ."""

    glyphId: str = Field(..., min_length=1, max_length=32)
    castCount: StrictInt = Field(..., ge=0, le=MAX_INT32)


class DeviceProgressionCounter(BaseModel):
    """Bộ đếm G-Counter theo từng thiết bị để cộng dồn tiến trình đa thiết bị."""

    deviceId: str = Field(..., min_length=1, max_length=64, pattern=r"^[a-zA-Z0-9_.-]+$")
    roomsCleared: StrictInt = Field(default=0, ge=0, le=MAX_INT32)
    bossesDefeated: StrictInt = Field(default=0, ge=0, le=MAX_INT32)
    dailyRunsCompleted: StrictInt = Field(default=0, ge=0, le=MAX_INT32)
    runeMastery: list[RuneMasteryEntry] = Field(default_factory=list, max_length=32)


class UpdatePlayerProgressionRequest(BaseModel):
    """Payload đồng bộ meta-progression (tinh thông cổ ngữ & thành tựu)."""

    model_config = ConfigDict(extra="ignore")

    roomsCleared: StrictInt = Field(default=0, ge=0, le=MAX_INT32)
    bossesDefeated: StrictInt = Field(default=0, ge=0, le=MAX_INT32)
    dailyRunsCompleted: StrictInt = Field(default=0, ge=0, le=MAX_INT32)
    runeMastery: list[RuneMasteryEntry] = Field(default_factory=list, max_length=32)
    unlockedAchievementIds: list[str] = Field(default_factory=list, max_length=128)
    deviceCounters: list[DeviceProgressionCounter] = Field(default_factory=list, max_length=32)
    progressionVersion: Optional[StrictInt] = Field(default=None, ge=0, le=MAX_INT32)

    @field_validator("unlockedAchievementIds")
    @classmethod
    def validate_achievement_ids(cls, values: list[str]) -> list[str]:
        for aid in values:
            if not isinstance(aid, str) or len(aid) > 64:
                raise ValueError("Each achievement ID must be a string of at most 64 characters.")
        return values


class PlayerProgressionResponse(BaseModel):
    """Trạng thái meta-progression mới nhất lưu trong SQLite."""

    schemaVersion: int = SCHEMA_VERSION
    playerId: str
    roomsCleared: int = 0
    bossesDefeated: int = 0
    dailyRunsCompleted: int = 0
    runeMastery: list[RuneMasteryEntry] = Field(default_factory=list)
    unlockedAchievementIds: list[str] = Field(default_factory=list)
    deviceCounters: list[DeviceProgressionCounter] = Field(default_factory=list)
    hasProgression: bool = False
    progressionVersion: int = 0
    updatedAt: Optional[str] = None


ALLOWED_TELEMETRY_EVENTS = frozenset({
    "session_start",
    "rune_cast",
    "room_cleared",
    "player_died",
    "boss_defeated",
    "daily_completed",
    "crash_breadcrumb",
})


class TelemetryEventItem(BaseModel):
    """Một sự kiện telemetry đã ẩn danh (không chứa PII hay tọa độ nét vẽ)."""

    model_config = ConfigDict(extra="forbid")

    eventType: str = Field(..., min_length=1, max_length=32)
    status: str = Field(default="", max_length=48)
    metricMs: float = Field(default=0.0, ge=0.0, le=600000.0)
    detail: str = Field(default="", max_length=256)
    occurredAtUtc: str = Field(default="", max_length=64)

    @field_validator("eventType")
    @classmethod
    def validate_event_type(cls, value: str) -> str:
        if value not in ALLOWED_TELEMETRY_EVENTS:
            raise ValueError(f"Unsupported telemetry eventType: {value}")
        return value

    @field_validator("occurredAtUtc")
    @classmethod
    def validate_occurred_at_utc(cls, value: str) -> str:
        if not value:
            return value
        try:
            datetime.fromisoformat(value.replace("Z", "+00:00"))
        except ValueError as exc:
            raise ValueError("occurredAtUtc must be empty or a valid ISO-8601 timestamp.") from exc
        return value


class TelemetryBatchRequest(BaseModel):
    """Batch sự kiện telemetry giới hạn <= 50 sự kiện."""

    model_config = ConfigDict(extra="forbid")

    sessionId: str = Field(..., min_length=1, max_length=64, pattern=r"^[a-zA-Z0-9_.-]{1,64}$")
    clientVersion: str = Field(default="1.0.0", max_length=32, pattern=r"^[a-zA-Z0-9_.+-]{1,32}$")
    events: list[TelemetryEventItem] = Field(..., min_length=1, max_length=50)


class TelemetryBatchResponse(BaseModel):
    accepted: int
    receivedAt: str


class TelemetrySummaryResponse(BaseModel):
    days: int
    totalEvents: int
    uniqueSessions: int
    runeCastByStatus: dict[str, int]
    roomsCleared: int
    playerDeaths: int
    bossesDefeated: int
    dailyCompleted: int
    crashBreadcrumbs: int


ALLOWED_EPITAPH_CODES = frozenset({
    "ink_spent",
    "guardian_fall",
    "cursed_pact",
    "ambushed",
    "abyss_claimed",
    "last_stand",
})

ALLOWED_CAUSE_CODES = frozenset({
    "enemy_swarm",
    "boss_strike",
    "hazard_trap",
    "curse_drain",
    "void_rift",
    "unknown",
})

ALLOWED_GLYPH_IDS = frozenset({
    "slash",
    "thrust",
    "diagonal",
    "cleave",
    "lightning",
    "ring",
    "crescent",
    "wave",
    "flame",
    "vortex",
    "ward",
    "wall",
})


class UploadDailyGhostRequest(BaseModel):
    """Delta-compressed daily ghost payload (<= 16 KB, strict allow-list)."""

    model_config = ConfigDict(extra="forbid")

    score: StrictInt = Field(..., ge=0, le=10_000_000)
    durationMs: StrictInt = Field(..., ge=1, le=3_600_000)
    payloadBase64: str = Field(..., min_length=8, max_length=16384)

    @field_validator("payloadBase64")
    @classmethod
    def validate_base64_payload(cls, value: str) -> str:
        import base64

        cleaned = value.strip()
        try:
            decoded = base64.b64decode(cleaned, validate=True)
        except Exception as exc:
            raise ValueError("payloadBase64 must be valid base64.") from exc
        if len(decoded) < 24 or len(decoded) > 16384:
            raise ValueError("Decoded ghost payload must be between 24 and 16384 bytes.")
        if not decoded.startswith(b"LSEC"):
            raise ValueError("Decoded ghost payload must start with LSEC magic header.")
        return cleaned


class DailyGhostEntryResponse(BaseModel):
    rank: int
    seed: int
    displayName: str
    score: int
    durationMs: int
    payloadBase64: str
    payloadBytes: int
    createdAt: str
    expiresAt: str


class UploadDailyGhostResponse(BaseModel):
    accepted: bool
    keptInTop: bool
    seed: int
    rank: Optional[int] = None
    totalForSeed: int
    expiresAt: str


class DailyGhostListResponse(BaseModel):
    seed: int
    ghosts: list[DailyGhostEntryResponse] = Field(default_factory=list)
    totalReturned: int


class UploadGravestoneRequest(BaseModel):
    """Anonymous fallen gravestone marker (zero PII, no raw stroke coordinates)."""

    model_config = ConfigDict(extra="forbid")

    epitaphCode: str = Field(..., min_length=1, max_length=32)
    causeCode: str = Field(..., min_length=1, max_length=32)
    floorDepth: StrictInt = Field(..., ge=1, le=999)
    roomIndex: StrictInt = Field(..., ge=0, le=256)
    posX: float = Field(..., ge=-500.0, le=500.0)
    posZ: float = Field(..., ge=-500.0, le=500.0)
    dominantGlyph: str = Field(default="slash", min_length=1, max_length=24)

    @field_validator("epitaphCode")
    @classmethod
    def validate_epitaph(cls, value: str) -> str:
        if value not in ALLOWED_EPITAPH_CODES:
            raise ValueError(f"Unsupported epitaphCode: {value}")
        return value

    @field_validator("causeCode")
    @classmethod
    def validate_cause(cls, value: str) -> str:
        if value not in ALLOWED_CAUSE_CODES:
            raise ValueError(f"Unsupported causeCode: {value}")
        return value

    @field_validator("dominantGlyph")
    @classmethod
    def validate_glyph(cls, value: str) -> str:
        cleaned = value.strip().lower()
        if cleaned not in ALLOWED_GLYPH_IDS:
            raise ValueError(f"Unsupported dominantGlyph: {value}")
        return cleaned


class GravestoneEntryResponse(BaseModel):
    """Public anonymous gravestone payload (never exposes playerId or username)."""

    gravestoneId: str
    dungeonId: str
    epitaphCode: str
    causeCode: str
    floorDepth: int
    roomIndex: int
    posX: float
    posZ: float
    dominantGlyph: str
    createdAt: str


class UploadGravestoneResponse(BaseModel):
    accepted: bool
    gravestone: GravestoneEntryResponse


class GravestoneListResponse(BaseModel):
    dungeonId: str
    gravestones: list[GravestoneEntryResponse] = Field(default_factory=list)
    totalReturned: int
