from dataclasses import dataclass
from datetime import datetime, timezone
import json
from pathlib import Path
import sqlite3
from typing import Any, Optional


class DuplicateUsernameError(Exception):
    """Phát sinh khi tên đăng nhập đã tồn tại."""


class SaveVersionConflictError(Exception):
    """Phát sinh khi bản lưu gửi lên cũ hơn phiên bản đang lưu trên máy chủ."""

    def __init__(self, current_version: int) -> None:
        super().__init__(f"Save version conflict (server at v{current_version}).")
        self.current_version = current_version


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
        conn = sqlite3.connect(self._db_path, timeout=10.0)
        conn.row_factory = sqlite3.Row
        conn.execute("PRAGMA journal_mode=WAL;")
        conn.execute("PRAGMA foreign_keys=ON;")
        return conn

    def init_db(self) -> None:
        """Khởi tạo thư mục chứa DB (nếu cần) và tạo bảng players."""
        if self._db_path != ":memory:":
            Path(self._db_path).parent.mkdir(parents=True, exist_ok=True)

        with self._connect() as conn:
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

        try:
            with self._connect() as conn:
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
                conn.commit()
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
        with self._connect() as conn:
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
        with self._connect() as conn:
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
        with self._connect() as conn:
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

        with self._connect() as conn:
            conn.execute("BEGIN IMMEDIATE;")
            existing = conn.execute(
                "SELECT save_version FROM player_saves WHERE player_id = ?;",
                (player_id,),
            ).fetchone()
            current_version = max(0, int(existing["save_version"])) if existing is not None else 0

            if expected_version is not None and current_version > expected_version:
                conn.rollback()
                raise SaveVersionConflictError(current_version)

            next_version = max(current_version, expected_version or 0) + 1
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
            conn.commit()

        return PlayerSaveRecord(
            player_id=player_id,
            coins=safe_coins,
            inventory_slots=inventory_slots,
            updated_at=updated_at,
            save_version=next_version,
        )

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
