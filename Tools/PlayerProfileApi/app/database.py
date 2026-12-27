from contextlib import closing
from dataclasses import dataclass, field
from datetime import datetime, timedelta, timezone
import json
from pathlib import Path
import random
import sqlite3
import time
from typing import Any, Callable, Optional, TypeVar

T = TypeVar("T")


class DuplicateUsernameError(Exception):
    """Phát sinh khi tên đăng nhập đã tồn tại."""


class SaveVersionConflictError(Exception):
    """Phát sinh khi bản lưu gửi lên cũ hơn phiên bản đang lưu trên máy chủ."""

    def __init__(self, current_version: int) -> None:
        super().__init__(f"Save version conflict (server at v{current_version}).")
        self.current_version = current_version


class DailyDigestConflictError(Exception):
    """Raised when a replay finalDigest is reused with different player or run data."""


class ProgressionVersionConflictError(Exception):
    """Raised when an incoming progression update is older than the server version."""

    def __init__(self, current_version: int) -> None:
        super().__init__(f"Progression version conflict (server at v{current_version}).")
        self.current_version = current_version


@dataclass(frozen=True)
class PlayerProgressionRecord:
    """Monotonic meta-progression (rune mastery & achievements) stored in SQLite."""

    player_id: str
    rooms_cleared: int
    bosses_defeated: int
    daily_runs_completed: int
    rune_mastery: list[dict[str, Any]]
    unlocked_achievement_ids: list[str]
    updated_at: str
    progression_version: int = 0
    device_counters: list[dict[str, Any]] = field(default_factory=list)


@dataclass(frozen=True)
class DailySubmitResult:
    utc_day: str
    player_id: str
    display_name: str
    score: int
    ticks: int
    best_score: int
    best_ticks: int
    rank: int
    is_personal_best: bool
    duplicate: bool
    final_digest: str
    submitted_at: str


@dataclass(frozen=True)
class DailyLeaderboardEntry:
    rank: int
    player_id: str
    display_name: str
    best_score: int
    best_ticks: int
    final_digest: str
    submitted_at: str


@dataclass(frozen=True)
class PlayerRecord:
    """Bản ghi tài khoản người chơi lưu trong SQLite."""

    player_id: str
    username: str
    display_name: str
    password_hash: str
    feed_key: str
    created_at: str


@dataclass(frozen=True)
class DailyGhostRecord:
    seed: int
    player_id: str
    display_name: str
    score: int
    duration_ms: int
    payload_b64: str
    payload_bytes: int
    created_at: str
    expires_at: str


@dataclass(frozen=True)
class DailyGhostSaveResult:
    seed: int
    accepted: bool
    kept_in_top: bool
    rank: Optional[int]
    total_for_seed: int
    expires_at: str


@dataclass(frozen=True)
class FallenGravestoneRecord:
    gravestone_id: int
    dungeon_id: str
    epitaph_code: str
    cause_code: str
    floor_depth: int
    room_index: int
    pos_x: float
    pos_z: float
    dominant_glyph: str
    created_at: str
    expires_at: str


@dataclass(frozen=True)
class PlayerSaveRecord:
    """Bản lưu trạng thái xu, túi đồ và nguyên liệu của người chơi trong SQLite."""

    player_id: str
    coins: int
    inventory_slots: list[dict[str, Any]]
    updated_at: str
    save_version: int = 0


class PlayerDatabase:
    """Lớp truy cập SQLite quản lý tài khoản và liên kết feed Adafruit IO."""

    def __init__(self, db_path: str) -> None:
        self._db_path = db_path

    def _connect(self) -> sqlite3.Connection:
        conn = sqlite3.connect(self._db_path, timeout=15.0, isolation_level=None)
        conn.row_factory = sqlite3.Row
        conn.execute("PRAGMA busy_timeout=15000;")
        conn.execute("PRAGMA journal_mode=WAL;")
        conn.execute("PRAGMA foreign_keys=ON;")
        return conn

    def _run_write_tx(self, fn: Callable[[sqlite3.Connection], T]) -> T:
        """Run fn(conn) inside BEGIN IMMEDIATE with exponential backoff + jitter on lock contention."""
        max_attempts = 6
        for attempt in range(max_attempts):
            with closing(self._connect()) as conn:
                started = False
                try:
                    conn.execute("BEGIN IMMEDIATE;")
                    started = True
                    result = fn(conn)
                    conn.execute("COMMIT;")
                    return result
                except sqlite3.OperationalError as exc:
                    if started:
                        try:
                            conn.execute("ROLLBACK;")
                        except sqlite3.Error:
                            pass
                    msg = str(exc).lower()
                    if ("locked" in msg or "busy" in msg) and attempt < max_attempts - 1:
                        delay = (0.015 * (2 ** attempt)) + random.uniform(0.0, 0.025)
                        time.sleep(delay)
                        continue
                    raise
                except Exception:
                    if started:
                        try:
                            conn.execute("ROLLBACK;")
                        except sqlite3.Error:
                            pass
                    raise
        raise RuntimeError("Exceeded write transaction retry attempts.")

    def init_db(self) -> None:
        """Khởi tạo thư mục chứa DB (nếu cần) và tạo bảng players."""
        if self._db_path != ":memory:":
            Path(self._db_path).parent.mkdir(parents=True, exist_ok=True)

        with closing(self._connect()) as conn:
            conn.execute(
                """
                CREATE TABLE IF NOT EXISTS players (
                    player_id TEXT PRIMARY KEY,
                    username TEXT NOT NULL,
                    username_normalized TEXT NOT NULL UNIQUE,
                    display_name TEXT NOT NULL,
                    password_hash TEXT NOT NULL,
                    feed_key TEXT NOT NULL UNIQUE,
                    created_at TEXT NOT NULL
                );
                """
            )
            conn.execute(
                """
                CREATE TABLE IF NOT EXISTS player_saves (
                    player_id TEXT PRIMARY KEY,
                    coins INTEGER NOT NULL DEFAULT 0,
                    inventory_json TEXT NOT NULL DEFAULT '[]',
                    updated_at TEXT NOT NULL,
                    save_version INTEGER NOT NULL DEFAULT 0,
                    FOREIGN KEY (player_id) REFERENCES players(player_id) ON DELETE CASCADE
                );
                """
            )
            cols = {row["name"] for row in conn.execute("PRAGMA table_info(player_saves);").fetchall()}
            if "save_version" not in cols:
                conn.execute("ALTER TABLE player_saves ADD COLUMN save_version INTEGER NOT NULL DEFAULT 0;")
            conn.execute(
                """
                CREATE TABLE IF NOT EXISTS daily_runs (
                    utc_day TEXT NOT NULL,
                    player_id TEXT NOT NULL,
                    display_name TEXT NOT NULL,
                    best_score INTEGER NOT NULL,
                    best_ticks INTEGER NOT NULL,
                    final_digest TEXT NOT NULL,
                    submitted_at TEXT NOT NULL,
                    PRIMARY KEY (utc_day, player_id),
                    FOREIGN KEY (player_id) REFERENCES players(player_id) ON DELETE CASCADE
                );
                """
            )
            conn.execute(
                """
                CREATE INDEX IF NOT EXISTS idx_daily_runs_leaderboard
                ON daily_runs (utc_day, best_score DESC, best_ticks ASC, submitted_at ASC, player_id ASC);
                """
            )
            conn.execute(
                """
                CREATE TABLE IF NOT EXISTS daily_run_receipts (
                    final_digest TEXT PRIMARY KEY,
                    utc_day TEXT NOT NULL,
                    player_id TEXT NOT NULL,
                    score INTEGER NOT NULL,
                    ticks INTEGER NOT NULL,
                    is_personal_best INTEGER NOT NULL,
                    submitted_at TEXT NOT NULL,
                    FOREIGN KEY (player_id) REFERENCES players(player_id) ON DELETE CASCADE
                );
                """
            )
            conn.execute(
                """
                CREATE TABLE IF NOT EXISTS player_progression (
                    player_id TEXT PRIMARY KEY,
                    rooms_cleared INTEGER NOT NULL DEFAULT 0,
                    bosses_defeated INTEGER NOT NULL DEFAULT 0,
                    daily_runs_completed INTEGER NOT NULL DEFAULT 0,
                    rune_mastery_json TEXT NOT NULL DEFAULT '[]',
                    achievements_json TEXT NOT NULL DEFAULT '[]',
                    device_counters_json TEXT NOT NULL DEFAULT '[]',
                    updated_at TEXT NOT NULL,
                    progression_version INTEGER NOT NULL DEFAULT 0,
                    FOREIGN KEY (player_id) REFERENCES players(player_id) ON DELETE CASCADE
                );
                """
            )
            prog_cols = {row["name"] for row in conn.execute("PRAGMA table_info(player_progression);").fetchall()}
            if "device_counters_json" not in prog_cols:
                conn.execute("ALTER TABLE player_progression ADD COLUMN device_counters_json TEXT NOT NULL DEFAULT '[]';")
            conn.execute(
                """
                CREATE TABLE IF NOT EXISTS telemetry_events (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    session_id TEXT NOT NULL,
                    client_version TEXT NOT NULL,
                    event_type TEXT NOT NULL,
                    status TEXT NOT NULL DEFAULT '',
                    metric_ms REAL NOT NULL DEFAULT 0.0,
                    detail TEXT NOT NULL DEFAULT '',
                    occurred_at TEXT NOT NULL,
                    received_at TEXT NOT NULL
                );
                """
            )
            conn.execute(
                """
                CREATE INDEX IF NOT EXISTS idx_telemetry_received_at
                ON telemetry_events (received_at, event_type);
                """
            )
            conn.execute(
                """
                CREATE TABLE IF NOT EXISTS daily_ghosts (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    seed INTEGER NOT NULL,
                    player_id TEXT NOT NULL,
                    display_name TEXT NOT NULL,
                    score INTEGER NOT NULL,
                    duration_ms INTEGER NOT NULL,
                    payload_b64 TEXT NOT NULL,
                    payload_bytes INTEGER NOT NULL,
                    created_at TEXT NOT NULL,
                    expires_at TEXT NOT NULL,
                    UNIQUE(seed, player_id),
                    FOREIGN KEY (player_id) REFERENCES players(player_id) ON DELETE CASCADE
                );
                """
            )
            conn.execute(
                """
                CREATE INDEX IF NOT EXISTS idx_daily_ghosts_rank
                ON daily_ghosts (seed, score DESC, duration_ms ASC, created_at ASC);
                """
            )
            conn.execute(
                """
                CREATE INDEX IF NOT EXISTS idx_daily_ghosts_expires
                ON daily_ghosts (expires_at);
                """
            )
            conn.execute(
                """
                CREATE TABLE IF NOT EXISTS fallen_gravestones (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    dungeon_id TEXT NOT NULL,
                    player_id TEXT NOT NULL,
                    epitaph_code TEXT NOT NULL,
                    cause_code TEXT NOT NULL,
                    floor_depth INTEGER NOT NULL,
                    room_index INTEGER NOT NULL,
                    pos_x REAL NOT NULL,
                    pos_z REAL NOT NULL,
                    dominant_glyph TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    expires_at TEXT NOT NULL,
                    FOREIGN KEY (player_id) REFERENCES players(player_id) ON DELETE CASCADE
                );
                """
            )
            conn.execute(
                """
                CREATE INDEX IF NOT EXISTS idx_gravestones_dungeon_recent
                ON fallen_gravestones (dungeon_id, created_at DESC, id DESC);
                """
            )
            conn.execute(
                """
                CREATE INDEX IF NOT EXISTS idx_gravestones_expires
                ON fallen_gravestones (expires_at);
                """
            )
            conn.commit()

    def create_player(
        self,
        player_id: str,
        username: str,
        display_name: str,
        password_hash: str,
        feed_key: str,
    ) -> PlayerRecord:
        """Tạo tài khoản mới và ném DuplicateUsernameError nếu username đã có."""
        normalized = username.strip().lower()
        created_at = datetime.now(timezone.utc).isoformat()

        def _write(conn: sqlite3.Connection) -> None:
            conn.execute(
                """
                INSERT INTO players (
                    player_id, username, username_normalized,
                    display_name, password_hash, feed_key, created_at
                )
                VALUES (?, ?, ?, ?, ?, ?, ?);
                """,
                (
                    player_id,
                    username,
                    normalized,
                    display_name,
                    password_hash,
                    feed_key,
                    created_at,
                ),
            )

        try:
            self._run_write_tx(_write)
        except sqlite3.IntegrityError as exc:
            raise DuplicateUsernameError("Username already exists.") from exc

        return PlayerRecord(
            player_id=player_id,
            username=username,
            display_name=display_name,
            password_hash=password_hash,
            feed_key=feed_key,
            created_at=created_at,
        )

    def get_player_by_username(self, username: str) -> Optional[PlayerRecord]:
        """Tìm tài khoản theo tên đăng nhập (không phân biệt hoa thường)."""
        normalized = username.strip().lower()
        with closing(self._connect()) as conn:
            row = conn.execute(
                """
                SELECT player_id, username, display_name, password_hash, feed_key, created_at
                FROM players
                WHERE username_normalized = ?;
                """,
                (normalized,),
            ).fetchone()
        return self._row_to_record(row)

    def get_player_by_id(self, player_id: str) -> Optional[PlayerRecord]:
        """Tìm tài khoản theo player_id."""
        with closing(self._connect()) as conn:
            row = conn.execute(
                """
                SELECT player_id, username, display_name, password_hash, feed_key, created_at
                FROM players
                WHERE player_id = ?;
                """,
                (player_id,),
            ).fetchone()
        return self._row_to_record(row)

    def get_player_save(self, player_id: str) -> Optional[PlayerSaveRecord]:
        """Lấy bản lưu xu, vật phẩm và nguyên liệu mới nhất theo player_id."""
        with closing(self._connect()) as conn:
            row = conn.execute(
                """
                SELECT player_id, coins, inventory_json, updated_at, save_version
                FROM player_saves
                WHERE player_id = ?;
                """,
                (player_id,),
            ).fetchone()

        if row is None:
            return None

        try:
            slots = json.loads(row["inventory_json"])
            if not isinstance(slots, list):
                slots = []
        except json.JSONDecodeError:
            slots = []

        return PlayerSaveRecord(
            player_id=row["player_id"],
            coins=max(0, int(row["coins"])),
            inventory_slots=slots,
            updated_at=row["updated_at"],
            save_version=max(0, int(row["save_version"])),
        )

    def upsert_player_save(
        self,
        player_id: str,
        coins: int,
        inventory_slots: list[dict[str, Any]],
        expected_version: Optional[int] = None,
    ) -> PlayerSaveRecord:
        """Lưu hoặc cập nhật xu, món đồ và nguyên liệu vào SQLite, chống ghi đè bản cũ hơn."""
        safe_coins = max(0, int(coins))
        updated_at = datetime.now(timezone.utc).isoformat()
        serialized_slots = json.dumps(inventory_slots, separators=(",", ":"), ensure_ascii=False)

        def _write(conn: sqlite3.Connection) -> int:
            existing = conn.execute(
                "SELECT save_version FROM player_saves WHERE player_id = ?;",
                (player_id,),
            ).fetchone()
            current_version = max(0, int(existing["save_version"])) if existing is not None else 0

            if expected_version is not None and expected_version != current_version:
                raise SaveVersionConflictError(current_version)

            next_version = current_version + 1
            conn.execute(
                """
                INSERT INTO player_saves (player_id, coins, inventory_json, updated_at, save_version)
                VALUES (?, ?, ?, ?, ?)
                ON CONFLICT(player_id) DO UPDATE SET
                    coins = excluded.coins,
                    inventory_json = excluded.inventory_json,
                    updated_at = excluded.updated_at,
                    save_version = excluded.save_version;
                """,
                (player_id, safe_coins, serialized_slots, updated_at, next_version),
            )
            return next_version

        next_version = self._run_write_tx(_write)

        return PlayerSaveRecord(
            player_id=player_id,
            coins=safe_coins,
            inventory_slots=inventory_slots,
            updated_at=updated_at,
            save_version=next_version,
        )

    def submit_daily_run(
        self,
        utc_day: str,
        player_id: str,
        display_name: str,
        score: int,
        ticks: int,
        final_digest: str,
    ) -> DailySubmitResult:
        """Idempotently record a verified daily run and atomically update the player's best score."""
        safe_score = max(0, int(score))
        safe_ticks = max(0, int(ticks))
        submitted_at = datetime.now(timezone.utc).isoformat()

        def _write(conn: sqlite3.Connection) -> DailySubmitResult:
            receipt = conn.execute(
                """
                SELECT utc_day, player_id, score, ticks, submitted_at
                FROM daily_run_receipts
                WHERE final_digest = ?;
                """,
                (final_digest,),
            ).fetchone()

            if receipt is not None:
                matches = (
                    receipt["player_id"] == player_id
                    and receipt["utc_day"] == utc_day
                    and int(receipt["score"]) == safe_score
                    and int(receipt["ticks"]) == safe_ticks
                )
                if not matches:
                    raise DailyDigestConflictError("finalDigest already submitted with different run data.")

                current = conn.execute(
                    """
                    SELECT display_name, best_score, best_ticks, submitted_at
                    FROM daily_runs
                    WHERE utc_day = ? AND player_id = ?;
                    """,
                    (utc_day, player_id),
                ).fetchone()

                if current is not None:
                    best_score = int(current["best_score"])
                    best_ticks = int(current["best_ticks"])
                    rank = self._compute_daily_rank(
                        conn, utc_day, best_score, best_ticks, current["submitted_at"], player_id
                    )
                    resolved_name = current["display_name"]
                else:
                    best_score = safe_score
                    best_ticks = safe_ticks
                    rank = 0
                    resolved_name = display_name

                return DailySubmitResult(
                    utc_day=utc_day,
                    player_id=player_id,
                    display_name=resolved_name,
                    score=safe_score,
                    ticks=safe_ticks,
                    best_score=best_score,
                    best_ticks=best_ticks,
                    rank=rank,
                    is_personal_best=False,
                    duplicate=True,
                    final_digest=final_digest,
                    submitted_at=receipt["submitted_at"],
                )

            conn.execute(
                """
                INSERT INTO daily_run_receipts (
                    final_digest, utc_day, player_id, score, ticks, is_personal_best, submitted_at
                )
                VALUES (?, ?, ?, ?, ?, 0, ?);
                """,
                (final_digest, utc_day, player_id, safe_score, safe_ticks, submitted_at),
            )
            conn.execute(
                """
                INSERT INTO daily_runs (
                    utc_day, player_id, display_name, best_score, best_ticks, final_digest, submitted_at
                )
                VALUES (?, ?, ?, ?, ?, ?, ?)
                ON CONFLICT(utc_day, player_id) DO UPDATE SET
                    display_name = excluded.display_name,
                    best_score = excluded.best_score,
                    best_ticks = excluded.best_ticks,
                    final_digest = excluded.final_digest,
                    submitted_at = excluded.submitted_at
                WHERE excluded.best_score > daily_runs.best_score
                    OR (excluded.best_score = daily_runs.best_score AND excluded.best_ticks < daily_runs.best_ticks);
                """,
                (utc_day, player_id, display_name, safe_score, safe_ticks, final_digest, submitted_at),
            )

            row = conn.execute(
                """
                SELECT display_name, best_score, best_ticks, final_digest, submitted_at
                FROM daily_runs
                WHERE utc_day = ? AND player_id = ?;
                """,
                (utc_day, player_id),
            ).fetchone()
            is_personal_best = row["final_digest"] == final_digest
            if is_personal_best:
                conn.execute(
                    "UPDATE daily_run_receipts SET is_personal_best = 1 WHERE final_digest = ?;",
                    (final_digest,),
                )

            best_score = int(row["best_score"])
            best_ticks = int(row["best_ticks"])
            rank = self._compute_daily_rank(conn, utc_day, best_score, best_ticks, row["submitted_at"], player_id)

            return DailySubmitResult(
                utc_day=utc_day,
                player_id=player_id,
                display_name=row["display_name"],
                score=safe_score,
                ticks=safe_ticks,
                best_score=best_score,
                best_ticks=best_ticks,
                rank=rank,
                is_personal_best=is_personal_best,
                duplicate=False,
                final_digest=final_digest,
                submitted_at=submitted_at,
            )

        return self._run_write_tx(_write)

    def get_daily_leaderboard(self, utc_day: str, limit: int = 20) -> list[DailyLeaderboardEntry]:
        """Return daily leaderboard entries ordered by score DESC, ticks ASC, submitted_at ASC."""
        safe_limit = max(1, min(100, int(limit)))
        with closing(self._connect()) as conn:
            rows = conn.execute(
                """
                SELECT player_id, display_name, best_score, best_ticks, final_digest, submitted_at
                FROM daily_runs
                WHERE utc_day = ?
                ORDER BY best_score DESC, best_ticks ASC, submitted_at ASC, player_id ASC
                LIMIT ?;
                """,
                (utc_day, safe_limit),
            ).fetchall()

        return [
            DailyLeaderboardEntry(
                rank=idx + 1,
                player_id=row["player_id"],
                display_name=row["display_name"],
                best_score=int(row["best_score"]),
                best_ticks=int(row["best_ticks"]),
                final_digest=row["final_digest"],
                submitted_at=row["submitted_at"],
            )
            for idx, row in enumerate(rows)
        ]

    def get_player_progression(self, player_id: str) -> Optional[PlayerProgressionRecord]:
        """Return latest meta-progression record for a player, or None if not yet created."""
        with closing(self._connect()) as conn:
            row = conn.execute(
                """
                SELECT player_id, rooms_cleared, bosses_defeated, daily_runs_completed,
                       rune_mastery_json, achievements_json, device_counters_json,
                       updated_at, progression_version
                FROM player_progression
                WHERE player_id = ?;
                """,
                (player_id,),
            ).fetchone()

        if row is None:
            return None

        try:
            mastery = json.loads(row["rune_mastery_json"])
            if not isinstance(mastery, list):
                mastery = []
        except json.JSONDecodeError:
            mastery = []

        try:
            achievements = json.loads(row["achievements_json"])
            if not isinstance(achievements, list):
                achievements = []
        except json.JSONDecodeError:
            achievements = []

        try:
            device_counters = json.loads(row["device_counters_json"])
            if not isinstance(device_counters, list):
                device_counters = []
        except (json.JSONDecodeError, KeyError, IndexError):
            device_counters = []

        return PlayerProgressionRecord(
            player_id=row["player_id"],
            rooms_cleared=max(0, int(row["rooms_cleared"])),
            bosses_defeated=max(0, int(row["bosses_defeated"])),
            daily_runs_completed=max(0, int(row["daily_runs_completed"])),
            rune_mastery=mastery,
            unlocked_achievement_ids=[str(x) for x in achievements if x],
            updated_at=row["updated_at"],
            progression_version=max(0, int(row["progression_version"])),
            device_counters=device_counters,
        )

    @staticmethod
    def _empty_bucket() -> dict[str, Any]:
        return {
            "roomsCleared": 0,
            "bossesDefeated": 0,
            "dailyRunsCompleted": 0,
            "runeMastery": {},
        }

    @classmethod
    def _merge_bucket(cls, target: dict[str, Any], incoming: dict[str, Any]) -> None:
        target["roomsCleared"] = max(target["roomsCleared"], max(0, int(incoming.get("roomsCleared", 0))))
        target["bossesDefeated"] = max(target["bossesDefeated"], max(0, int(incoming.get("bossesDefeated", 0))))
        target["dailyRunsCompleted"] = max(target["dailyRunsCompleted"], max(0, int(incoming.get("dailyRunsCompleted", 0))))
        mastery_map: dict[str, int] = target["runeMastery"]
        raw_mastery = incoming.get("runeMastery") or []
        if isinstance(raw_mastery, list):
            for entry in raw_mastery:
                if isinstance(entry, dict) and entry.get("glyphId"):
                    gid = str(entry["glyphId"]).strip().lower()
                    if gid:
                        mastery_map[gid] = max(mastery_map.get(gid, 0), max(0, int(entry.get("castCount", 0))))
        elif isinstance(raw_mastery, dict):
            for gid, count in raw_mastery.items():
                cleaned = str(gid).strip().lower()
                if cleaned:
                    mastery_map[cleaned] = max(mastery_map.get(cleaned, 0), max(0, int(count)))

    def upsert_player_progression(
        self,
        player_id: str,
        rooms_cleared: int,
        bosses_defeated: int,
        daily_runs_completed: int,
        rune_mastery: list[dict[str, Any]],
        unlocked_achievement_ids: list[str],
        expected_version: Optional[int] = None,
        device_counters: Optional[list[dict[str, Any]]] = None,
    ) -> PlayerProgressionRecord:
        """Persist meta-progression with OCC version check and G-Counter multi-device merge."""
        safe_rooms = max(0, int(rooms_cleared))
        safe_bosses = max(0, int(bosses_defeated))
        safe_dailies = max(0, int(daily_runs_completed))
        incoming_counters = device_counters or []
        updated_at = datetime.now(timezone.utc).isoformat()

        def _write(conn: sqlite3.Connection) -> PlayerProgressionRecord:
            existing = conn.execute(
                """
                SELECT rooms_cleared, bosses_defeated, daily_runs_completed,
                       rune_mastery_json, achievements_json, device_counters_json,
                       progression_version
                FROM player_progression
                WHERE player_id = ?;
                """,
                (player_id,),
            ).fetchone()

            current_version = max(0, int(existing["progression_version"])) if existing is not None else 0
            if expected_version is not None and expected_version != current_version:
                raise ProgressionVersionConflictError(current_version)

            buckets: dict[str, dict[str, Any]] = {}
            achievement_set: dict[str, None] = {}

            if existing is not None:
                try:
                    prev_counters = json.loads(existing["device_counters_json"])
                    if isinstance(prev_counters, list):
                        for entry in prev_counters:
                            if isinstance(entry, dict) and entry.get("deviceId"):
                                did = str(entry["deviceId"]).strip()
                                if did:
                                    b = buckets.setdefault(did, self._empty_bucket())
                                    self._merge_bucket(b, entry)
                except (json.JSONDecodeError, KeyError, IndexError):
                    pass

                # Preserve legacy aggregate values stored before deviceCounters existed
                cur_rooms_sum = sum(b["roomsCleared"] for b in buckets.values())
                cur_bosses_sum = sum(b["bossesDefeated"] for b in buckets.values())
                cur_dailies_sum = sum(b["dailyRunsCompleted"] for b in buckets.values())
                cur_mastery_sum: dict[str, int] = {}
                for b in buckets.values():
                    for gid, cnt in b["runeMastery"].items():
                        cur_mastery_sum[gid] = cur_mastery_sum.get(gid, 0) + cnt

                ex_rooms = max(0, int(existing["rooms_cleared"]))
                ex_bosses = max(0, int(existing["bosses_defeated"]))
                ex_dailies = max(0, int(existing["daily_runs_completed"]))
                if ex_rooms > cur_rooms_sum or ex_bosses > cur_bosses_sum or ex_dailies > cur_dailies_sum:
                    legacy = buckets.setdefault("_legacy", self._empty_bucket())
                    if ex_rooms > cur_rooms_sum:
                        legacy["roomsCleared"] += ex_rooms - cur_rooms_sum
                    if ex_bosses > cur_bosses_sum:
                        legacy["bossesDefeated"] += ex_bosses - cur_bosses_sum
                    if ex_dailies > cur_dailies_sum:
                        legacy["dailyRunsCompleted"] += ex_dailies - cur_dailies_sum

                try:
                    prev_mastery = json.loads(existing["rune_mastery_json"])
                    if isinstance(prev_mastery, list):
                        for entry in prev_mastery:
                            if isinstance(entry, dict) and entry.get("glyphId"):
                                gid = str(entry["glyphId"]).strip().lower()
                                ex_cnt = max(0, int(entry.get("castCount", 0)))
                                if gid and ex_cnt > cur_mastery_sum.get(gid, 0):
                                    legacy = buckets.setdefault("_legacy", self._empty_bucket())
                                    legacy["runeMastery"][gid] = legacy["runeMastery"].get(gid, 0) + (
                                        ex_cnt - cur_mastery_sum.get(gid, 0)
                                    )
                except json.JSONDecodeError:
                    pass

                try:
                    prev_ach = json.loads(existing["achievements_json"])
                    if isinstance(prev_ach, list):
                        for aid in prev_ach:
                            if aid:
                                achievement_set[str(aid).strip()] = None
                except json.JSONDecodeError:
                    pass

            if incoming_counters:
                for entry in incoming_counters:
                    if isinstance(entry, dict) and entry.get("deviceId"):
                        did = str(entry["deviceId"]).strip()
                        if did:
                            b = buckets.setdefault(did, self._empty_bucket())
                            self._merge_bucket(b, entry)
            else:
                # Legacy request without deviceCounters: raise "_legacy" bucket by any positive delta
                cur_rooms_sum = sum(b["roomsCleared"] for b in buckets.values())
                cur_bosses_sum = sum(b["bossesDefeated"] for b in buckets.values())
                cur_dailies_sum = sum(b["dailyRunsCompleted"] for b in buckets.values())
                cur_mastery_sum = {}
                for b in buckets.values():
                    for gid, cnt in b["runeMastery"].items():
                        cur_mastery_sum[gid] = cur_mastery_sum.get(gid, 0) + cnt

                if safe_rooms > cur_rooms_sum or safe_bosses > cur_bosses_sum or safe_dailies > cur_dailies_sum:
                    legacy = buckets.setdefault("_legacy", self._empty_bucket())
                    if safe_rooms > cur_rooms_sum:
                        legacy["roomsCleared"] += safe_rooms - cur_rooms_sum
                    if safe_bosses > cur_bosses_sum:
                        legacy["bossesDefeated"] += safe_bosses - cur_bosses_sum
                    if safe_dailies > cur_dailies_sum:
                        legacy["dailyRunsCompleted"] += safe_dailies - cur_dailies_sum

                for entry in rune_mastery:
                    gid = str(entry.get("glyphId", "")).strip().lower()
                    in_cnt = max(0, int(entry.get("castCount", 0)))
                    if gid and in_cnt > cur_mastery_sum.get(gid, 0):
                        legacy = buckets.setdefault("_legacy", self._empty_bucket())
                        diff = in_cnt - cur_mastery_sum.get(gid, 0)
                        legacy["runeMastery"][gid] = legacy["runeMastery"].get(gid, 0) + diff
                        cur_mastery_sum[gid] = in_cnt

            for aid in unlocked_achievement_ids:
                cleaned = str(aid).strip()
                if cleaned:
                    achievement_set[cleaned] = None

            # Compute authoritative aggregate totals as the sum across all device buckets
            merged_rooms = min(2_147_483_647, sum(b["roomsCleared"] for b in buckets.values()))
            merged_bosses = min(2_147_483_647, sum(b["bossesDefeated"] for b in buckets.values()))
            merged_dailies = min(2_147_483_647, sum(b["dailyRunsCompleted"] for b in buckets.values()))
            total_mastery_map: dict[str, int] = {}
            for b in buckets.values():
                for gid, cnt in b["runeMastery"].items():
                    total_mastery_map[gid] = min(2_147_483_647, total_mastery_map.get(gid, 0) + cnt)

            merged_mastery = [
                {"glyphId": gid, "castCount": count}
                for gid, count in sorted(total_mastery_map.items())
            ]
            merged_device_counters = [
                {
                    "deviceId": did,
                    "roomsCleared": b["roomsCleared"],
                    "bossesDefeated": b["bossesDefeated"],
                    "dailyRunsCompleted": b["dailyRunsCompleted"],
                    "runeMastery": [
                        {"glyphId": gid, "castCount": cnt}
                        for gid, cnt in sorted(b["runeMastery"].items())
                    ],
                }
                for did, b in sorted(buckets.items())
            ]
            merged_achievements = list(achievement_set.keys())
            next_version = current_version + 1

            conn.execute(
                """
                INSERT INTO player_progression (
                    player_id, rooms_cleared, bosses_defeated, daily_runs_completed,
                    rune_mastery_json, achievements_json, device_counters_json,
                    updated_at, progression_version
                )
                VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)
                ON CONFLICT(player_id) DO UPDATE SET
                    rooms_cleared = excluded.rooms_cleared,
                    bosses_defeated = excluded.bosses_defeated,
                    daily_runs_completed = excluded.daily_runs_completed,
                    rune_mastery_json = excluded.rune_mastery_json,
                    achievements_json = excluded.achievements_json,
                    device_counters_json = excluded.device_counters_json,
                    updated_at = excluded.updated_at,
                    progression_version = excluded.progression_version;
                """,
                (
                    player_id,
                    merged_rooms,
                    merged_bosses,
                    merged_dailies,
                    json.dumps(merged_mastery, separators=(",", ":"), ensure_ascii=False),
                    json.dumps(merged_achievements, separators=(",", ":"), ensure_ascii=False),
                    json.dumps(merged_device_counters, separators=(",", ":"), ensure_ascii=False),
                    updated_at,
                    next_version,
                ),
            )
            return PlayerProgressionRecord(
                player_id=player_id,
                rooms_cleared=merged_rooms,
                bosses_defeated=merged_bosses,
                daily_runs_completed=merged_dailies,
                rune_mastery=merged_mastery,
                unlocked_achievement_ids=merged_achievements,
                updated_at=updated_at,
                progression_version=next_version,
                device_counters=merged_device_counters,
            )

        return self._run_write_tx(_write)

    TELEMETRY_RETENTION_DAYS = 90
    TELEMETRY_MAX_ROWS = 100_000

    def insert_telemetry_batch(
        self,
        session_id: str,
        client_version: str,
        events: list[dict[str, Any]],
    ) -> tuple[int, str]:
        """Batch-insert privacy-filtered telemetry events and prune expired/excess rows."""
        now = datetime.now(timezone.utc)
        received_at = now.isoformat()
        retention_cutoff = (now - timedelta(days=self.TELEMETRY_RETENTION_DAYS)).isoformat()
        rows = [
            (
                session_id,
                client_version,
                str(ev["eventType"]),
                str(ev.get("status", ""))[:48],
                max(0.0, float(ev.get("metricMs", 0.0))),
                str(ev.get("detail", ""))[:256],
                str(ev.get("occurredAtUtc") or received_at)[:64],
                received_at,
            )
            for ev in events
        ]

        def _write(conn: sqlite3.Connection) -> int:
            conn.executemany(
                """
                INSERT INTO telemetry_events (
                    session_id, client_version, event_type, status, metric_ms, detail, occurred_at, received_at
                )
                VALUES (?, ?, ?, ?, ?, ?, ?, ?);
                """,
                rows,
            )
            conn.execute("DELETE FROM telemetry_events WHERE received_at < ?;", (retention_cutoff,))
            conn.execute(
                """
                DELETE FROM telemetry_events
                WHERE id <= (
                    SELECT id FROM telemetry_events ORDER BY id DESC LIMIT 1 OFFSET ?
                );
                """,
                (self.TELEMETRY_MAX_ROWS,),
            )
            return len(rows)

        count = self._run_write_tx(_write)
        return count, received_at

    def get_telemetry_summary(self, days: int = 7) -> dict[str, Any]:
        """Return aggregated privacy-preserving telemetry counts for the trailing window."""
        safe_days = max(1, min(90, int(days)))
        cutoff = (datetime.now(timezone.utc) - timedelta(days=safe_days)).isoformat()
        with closing(self._connect()) as conn:
            totals_row = conn.execute(
                """
                SELECT
                    COUNT(*) AS total_events,
                    COUNT(DISTINCT session_id) AS unique_sessions,
                    SUM(CASE WHEN event_type = 'room_cleared' THEN 1 ELSE 0 END) AS rooms_cleared,
                    SUM(CASE WHEN event_type = 'player_died' THEN 1 ELSE 0 END) AS player_deaths,
                    SUM(CASE WHEN event_type = 'boss_defeated' THEN 1 ELSE 0 END) AS bosses_defeated,
                    SUM(CASE WHEN event_type = 'daily_completed' THEN 1 ELSE 0 END) AS daily_completed,
                    SUM(CASE WHEN event_type = 'crash_breadcrumb' THEN 1 ELSE 0 END) AS crash_breadcrumbs
                FROM telemetry_events
                WHERE received_at >= ?;
                """,
                (cutoff,),
            ).fetchone()
            rune_rows = conn.execute(
                """
                SELECT status, COUNT(*) AS cnt
                FROM telemetry_events
                WHERE received_at >= ? AND event_type = 'rune_cast'
                GROUP BY status;
                """,
                (cutoff,),
            ).fetchall()

        rune_by_status = {
            (row["status"] or "unknown"): int(row["cnt"])
            for row in rune_rows
        }
        return {
            "days": safe_days,
            "totalEvents": int(totals_row["total_events"] or 0),
            "uniqueSessions": int(totals_row["unique_sessions"] or 0),
            "runeCastByStatus": rune_by_status,
            "roomsCleared": int(totals_row["rooms_cleared"] or 0),
            "playerDeaths": int(totals_row["player_deaths"] or 0),
            "bossesDefeated": int(totals_row["bosses_defeated"] or 0),
            "dailyCompleted": int(totals_row["daily_completed"] or 0),
            "crashBreadcrumbs": int(totals_row["crash_breadcrumbs"] or 0),
        }

    def upsert_daily_ghost(
        self,
        seed: int,
        player_id: str,
        display_name: str,
        score: int,
        duration_ms: int,
        payload_b64: str,
        payload_bytes: int,
        ttl_seconds: int = 604800,
        max_per_seed: int = 5,
        now_utc: Optional[datetime] = None,
    ) -> DailyGhostSaveResult:
        """Atomically store a daily ghost, prune expired rows, and retain only top max_per_seed."""
        now = now_utc.astimezone(timezone.utc) if now_utc is not None else datetime.now(timezone.utc)
        now_iso = now.isoformat()
        expires_iso = (now + timedelta(seconds=max(60, int(ttl_seconds)))).isoformat()
        safe_seed = int(seed)
        safe_score = max(0, int(score))
        safe_duration = max(1, int(duration_ms))
        safe_cap = max(1, min(5, int(max_per_seed)))

        def _write(conn: sqlite3.Connection) -> DailyGhostSaveResult:
            conn.execute("DELETE FROM daily_ghosts WHERE expires_at <= ?;", (now_iso,))
            conn.execute(
                """
                INSERT INTO daily_ghosts (
                    seed, player_id, display_name, score, duration_ms,
                    payload_b64, payload_bytes, created_at, expires_at
                )
                VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)
                ON CONFLICT(seed, player_id) DO UPDATE SET
                    display_name = excluded.display_name,
                    score = excluded.score,
                    duration_ms = excluded.duration_ms,
                    payload_b64 = excluded.payload_b64,
                    payload_bytes = excluded.payload_bytes,
                    created_at = excluded.created_at,
                    expires_at = excluded.expires_at
                WHERE excluded.score > daily_ghosts.score
                    OR (excluded.score = daily_ghosts.score AND excluded.duration_ms < daily_ghosts.duration_ms);
                """,
                (
                    safe_seed,
                    player_id,
                    display_name,
                    safe_score,
                    safe_duration,
                    payload_b64,
                    int(payload_bytes),
                    now_iso,
                    expires_iso,
                ),
            )
            ranked_rows = conn.execute(
                """
                SELECT id, player_id, expires_at
                FROM daily_ghosts
                WHERE seed = ?
                ORDER BY score DESC, duration_ms ASC, created_at ASC, id ASC;
                """,
                (safe_seed,),
            ).fetchall()

            keep_ids = [row["id"] for row in ranked_rows[:safe_cap]]
            drop_ids = [row["id"] for row in ranked_rows[safe_cap:]]
            if drop_ids:
                placeholders = ",".join("?" for _ in drop_ids)
                conn.execute(f"DELETE FROM daily_ghosts WHERE id IN ({placeholders});", drop_ids)

            rank: Optional[int] = None
            kept_expires = expires_iso
            for idx, row in enumerate(ranked_rows[:safe_cap]):
                if row["player_id"] == player_id:
                    rank = idx + 1
                    kept_expires = row["expires_at"]
                    break

            return DailyGhostSaveResult(
                seed=safe_seed,
                accepted=True,
                kept_in_top=rank is not None,
                rank=rank,
                total_for_seed=len(keep_ids),
                expires_at=kept_expires,
            )

        return self._run_write_tx(_write)

    def get_daily_ghosts(
        self,
        seed: int,
        limit: int = 5,
        now_utc: Optional[datetime] = None,
    ) -> list[DailyGhostRecord]:
        now = now_utc.astimezone(timezone.utc) if now_utc is not None else datetime.now(timezone.utc)
        now_iso = now.isoformat()
        safe_limit = max(1, min(5, int(limit)))
        with closing(self._connect()) as conn:
            rows = conn.execute(
                """
                SELECT seed, player_id, display_name, score, duration_ms,
                       payload_b64, payload_bytes, created_at, expires_at
                FROM daily_ghosts
                WHERE seed = ? AND expires_at > ?
                ORDER BY score DESC, duration_ms ASC, created_at ASC, id ASC
                LIMIT ?;
                """,
                (int(seed), now_iso, safe_limit),
            ).fetchall()
        return [
            DailyGhostRecord(
                seed=int(row["seed"]),
                player_id=row["player_id"],
                display_name=row["display_name"],
                score=int(row["score"]),
                duration_ms=int(row["duration_ms"]),
                payload_b64=row["payload_b64"],
                payload_bytes=int(row["payload_bytes"]),
                created_at=row["created_at"],
                expires_at=row["expires_at"],
            )
            for row in rows
        ]

    def insert_gravestone(
        self,
        dungeon_id: str,
        player_id: str,
        epitaph_code: str,
        cause_code: str,
        floor_depth: int,
        room_index: int,
        pos_x: float,
        pos_z: float,
        dominant_glyph: str,
        ttl_seconds: int = 259200,
        max_per_dungeon: int = 100,
        now_utc: Optional[datetime] = None,
    ) -> FallenGravestoneRecord:
        now = now_utc.astimezone(timezone.utc) if now_utc is not None else datetime.now(timezone.utc)
        now_iso = now.isoformat()
        expires_iso = (now + timedelta(seconds=max(60, int(ttl_seconds)))).isoformat()
        safe_cap = max(3, min(200, int(max_per_dungeon)))

        def _write(conn: sqlite3.Connection) -> FallenGravestoneRecord:
            conn.execute("DELETE FROM fallen_gravestones WHERE expires_at <= ?;", (now_iso,))
            cursor = conn.execute(
                """
                INSERT INTO fallen_gravestones (
                    dungeon_id, player_id, epitaph_code, cause_code,
                    floor_depth, room_index, pos_x, pos_z, dominant_glyph,
                    created_at, expires_at
                )
                VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?);
                """,
                (
                    dungeon_id,
                    player_id,
                    epitaph_code,
                    cause_code,
                    int(floor_depth),
                    int(room_index),
                    float(pos_x),
                    float(pos_z),
                    dominant_glyph,
                    now_iso,
                    expires_iso,
                ),
            )
            new_id = int(cursor.lastrowid)
            old_rows = conn.execute(
                """
                SELECT id
                FROM fallen_gravestones
                WHERE dungeon_id = ?
                ORDER BY created_at DESC, id DESC
                LIMIT -1 OFFSET ?;
                """,
                (dungeon_id, safe_cap),
            ).fetchall()
            if old_rows:
                drop_ids = [r["id"] for r in old_rows]
                placeholders = ",".join("?" for _ in drop_ids)
                conn.execute(f"DELETE FROM fallen_gravestones WHERE id IN ({placeholders});", drop_ids)

            return FallenGravestoneRecord(
                gravestone_id=new_id,
                dungeon_id=dungeon_id,
                epitaph_code=epitaph_code,
                cause_code=cause_code,
                floor_depth=int(floor_depth),
                room_index=int(room_index),
                pos_x=float(pos_x),
                pos_z=float(pos_z),
                dominant_glyph=dominant_glyph,
                created_at=now_iso,
                expires_at=expires_iso,
            )

        return self._run_write_tx(_write)

    def get_random_gravestones(
        self,
        dungeon_id: str,
        limit: int = 3,
        recent_window: int = 30,
        now_utc: Optional[datetime] = None,
    ) -> list[FallenGravestoneRecord]:
        now = now_utc.astimezone(timezone.utc) if now_utc is not None else datetime.now(timezone.utc)
        now_iso = now.isoformat()
        safe_limit = max(1, min(3, int(limit)))
        safe_window = max(safe_limit, min(100, int(recent_window)))
        with closing(self._connect()) as conn:
            rows = conn.execute(
                """
                SELECT id, dungeon_id, epitaph_code, cause_code,
                       floor_depth, room_index, pos_x, pos_z, dominant_glyph,
                       created_at, expires_at
                FROM fallen_gravestones
                WHERE dungeon_id = ? AND expires_at > ?
                ORDER BY created_at DESC, id DESC
                LIMIT ?;
                """,
                (dungeon_id, now_iso, safe_window),
            ).fetchall()

        picked = random.sample(rows, min(len(rows), safe_limit)) if rows else []
        return [
            FallenGravestoneRecord(
                gravestone_id=int(row["id"]),
                dungeon_id=row["dungeon_id"],
                epitaph_code=row["epitaph_code"],
                cause_code=row["cause_code"],
                floor_depth=int(row["floor_depth"]),
                room_index=int(row["room_index"]),
                pos_x=float(row["pos_x"]),
                pos_z=float(row["pos_z"]),
                dominant_glyph=row["dominant_glyph"],
                created_at=row["created_at"],
                expires_at=row["expires_at"],
            )
            for row in picked
        ]

    @staticmethod
    def _compute_daily_rank(
        conn: sqlite3.Connection,
        utc_day: str,
        best_score: int,
        best_ticks: int,
        submitted_at: str,
        player_id: str,
    ) -> int:
        row = conn.execute(
            """
            SELECT 1 + COUNT(*) AS rank
            FROM daily_runs
            WHERE utc_day = ?
              AND (
                  best_score > ?
                  OR (best_score = ? AND best_ticks < ?)
                  OR (best_score = ? AND best_ticks = ? AND submitted_at < ?)
                  OR (best_score = ? AND best_ticks = ? AND submitted_at = ? AND player_id < ?)
              );
            """,
            (
                utc_day,
                best_score,
                best_score,
                best_ticks,
                best_score,
                best_ticks,
                submitted_at,
                best_score,
                best_ticks,
                submitted_at,
                player_id,
            ),
        ).fetchone()
        return int(row["rank"])

    @staticmethod
    def _row_to_record(row: Optional[sqlite3.Row]) -> Optional[PlayerRecord]:
        if row is None:
            return None
        return PlayerRecord(
            player_id=row["player_id"],
            username=row["username"],
            display_name=row["display_name"],
            password_hash=row["password_hash"],
            feed_key=row["feed_key"],
            created_at=row["created_at"],
        )
