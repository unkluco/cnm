"""Unit and HTTP tests for deterministic daily run seed and replay verification."""

from __future__ import annotations

import copy
from datetime import datetime, timezone
import json
import os
import sys
import tempfile
import unittest

_API_ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
if _API_ROOT not in sys.path:
    sys.path.insert(0, _API_ROOT)

from app.replay import (  # noqa: E402
    CURRENT_FORMAT_VERSION,
    EVENT_BOSS_DEFEATED,
    EVENT_ENEMY_DEFEATED,
    EVENT_ROOM_CLEARED,
    EVENT_ROOM_ENTERED,
    EVENT_RUN_ENDED,
    EVENT_RUN_START,
    EVENT_RUNE_CAST,
    MAX_EVENTS,
    MAX_PAYLOAD_BYTES,
    compute_checkpoint_hash,
    compute_final_digest,
    compute_genesis_hash,
    derive_daily_seed,
    verify_daily_replay,
)

KNOWN_UTC_DAY = "2026-12-20"
KNOWN_SEED = 1431930203

try:
    from fastapi.testclient import TestClient  # type: ignore
    from app.adafruit import AdafruitIOClient  # type: ignore
    from app.config import Settings  # type: ignore
    from app.main import create_app  # type: ignore
    from app.rate_limit import LoginRateLimiter  # type: ignore
    from app.security import create_access_token, hash_password  # type: ignore

    _HAS_FASTAPI = True
except ImportError:
    _HAS_FASTAPI = False


def build_valid_replay(
    utc_day: str = KNOWN_UTC_DAY,
    events: list[dict] | None = None,
    checkpoints_raw: list[tuple[int, int, int, int, int]] | None = None,
    is_daily_run: bool = True,
) -> dict:
    seed = derive_daily_seed(utc_day)
    if events is None:
        events = [
            {"tick": 0, "kind": EVENT_RUN_START, "arg0": 0, "arg1": 0},
            {"tick": 5, "kind": EVENT_ROOM_ENTERED, "arg0": 0, "arg1": 0},
            {"tick": 12, "kind": EVENT_RUNE_CAST, "arg0": 1, "arg1": 2},
            {"tick": 20, "kind": EVENT_ENEMY_DEFEATED, "arg0": 10, "arg1": 1},
            {"tick": 25, "kind": EVENT_ROOM_CLEARED, "arg0": 0, "arg1": 100},
            {"tick": 30, "kind": EVENT_RUN_ENDED, "arg0": 1, "arg1": 250},
        ]
    if checkpoints_raw is None:
        checkpoints_raw = [(25, 0, 95, 250, 42)]

    prev_hash = compute_genesis_hash(CURRENT_FORMAT_VERSION, utc_day, seed)
    checkpoints: list[dict] = []
    for tick, room_index, hp, score, rng_cursor in checkpoints_raw:
        rolling = compute_checkpoint_hash(prev_hash, tick, room_index, hp, score, rng_cursor)
        checkpoints.append(
            {
                "tick": tick,
                "roomIndex": room_index,
                "hp": hp,
                "score": score,
                "rngCursor": rng_cursor,
                "rollingHash": rolling,
            }
        )
        prev_hash = rolling

    last_event_tick = events[-1]["tick"] if events else 0
    final_digest = compute_final_digest(prev_hash, len(events), last_event_tick)

    return {
        "formatVersion": CURRENT_FORMAT_VERSION,
        "gameVersion": "1.0.0",
        "saveVersion": 3,
        "utcDay": utc_day,
        "seed": seed,
        "isDailyRun": is_daily_run,
        "events": events,
        "checkpoints": checkpoints,
        "finalDigest": final_digest,
    }


class TestReplayVerification(unittest.TestCase):
    def test_daily_seed_matches_cross_platform_vector(self) -> None:
        self.assertEqual(derive_daily_seed(KNOWN_UTC_DAY), KNOWN_SEED)
        self.assertEqual(derive_daily_seed("2024-02-29") > 0, True)

    def test_daily_seed_rejects_invalid_dates(self) -> None:
        for bad in ("2026-13-01", "2025-02-29", "2026/12/20", "2026-12-20 ", "", "2026-1-1", "٢٠٢٦-١٢-٢٠"):
            with self.assertRaises(ValueError):
                derive_daily_seed(bad)

    def test_valid_daily_replay_is_accepted(self) -> None:
        payload = build_valid_replay()
        raw_len = len(json.dumps(payload).encode("utf-8"))
        result = verify_daily_replay(payload, expected_utc_day=KNOWN_UTC_DAY, raw_byte_length=raw_len)
        self.assertTrue(result.accepted, result.reason)
        self.assertEqual(result.utc_day, KNOWN_UTC_DAY)
        self.assertEqual(result.seed, KNOWN_SEED)
        self.assertEqual(result.events_count, 6)
        self.assertEqual(result.checkpoints_count, 1)

    def test_tampered_fields_are_rejected(self) -> None:
        base = build_valid_replay()

        bad_score = copy.deepcopy(base)
        bad_score["checkpoints"][0]["score"] += 1
        self.assertFalse(verify_daily_replay(bad_score).accepted)

        bad_hp = copy.deepcopy(base)
        bad_hp["checkpoints"][0]["hp"] += 5
        self.assertFalse(verify_daily_replay(bad_hp).accepted)

        bad_seed = copy.deepcopy(base)
        bad_seed["seed"] += 1
        self.assertFalse(verify_daily_replay(bad_seed).accepted)

        bad_digest = copy.deepcopy(base)
        bad_digest["finalDigest"] = "0" * 64
        self.assertFalse(verify_daily_replay(bad_digest).accepted)

        not_daily = build_valid_replay(is_daily_run=False)
        self.assertFalse(verify_daily_replay(not_daily).accepted)

        wrong_day = verify_daily_replay(base, expected_utc_day="2026-12-21")
        self.assertFalse(wrong_day.accepted)

    def test_rejects_oversized_payload_and_event_cap(self) -> None:
        base = build_valid_replay()
        self.assertFalse(verify_daily_replay(base, raw_byte_length=MAX_PAYLOAD_BYTES + 1).accepted)

        too_many_events = [{"tick": i, "kind": EVENT_RUNE_CAST, "arg0": 0, "arg1": 0} for i in range(MAX_EVENTS + 1)]
        overflow_payload = build_valid_replay(events=too_many_events, checkpoints_raw=[])
        self.assertFalse(verify_daily_replay(overflow_payload).accepted)

    def test_rejects_bool_as_int(self) -> None:
        bad_version = build_valid_replay()
        bad_version["formatVersion"] = True
        self.assertFalse(verify_daily_replay(bad_version).accepted)

        bad_tick = build_valid_replay()
        bad_tick["events"][0]["tick"] = False
        self.assertFalse(verify_daily_replay(bad_tick).accepted)

        bad_score = build_valid_replay()
        bad_score["checkpoints"][0]["score"] = True
        self.assertFalse(verify_daily_replay(bad_score).accepted)

    def test_rejects_implausible_score_room_clear_and_boss_count(self) -> None:
        high_score = build_valid_replay(checkpoints_raw=[(25, 0, 100, 5001, 1)])
        self.assertFalse(verify_daily_replay(high_score).accepted)

        fast_clear_events = [
            {"tick": 0, "kind": EVENT_ROOM_ENTERED, "arg0": 0, "arg1": 0},
            {"tick": 9, "kind": EVENT_ROOM_CLEARED, "arg0": 0, "arg1": 100},
        ]
        fast_clear = build_valid_replay(events=fast_clear_events, checkpoints_raw=[])
        self.assertFalse(verify_daily_replay(fast_clear).accepted)

        too_many_bosses = [
            {"tick": i, "kind": EVENT_BOSS_DEFEATED, "arg0": i, "arg1": 0}
            for i in range(11)
        ]
        boss_payload = build_valid_replay(events=too_many_bosses, checkpoints_raw=[])
        self.assertFalse(verify_daily_replay(boss_payload).accepted)

    def test_rejects_non_monotonic_ticks_and_unsupported_version(self) -> None:
        non_mono_events = [
            {"tick": 10, "kind": EVENT_RUN_START, "arg0": 0, "arg1": 0},
            {"tick": 9, "kind": EVENT_RUNE_CAST, "arg0": 0, "arg1": 0},
        ]
        self.assertFalse(verify_daily_replay(build_valid_replay(events=non_mono_events, checkpoints_raw=[])).accepted)

        bad_ver = build_valid_replay()
        bad_ver["formatVersion"] = 2
        self.assertFalse(verify_daily_replay(bad_ver).accepted)

    def test_empty_events_and_invalid_lifecycle_rejected(self) -> None:
        empty_payload = build_valid_replay(events=[], checkpoints_raw=[])
        result = verify_daily_replay(empty_payload)
        self.assertFalse(result.accepted)

        # Missing RunStart
        no_start = build_valid_replay(
            events=[
                {"tick": 0, "kind": EVENT_ROOM_ENTERED, "arg0": 0, "arg1": 0},
                {"tick": 15, "kind": EVENT_ROOM_CLEARED, "arg0": 0, "arg1": 100},
                {"tick": 20, "kind": EVENT_RUN_ENDED, "arg0": 1, "arg1": 100},
            ],
            checkpoints_raw=[(15, 0, 90, 100, 1)],
        )
        self.assertFalse(verify_daily_replay(no_start).accepted)

        # Event after RunEnded
        after_end = build_valid_replay(
            events=[
                {"tick": 0, "kind": EVENT_RUN_START, "arg0": 0, "arg1": 0},
                {"tick": 5, "kind": EVENT_ROOM_ENTERED, "arg0": 0, "arg1": 0},
                {"tick": 20, "kind": EVENT_ROOM_CLEARED, "arg0": 0, "arg1": 100},
                {"tick": 25, "kind": EVENT_RUN_ENDED, "arg0": 1, "arg1": 100},
                {"tick": 30, "kind": EVENT_RUNE_CAST, "arg0": 0, "arg1": 0},
            ],
            checkpoints_raw=[(20, 0, 90, 100, 1)],
        )
        self.assertFalse(verify_daily_replay(after_end).accepted)

        # RoomCleared without RoomEntered (RunStart does NOT enter a room)
        no_enter = build_valid_replay(
            events=[
                {"tick": 0, "kind": EVENT_RUN_START, "arg0": 0, "arg1": 0},
                {"tick": 20, "kind": EVENT_ROOM_CLEARED, "arg0": 0, "arg1": 100},
                {"tick": 25, "kind": EVENT_RUN_ENDED, "arg0": 1, "arg1": 100},
            ],
            checkpoints_raw=[(20, 0, 90, 100, 1)],
        )
        self.assertFalse(verify_daily_replay(no_enter).accepted)

        # Checkpoint roomIndex mismatch with RoomCleared arg0
        mismatch = build_valid_replay(checkpoints_raw=[(25, 1, 95, 250, 42)])
        self.assertFalse(verify_daily_replay(mismatch).accepted)

        # HP out of range
        bad_hp = build_valid_replay(checkpoints_raw=[(25, 0, 10001, 250, 42)])
        self.assertFalse(verify_daily_replay(bad_hp).accepted)

        # Checkpoint count mismatch
        missing_cp = build_valid_replay(checkpoints_raw=[])
        self.assertFalse(verify_daily_replay(missing_cp).accepted)

    def test_utc_day_window_and_server_recomputed_score(self) -> None:
        payload = build_valid_replay(utc_day="2026-12-20")
        # Same day and 1-day grace accepted
        ok_same = verify_daily_replay(payload, server_utc_day="2026-12-20", grace_days=1)
        self.assertTrue(ok_same.accepted, ok_same.reason)
        # 1 room (100) + 1 enemy (25) + 0 boss + victory (300) + hp 95 (95) = 520
        self.assertEqual(ok_same.computed_score, 520)
        self.assertEqual(ok_same.verification_mode, "experimental_server_recomputed")

        ok_grace = verify_daily_replay(payload, server_utc_day="2026-12-21", grace_days=1)
        self.assertTrue(ok_grace.accepted, ok_grace.reason)

        # Stale (> grace_days) rejected
        stale = verify_daily_replay(payload, server_utc_day="2026-12-22", grace_days=1)
        self.assertFalse(stale.accepted)

        # Future date rejected
        future = verify_daily_replay(payload, server_utc_day="2026-12-19", grace_days=1)
        self.assertFalse(future.accepted)

        # Spoofed client score > max(computed*2, computed+1000) rejected
        spoofed = build_valid_replay(checkpoints_raw=[(25, 0, 95, 1521, 42)])
        self.assertFalse(verify_daily_replay(spoofed).accepted)

        # Non-monotonic checkpoint score rejected
        two_rooms_events = [
            {"tick": 0, "kind": EVENT_RUN_START, "arg0": 0, "arg1": 0},
            {"tick": 5, "kind": EVENT_ROOM_ENTERED, "arg0": 0, "arg1": 0},
            {"tick": 20, "kind": EVENT_ROOM_CLEARED, "arg0": 0, "arg1": 200},
            {"tick": 25, "kind": EVENT_ROOM_ENTERED, "arg0": 1, "arg1": 0},
            {"tick": 40, "kind": EVENT_ROOM_CLEARED, "arg0": 1, "arg1": 150},
            {"tick": 45, "kind": EVENT_RUN_ENDED, "arg0": 1, "arg1": 150},
        ]
        non_mono_score = build_valid_replay(
            events=two_rooms_events,
            checkpoints_raw=[(20, 0, 90, 200, 1), (40, 1, 90, 150, 2)],
        )
        self.assertFalse(verify_daily_replay(non_mono_score).accepted)


@unittest.skipUnless(_HAS_FASTAPI, "FastAPI test dependencies not installed")
class TestDailyVerifyEndpoint(unittest.TestCase):
    def _build_client(self, tmpdir: str):
        db_path = os.path.join(tmpdir, "daily_test.db")
        settings = Settings(
            ADAFRUIT_IO_USERNAME="",
            ADAFRUIT_IO_KEY="",
            JWT_SECRET="unit-test-jwt-secret-key-at-least-32-chars",
            ACCESS_TOKEN_TTL_SECONDS=3600,
            SQLITE_DB_PATH=db_path,
        )
        aio_client = AdafruitIOClient(
            username="",
            api_key="",
            base_url=settings.adafruit_io_base_url,
            timeout_seconds=1.0,
            configured=False,
        )
        app = create_app(
            custom_settings=settings,
            custom_adafruit=aio_client,
            custom_rate_limiter=LoginRateLimiter(5, 60),
            utc_now_provider=lambda: datetime(2026, 12, 20, 12, 0, 0, tzinfo=timezone.utc),
        )
        player = app.state.container.db.create_player(
            player_id="ply_daily_test",
            username="daily_runner",
            display_name="Daily Runner",
            password_hash=hash_password("StrongPass123!"),
            feed_key="light-souls-ply_daily_test",
        )
        token, _ = create_access_token(
            player_id=player.player_id,
            username=player.username,
            ttl_seconds=3600,
            secret=settings.jwt_secret,
        )
        return TestClient(app), {"Authorization": f"Bearer {token}"}

    def test_endpoint_verifies_valid_and_rejects_tampered_and_oversized(self) -> None:
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmpdir:
            client, headers = self._build_client(tmpdir)
            with client:
                unauth = client.post("/v1/daily/verify", json=build_valid_replay())
                self.assertEqual(unauth.status_code, 401)

                valid = client.post("/v1/daily/verify", headers=headers, json=build_valid_replay())
                self.assertEqual(valid.status_code, 200)
                body = valid.json()
                self.assertTrue(body["accepted"])
                self.assertEqual(body["utcDay"], KNOWN_UTC_DAY)
                self.assertEqual(body["seed"], KNOWN_SEED)
                self.assertTrue(body["experimental"])
                self.assertEqual(body["verificationMode"], "experimental_server_recomputed")
                self.assertEqual(body["computedScore"], 520)
                self.assertEqual(body["serverUtcDay"], KNOWN_UTC_DAY)

                tampered = build_valid_replay()
                tampered["checkpoints"][0]["score"] += 1
                bad = client.post("/v1/daily/verify", headers=headers, json=tampered)
                self.assertEqual(bad.status_code, 200)
                self.assertFalse(bad.json()["accepted"])

                oversized_raw = '{"gameVersion":"' + ("a" * (MAX_PAYLOAD_BYTES + 1)) + '"}'
                too_big = client.post(
                    "/v1/daily/verify",
                    headers={**headers, "Content-Type": "application/json"},
                    content=oversized_raw.encode("utf-8"),
                )
                self.assertEqual(too_big.status_code, 413)

                bad_type = build_valid_replay()
                bad_type["seed"] = True
                schema_err = client.post("/v1/daily/verify", headers=headers, json=bad_type)
                self.assertEqual(schema_err.status_code, 422)


if __name__ == "__main__":
    unittest.main()
