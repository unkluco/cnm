from dataclasses import dataclass
from datetime import datetime, timezone
from pathlib import Path
import sqlite3
from typing import Optional


class DuplicateUsernameError(Exception):
    """Phát sinh khi tên đăng nhập đã tồn tại."""


@dataclass(frozen=True)
class PlayerRecord:
    """Bản ghi tài khoản người chơi lưu trong SQLite."""

    player_id: str
    username: str
    display_name: str
    password_hash: str
    feed_key: str
    created_at: str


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
