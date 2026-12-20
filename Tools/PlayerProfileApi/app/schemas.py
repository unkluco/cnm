from typing import Optional
from pydantic import BaseModel, ConfigDict, Field, StrictInt, field_validator


SCHEMA_VERSION = 1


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

    runsCompleted: StrictInt = Field(default=0, ge=0)
    dungeonsEntered: StrictInt = Field(default=0, ge=0)
    combatRoomsCleared: StrictInt = Field(default=0, ge=0)
    bossesDefeated: StrictInt = Field(default=0, ge=0)


class UpdateStatsRequest(BaseModel):
    """Payload lưu thống kê tích lũy gửi từ Unity. Bỏ qua mọi playerId giả mạo nếu có."""

    model_config = ConfigDict(extra="ignore")

    runsCompleted: StrictInt = Field(..., ge=0)
    dungeonsEntered: StrictInt = Field(..., ge=0)
    combatRoomsCleared: StrictInt = Field(..., ge=0)
    bossesDefeated: StrictInt = Field(..., ge=0)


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
    count: StrictInt = Field(..., ge=1)


class UpdatePlayerSaveRequest(BaseModel):
    """Payload lưu xu, món đồ và nguyên liệu gửi từ Unity. Bỏ qua mọi playerId giả mạo nếu có."""

    model_config = ConfigDict(extra="ignore")

    coins: StrictInt = Field(..., ge=0)
    inventorySlots: list[SaveSlotRecord] = Field(default_factory=list)
    saveVersion: Optional[StrictInt] = Field(default=None, ge=0)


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

    tick: StrictInt
    kind: StrictInt
    arg0: StrictInt = 0
    arg1: StrictInt = 0


class RoomCheckpointRecord(BaseModel):
    """Checkpoint trạng thái phòng gắn chuỗi băm SHA-256."""

    tick: StrictInt
    roomIndex: StrictInt
    hp: StrictInt
    score: StrictInt
    rngCursor: StrictInt
    rollingHash: str


class VerifyDailyReplayRequest(BaseModel):
    """Payload xác thực replay Daily Run gửi từ Unity."""

    formatVersion: StrictInt
    gameVersion: str = ""
    saveVersion: StrictInt = 0
    utcDay: str
    seed: StrictInt
    isDailyRun: bool
    events: list[ReplayEventRecord] = Field(default_factory=list)
    checkpoints: list[RoomCheckpointRecord] = Field(default_factory=list)
    finalDigest: str


class VerifyDailyReplayResponse(BaseModel):
    """Kết quả xác thực toàn vẹn và độ hợp lý của replay Daily Run."""

    accepted: bool
    utcDay: str
    seed: int
    reason: str
    eventsCount: int
    checkpointsCount: int
    finalDigest: str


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


class RuneMasteryEntry(BaseModel):
    """Số lần thi triển tích lũy của một cổ ngữ."""

    glyphId: str = Field(..., min_length=1, max_length=32)
    castCount: StrictInt = Field(..., ge=0)


class UpdatePlayerProgressionRequest(BaseModel):
    """Payload đồng bộ meta-progression (tinh thông cổ ngữ & thành tựu)."""

    model_config = ConfigDict(extra="ignore")

    roomsCleared: StrictInt = Field(default=0, ge=0)
    bossesDefeated: StrictInt = Field(default=0, ge=0)
    dailyRunsCompleted: StrictInt = Field(default=0, ge=0)
    runeMastery: list[RuneMasteryEntry] = Field(default_factory=list, max_length=32)
    unlockedAchievementIds: list[str] = Field(default_factory=list, max_length=128)
    progressionVersion: Optional[StrictInt] = Field(default=None, ge=0)


class PlayerProgressionResponse(BaseModel):
    """Trạng thái meta-progression mới nhất lưu trong SQLite."""

    schemaVersion: int = SCHEMA_VERSION
    playerId: str
    roomsCleared: int = 0
    bossesDefeated: int = 0
    dailyRunsCompleted: int = 0
    runeMastery: list[RuneMasteryEntry] = Field(default_factory=list)
    unlockedAchievementIds: list[str] = Field(default_factory=list)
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


class TelemetryBatchRequest(BaseModel):
    """Batch sự kiện telemetry giới hạn <= 50 sự kiện."""

    model_config = ConfigDict(extra="forbid")

    sessionId: str = Field(..., min_length=1, max_length=64)
    clientVersion: str = Field(default="1.0.0", max_length=32)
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
