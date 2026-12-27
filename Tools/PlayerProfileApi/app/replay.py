"""Deterministic daily run seed derivation and replay integrity verification (stdlib only)."""

from __future__ import annotations

from dataclasses import dataclass
from datetime import date, timedelta
import hashlib
import hmac
import re
import struct

SEED_PREFIX = "light-souls:daily:v1:"
CURRENT_FORMAT_VERSION = 1
MAX_PAYLOAD_BYTES = 65536
MAX_EVENTS = 2048
MAX_CHECKPOINTS = 128

EVENT_RUN_START = 0
EVENT_ROOM_ENTERED = 1
EVENT_RUNE_CAST = 2
EVENT_ENEMY_DEFEATED = 3
EVENT_ROOM_CLEARED = 4
EVENT_BOSS_DEFEATED = 5
EVENT_DAMAGE_TAKEN = 6
EVENT_RUN_ENDED = 7

MIN_EVENT_KIND = EVENT_RUN_START
MAX_EVENT_KIND = EVENT_RUN_ENDED
MIN_TICKS_PER_ROOM_CLEAR = 10
MAX_ROOMS_PER_RUN = 128
MAX_BOSSES_PER_RUN = 10
MAX_ENEMIES_PER_RUN = 5000
MAX_HP_VALUE = 10000

# Authoritative server-side scoring formula constants (experimental until full simulation replay exists)
SCORE_PER_ROOM_CLEARED = 100
SCORE_PER_ENEMY_DEFEATED = 25
SCORE_PER_BOSS_DEFEATED = 500
SCORE_VICTORY_BONUS = 300
SCORE_MAX_HP_BONUS = 200
VERIFICATION_MODE = "experimental_server_recomputed"

_UTC_DAY_RE = re.compile(r"^[0-9]{4}-[0-9]{2}-[0-9]{2}$")
_SHA256_HEX_RE = re.compile(r"^[0-9a-f]{64}$")


@dataclass(frozen=True)
class ReplayVerificationResult:
    accepted: bool
    utc_day: str
    seed: int
    reason: str
    events_count: int
    checkpoints_count: int
    final_digest: str
    computed_score: int = 0
    verification_mode: str = VERIFICATION_MODE


def _is_strict_int(value: object) -> bool:
    return isinstance(value, int) and not isinstance(value, bool)


def _is_valid_utc_day(utc_day: object) -> bool:
    if not isinstance(utc_day, str) or not _UTC_DAY_RE.fullmatch(utc_day):
        return False
    year = int(utc_day[0:4])
    month = int(utc_day[5:7])
    day = int(utc_day[8:10])
    try:
        date(year, month, day)
    except ValueError:
        return False
    return True


def _sha256_hex(text: str) -> str:
    return hashlib.sha256(text.encode("utf-8")).hexdigest()


def derive_daily_seed(utc_day: str) -> int:
    if not _is_valid_utc_day(utc_day):
        raise ValueError("utc_day must be a valid YYYY-MM-DD calendar date.")
    digest = hashlib.sha256((SEED_PREFIX + utc_day).encode("utf-8")).digest()
    seed = struct.unpack(">I", digest[:4])[0] & 0x7FFFFFFF
    return 1 if seed == 0 else seed


def compute_genesis_hash(format_version: int, utc_day: str, seed: int) -> str:
    return _sha256_hex(f"genesis|{format_version}|{utc_day}|{seed}")


def compute_checkpoint_hash(
    prev_hash: str,
    tick: int,
    room_index: int,
    hp: int,
    score: int,
    rng_cursor: int,
) -> str:
    return _sha256_hex(f"{prev_hash}|{tick}|{room_index}|{hp}|{score}|{rng_cursor}")


def compute_final_digest(last_hash: str, event_count: int, last_event_tick: int) -> str:
    return _sha256_hex(f"final|{last_hash}|{event_count}|{last_event_tick}")


def _reject(
    reason: str,
    utc_day: str = "",
    seed: int = 0,
    events_count: int = 0,
    checkpoints_count: int = 0,
    final_digest: str = "",
) -> ReplayVerificationResult:
    return ReplayVerificationResult(
        accepted=False,
        utc_day=utc_day,
        seed=seed,
        reason=reason,
        events_count=events_count,
        checkpoints_count=checkpoints_count,
        final_digest=final_digest,
    )


def verify_daily_replay(
    payload: dict,
    expected_utc_day: str | None = None,
    raw_byte_length: int | None = None,
    server_utc_day: str | None = None,
    grace_days: int = 1,
) -> ReplayVerificationResult:
    if raw_byte_length is not None:
        if not _is_strict_int(raw_byte_length) or raw_byte_length < 0 or raw_byte_length > MAX_PAYLOAD_BYTES:
            return _reject("Replay payload exceeds maximum byte size.")

    if not isinstance(payload, dict):
        return _reject("Replay payload must be a JSON object.")

    format_version = payload.get("formatVersion")
    if not _is_strict_int(format_version) or format_version != CURRENT_FORMAT_VERSION:
        return _reject("Unsupported replay format version.")

    if payload.get("isDailyRun") is not True:
        return _reject("Replay is not marked as a daily run.")

    utc_day = payload.get("utcDay")
    if not _is_valid_utc_day(utc_day):
        return _reject("Invalid utcDay format.")

    if expected_utc_day is not None:
        if not _is_valid_utc_day(expected_utc_day) or utc_day != expected_utc_day:
            return _reject("utcDay does not match expected daily run date.", utc_day=utc_day)

    if server_utc_day is not None:
        if not _is_valid_utc_day(server_utc_day):
            return _reject("Invalid server UTC day.", utc_day=utc_day)
        run_date = date.fromisoformat(utc_day)
        srv_date = date.fromisoformat(server_utc_day)
        if run_date > srv_date:
            return _reject("utcDay cannot be in the future.", utc_day=utc_day)
        if run_date < srv_date - timedelta(days=max(0, grace_days)):
            return _reject("utcDay is outside the allowed submission window.", utc_day=utc_day)

    seed = payload.get("seed")
    expected_seed = derive_daily_seed(utc_day)
    if not _is_strict_int(seed) or seed <= 0 or seed != expected_seed:
        return _reject(
            "Daily run seed does not match utcDay.",
            utc_day=utc_day,
            seed=seed if _is_strict_int(seed) else 0,
        )

    game_version = payload.get("gameVersion", "")
    if not isinstance(game_version, str):
        return _reject("gameVersion must be a string.", utc_day=utc_day, seed=seed)

    save_version = payload.get("saveVersion", 0)
    if not _is_strict_int(save_version) or save_version < 0:
        return _reject("saveVersion must be a non-negative integer.", utc_day=utc_day, seed=seed)

    events = payload.get("events")
    checkpoints = payload.get("checkpoints")
    if not isinstance(events, list) or len(events) > MAX_EVENTS:
        return _reject("Replay events list is invalid or exceeds limit.", utc_day=utc_day, seed=seed)
    if len(events) == 0:
        return _reject("Replay events must not be empty.", utc_day=utc_day, seed=seed)
    if not isinstance(checkpoints, list) or len(checkpoints) > MAX_CHECKPOINTS:
        return _reject("Replay checkpoints list is invalid or exceeds limit.", utc_day=utc_day, seed=seed)

    events_count = len(events)
    checkpoints_count = len(checkpoints)

    final_digest = payload.get("finalDigest")
    if not isinstance(final_digest, str) or not _SHA256_HEX_RE.fullmatch(final_digest):
        return _reject(
            "finalDigest is malformed.",
            utc_day=utc_day,
            seed=seed,
            events_count=events_count,
            checkpoints_count=checkpoints_count,
        )

    last_event_tick = 0
    room_start_tick: int | None = None
    active_room_index: int | None = None
    run_ended_seen = False
    victory = False
    bosses_defeated = 0
    enemies_defeated = 0
    room_cleared_events: list[tuple[int, int]] = []

    for idx, ev in enumerate(events):
        if not isinstance(ev, dict):
            return _reject("Event entry must be an object.", utc_day, seed, events_count, checkpoints_count, final_digest)

        tick = ev.get("tick")
        kind = ev.get("kind")
        arg0 = ev.get("arg0")
        arg1 = ev.get("arg1")
        if not (_is_strict_int(tick) and _is_strict_int(kind) and _is_strict_int(arg0) and _is_strict_int(arg1)):
            return _reject("Event fields must be integers.", utc_day, seed, events_count, checkpoints_count, final_digest)

        if tick < 0 or (idx > 0 and tick < last_event_tick):
            return _reject("Event ticks must be non-negative and monotonic.", utc_day, seed, events_count, checkpoints_count, final_digest)

        if kind < MIN_EVENT_KIND or kind > MAX_EVENT_KIND:
            return _reject("Unknown replay event kind.", utc_day, seed, events_count, checkpoints_count, final_digest)

        if run_ended_seen:
            return _reject("Events are not allowed after RunEnded.", utc_day, seed, events_count, checkpoints_count, final_digest)

        if idx == 0 and kind != EVENT_RUN_START:
            return _reject("First event must be RunStart.", utc_day, seed, events_count, checkpoints_count, final_digest)

        if idx > 0 and kind == EVENT_RUN_START:
            return _reject("Replay must contain exactly one RunStart event.", utc_day, seed, events_count, checkpoints_count, final_digest)

        if kind == EVENT_ROOM_ENTERED:
            if arg0 < 0:
                return _reject("RoomEntered roomIndex must be non-negative.", utc_day, seed, events_count, checkpoints_count, final_digest)
            room_start_tick = tick
            active_room_index = arg0
        elif kind == EVENT_ROOM_CLEARED:
            if (
                room_start_tick is None
                or active_room_index is None
                or arg0 != active_room_index
                or (tick - room_start_tick) < MIN_TICKS_PER_ROOM_CLEAR
            ):
                return _reject("RoomCleared occurred too quickly, without RoomEntered, or with mismatched roomIndex.", utc_day, seed, events_count, checkpoints_count, final_digest)
            room_cleared_events.append((tick, arg0))
            room_start_tick = None
            active_room_index = None
        elif kind == EVENT_ENEMY_DEFEATED:
            enemies_defeated += 1
        elif kind == EVENT_BOSS_DEFEATED:
            bosses_defeated += 1
        elif kind == EVENT_RUN_ENDED:
            run_ended_seen = True
            victory = arg0 == 1

        last_event_tick = tick

    if not run_ended_seen:
        return _reject("Replay must end with a RunEnded event.", utc_day, seed, events_count, checkpoints_count, final_digest)

    rooms_cleared = len(room_cleared_events)
    if rooms_cleared > MAX_ROOMS_PER_RUN:
        return _reject("RoomCleared count exceeds plausibility bound.", utc_day, seed, events_count, checkpoints_count, final_digest)
    if bosses_defeated > MAX_BOSSES_PER_RUN:
        return _reject("BossDefeated count exceeds plausibility bound.", utc_day, seed, events_count, checkpoints_count, final_digest)
    if enemies_defeated > MAX_ENEMIES_PER_RUN:
        return _reject("EnemyDefeated count exceeds plausibility bound.", utc_day, seed, events_count, checkpoints_count, final_digest)

    if checkpoints_count != rooms_cleared:
        return _reject("Checkpoints count must match RoomCleared events.", utc_day, seed, events_count, checkpoints_count, final_digest)

    prev_hash = compute_genesis_hash(format_version, utc_day, seed)
    last_cp_tick = 0
    last_room_index = -1
    last_score = 0
    last_hp = 0
    max_score = 0
    for idx, cp in enumerate(checkpoints):
        if not isinstance(cp, dict):
            return _reject("Checkpoint entry must be an object.", utc_day, seed, events_count, checkpoints_count, final_digest)

        tick = cp.get("tick")
        room_index = cp.get("roomIndex")
        hp = cp.get("hp")
        score = cp.get("score")
        rng_cursor = cp.get("rngCursor")
        rolling_hash = cp.get("rollingHash")

        if not (
            _is_strict_int(tick)
            and _is_strict_int(room_index)
            and _is_strict_int(hp)
            and _is_strict_int(score)
            and _is_strict_int(rng_cursor)
        ):
            return _reject("Checkpoint numeric fields must be integers.", utc_day, seed, events_count, checkpoints_count, final_digest)

        if not isinstance(rolling_hash, str) or not _SHA256_HEX_RE.fullmatch(rolling_hash):
            return _reject("Checkpoint rollingHash is malformed.", utc_day, seed, events_count, checkpoints_count, final_digest)

        if tick < 0 or (idx > 0 and tick < last_cp_tick):
            return _reject("Checkpoint ticks must be non-negative and monotonic.", utc_day, seed, events_count, checkpoints_count, final_digest)

        if room_index < 0 or hp < 0 or hp > MAX_HP_VALUE or score < 0:
            return _reject("Checkpoint values are out of valid bounds.", utc_day, seed, events_count, checkpoints_count, final_digest)

        if idx > 0 and room_index <= last_room_index:
            return _reject("Checkpoint roomIndex must be strictly increasing.", utc_day, seed, events_count, checkpoints_count, final_digest)

        if idx > 0 and score < last_score:
            return _reject("Checkpoint score must be monotonic non-decreasing.", utc_day, seed, events_count, checkpoints_count, final_digest)

        ev_tick, ev_room_index = room_cleared_events[idx]
        if tick != ev_tick or room_index != ev_room_index:
            return _reject("Checkpoint does not match corresponding RoomCleared event.", utc_day, seed, events_count, checkpoints_count, final_digest)

        expected_hash = compute_checkpoint_hash(prev_hash, tick, room_index, hp, score, rng_cursor)
        if not hmac.compare_digest(rolling_hash, expected_hash):
            return _reject("Checkpoint rolling hash mismatch.", utc_day, seed, events_count, checkpoints_count, final_digest)

        prev_hash = expected_hash
        last_cp_tick = tick
        last_room_index = room_index
        last_score = score
        last_hp = hp
        if score > max_score:
            max_score = score

    if checkpoints_count > 0 and last_cp_tick > last_event_tick:
        return _reject("Checkpoint tick exceeds last event tick.", utc_day, seed, events_count, checkpoints_count, final_digest)

    computed_score = (
        rooms_cleared * SCORE_PER_ROOM_CLEARED
        + enemies_defeated * SCORE_PER_ENEMY_DEFEATED
        + bosses_defeated * SCORE_PER_BOSS_DEFEATED
        + (SCORE_VICTORY_BONUS if victory else 0)
        + min(last_hp, SCORE_MAX_HP_BONUS)
    )
    max_allowed_score = max(computed_score * 2, computed_score + 1000)
    if max_score > max_allowed_score:
        return _reject("Checkpoint score exceeds plausibility bound.", utc_day, seed, events_count, checkpoints_count, final_digest)

    expected_final = compute_final_digest(prev_hash, events_count, last_event_tick)
    if not hmac.compare_digest(final_digest, expected_final):
        return _reject("Final digest mismatch.", utc_day, seed, events_count, checkpoints_count, final_digest)

    return ReplayVerificationResult(
        accepted=True,
        utc_day=utc_day,
        seed=seed,
        reason="ok",
        events_count=events_count,
        checkpoints_count=checkpoints_count,
        final_digest=final_digest,
        computed_score=computed_score,
        verification_mode=VERIFICATION_MODE,
    )
