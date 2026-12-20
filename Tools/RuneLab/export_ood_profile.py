"""Export LSOO v1 RMDS open-set binary profile and evaluate hybrid OOD combos.

Calibration (Energy, RMDS, and $P threshold) is fit strictly on the
`development` split (plus the LSRU reference bank for RMDS). Final metrics are
evaluated on the held-out test split plus the deterministic 140 synthetic OOD
strokes from `ood_stress_v2.py` (145 OOD total).
"""

from __future__ import annotations

import argparse
import hashlib
import json
import math
import struct
import sys
import zlib
from pathlib import Path
from typing import Sequence

import numpy as np

RUNE_LAB_DIR = Path(__file__).resolve().parent
REPO_ROOT = RUNE_LAB_DIR.parents[1]
if str(RUNE_LAB_DIR) not in sys.path:
    sys.path.insert(0, str(RUNE_LAB_DIR))

import benchmark_v2 as b2  # noqa: E402
import ood_stress_v2 as ood  # noqa: E402

MAGIC = b"LSOO"
FORMAT_VERSION = 1
HEADER_STRUCT = struct.Struct("<4sIIIIfffffII")
HEADER_SIZE = HEADER_STRUCT.size  # 48 bytes
PAYLOAD_FLOATS = (b2.CLASS_COUNT * b2.EMBED_DIM) * 2 + b2.EMBED_DIM * 2
PAYLOAD_BYTES = PAYLOAD_FLOATS * 4  # 19968 bytes
TOTAL_BYTES = HEADER_SIZE + PAYLOAD_BYTES  # 20016 bytes
DEFAULT_SHRINKAGE = 0.5
DEFAULT_OUT = REPO_ROOT / "Assets" / "Resources" / "RuneCasting" / "RuneOpenSetProfile.bytes"


def _validate_finite_float(name: str, value: float, allow_negative: bool = True, allow_zero: bool = True) -> float:
    f = float(value)
    if not math.isfinite(f):
        raise ValueError(f"{name} must be finite, got {value!r}")
    if not allow_negative and f < 0.0:
        raise ValueError(f"{name} must be non-negative, got {value!r}")
    if not allow_zero and f == 0.0:
        raise ValueError(f"{name} must be non-zero, got {value!r}")
    return f


def _validate_array(name: str, arr: np.ndarray, expected_shape: tuple[int, ...], require_non_negative: bool) -> np.ndarray:
    a = np.asarray(arr, dtype="<f4")
    if a.shape != expected_shape:
        raise ValueError(f"{name} shape mismatch: got {a.shape}, expected {expected_shape}")
    if not np.isfinite(a).all():
        raise ValueError(f"{name} contains non-finite values.")
    if require_non_negative and bool((a < 0.0).any()):
        raise ValueError(f"{name} contains negative values.")
    return np.ascontiguousarray(a, dtype="<f4")


def pack_lsoo_profile(
    profile: b2.RmdsProfile,
    energy_temperature: float,
    min_energy: float,
    min_rmds: float,
    max_geometric_distance: float,
    shrinkage: float = DEFAULT_SHRINKAGE,
) -> tuple[bytes, int]:
    """Pack a validated RmdsProfile and calibration scalars into LSOO v1 bytes."""
    cls_shape = (b2.CLASS_COUNT, b2.EMBED_DIM)
    vec_shape = (b2.EMBED_DIM,)

    class_means = _validate_array("class_means", profile.class_means, cls_shape, require_non_negative=False)
    class_inv_var = _validate_array("class_inv_var", profile.class_inv_var, cls_shape, require_non_negative=True)
    bg_mean = _validate_array("bg_mean", profile.bg_mean, vec_shape, require_non_negative=False)
    bg_inv_var = _validate_array("bg_inv_var", profile.bg_inv_var, vec_shape, require_non_negative=True)

    temp = _validate_finite_float("energy_temperature", energy_temperature, allow_negative=False, allow_zero=False)
    e_thr = _validate_finite_float("min_energy", min_energy, allow_negative=True, allow_zero=True)
    r_thr = _validate_finite_float("min_rmds", min_rmds, allow_negative=True, allow_zero=True)
    dp_thr = _validate_finite_float("max_geometric_distance", max_geometric_distance, allow_negative=False, allow_zero=True)
    sh = _validate_finite_float("shrinkage", shrinkage, allow_negative=False, allow_zero=True)
    if sh > 1.0:
        raise ValueError(f"shrinkage must be in [0, 1], got {sh}")

    payload = (
        class_means.tobytes(order="C")
        + class_inv_var.tobytes(order="C")
        + bg_mean.tobytes(order="C")
        + bg_inv_var.tobytes(order="C")
    )
    if len(payload) != PAYLOAD_BYTES:
        raise ValueError(f"Unexpected payload size: got {len(payload)}, expected {PAYLOAD_BYTES}")

    crc32 = zlib.crc32(payload) & 0xFFFFFFFF
    header = HEADER_STRUCT.pack(
        MAGIC,
        FORMAT_VERSION,
        b2.CLASS_COUNT,
        b2.EMBED_DIM,
        PAYLOAD_BYTES,
        temp,
        e_thr,
        r_thr,
        dp_thr,
        sh,
        crc32,
        0,
    )
    data = header + payload
    if len(data) != TOTAL_BYTES:
        raise ValueError(f"Unexpected LSOO total size: got {len(data)}, expected {TOTAL_BYTES}")
    return data, crc32


def unpack_lsoo_profile(data: bytes) -> dict:
    """Strictly parse and validate an LSOO v1 binary profile (checks CRC before float decode)."""
    if len(data) < HEADER_SIZE:
        raise ValueError(f"LSOO buffer too short: {len(data)} < {HEADER_SIZE}")
    (
        magic,
        version,
        num_classes,
        embed_dim,
        payload_bytes,
        energy_temperature,
        min_energy,
        min_rmds,
        max_geometric_distance,
        shrinkage,
        crc32,
        reserved,
    ) = HEADER_STRUCT.unpack_from(data, 0)
    if magic != MAGIC:
        raise ValueError(f"Invalid LSOO magic: {magic!r}")
    if version != FORMAT_VERSION:
        raise ValueError(f"Unsupported LSOO format version: {version}")
    if num_classes != b2.CLASS_COUNT or embed_dim != b2.EMBED_DIM:
        raise ValueError(f"Unexpected LSOO dimensions: ({num_classes}, {embed_dim})")
    if payload_bytes != PAYLOAD_BYTES or len(data) != HEADER_SIZE + payload_bytes:
        raise ValueError(f"LSOO size mismatch: len={len(data)}, payload_bytes={payload_bytes}")

    payload = data[HEADER_SIZE:]
    actual_crc = zlib.crc32(payload) & 0xFFFFFFFF
    if actual_crc != crc32:
        raise ValueError(f"LSOO CRC-32 mismatch: expected 0x{crc32:08X}, got 0x{actual_crc:08X}")

    _validate_finite_float("energy_temperature", energy_temperature, allow_negative=False, allow_zero=False)
    _validate_finite_float("min_energy", min_energy)
    _validate_finite_float("min_rmds", min_rmds)
    _validate_finite_float("max_geometric_distance", max_geometric_distance, allow_negative=False)
    sh = _validate_finite_float("shrinkage", shrinkage, allow_negative=False)
    if sh > 1.0:
        raise ValueError(f"Invalid shrinkage in LSOO header: {sh}")

    floats = np.frombuffer(payload, dtype="<f4")
    c_len = b2.CLASS_COUNT * b2.EMBED_DIM
    class_means = _validate_array("class_means", floats[:c_len].reshape(b2.CLASS_COUNT, b2.EMBED_DIM).copy(), (b2.CLASS_COUNT, b2.EMBED_DIM), False)
    class_inv_var = _validate_array("class_inv_var", floats[c_len:2 * c_len].reshape(b2.CLASS_COUNT, b2.EMBED_DIM).copy(), (b2.CLASS_COUNT, b2.EMBED_DIM), True)
    off = 2 * c_len
    bg_mean = _validate_array("bg_mean", floats[off:off + b2.EMBED_DIM].copy(), (b2.EMBED_DIM,), False)
    bg_inv_var = _validate_array("bg_inv_var", floats[off + b2.EMBED_DIM:].copy(), (b2.EMBED_DIM,), True)

    return {
        "format_version": version,
        "num_classes": num_classes,
        "embedding_dim": embed_dim,
        "payload_bytes": payload_bytes,
        "energy_temperature": float(energy_temperature),
        "min_energy": float(min_energy),
        "min_rmds": float(min_rmds),
        "max_geometric_distance": float(max_geometric_distance),
        "shrinkage": float(shrinkage),
        "crc32": int(crc32),
        "reserved": int(reserved),
        "profile": b2.RmdsProfile(
            class_means=class_means,
            class_inv_var=class_inv_var,
            bg_mean=bg_mean,
            bg_inv_var=bg_inv_var,
        ),
    }


def _calibrate_on_dev(
    dev_samples: Sequence[dict],
    dev_emb: np.ndarray,
    refs: np.ndarray,
    shrinkage: float,
) -> dict:
    dev_scores = np.stack([b2.class_max_cosines(e, refs) for e in dev_emb], axis=0)

    # Energy gate fit strictly on dev split.
    best_temp = 0.05
    best_energy_key = (-1.0, -1.0)
    best_energy_thr = 0.0
    for temp in (0.02, 0.05, 0.1, 0.2, 0.5):
        dev_e = np.array([b2.compute_energy(s, temp) for s in dev_scores], dtype=np.float64)
        thr = b2._tune_gate_on_dev(dev_samples, dev_scores, dev_e, b2.FLEXIBLE_THRESHOLD, b2.DEFAULT_MARGIN)
        m = b2.evaluate_predictions(dev_samples, dev_scores, b2.FLEXIBLE_THRESHOLD, b2.DEFAULT_MARGIN, dev_e >= thr)
        key = (-m["invalid_far"], m["accepted_recall"])
        if key > best_energy_key:
            best_energy_key = key
            best_temp = temp
            best_energy_thr = thr

    # RMDS fit strictly on valid dev embeddings + reference bank embeddings.
    dev_valid_idx = [i for i, s in enumerate(dev_samples) if s["expected"] != "invalid"]
    fit_embs = np.concatenate([dev_emb[dev_valid_idx], refs.reshape(-1, b2.EMBED_DIM)], axis=0)
    fit_labels = [b2.RUNE_INDEX[dev_samples[i]["expected"]] for i in dev_valid_idx]
    for c in range(b2.CLASS_COUNT):
        fit_labels.extend([c] * b2.REFS_PER_CLASS)
    rmds_profile = b2.fit_rmds_profile(fit_embs, fit_labels, shrinkage=shrinkage)
    dev_rmds = np.array([b2.compute_rmds(e, rmds_profile)[0] for e in dev_emb], dtype=np.float64)
    rmds_thr = b2._tune_gate_on_dev(dev_samples, dev_scores, dev_rmds, b2.FLEXIBLE_THRESHOLD, b2.DEFAULT_MARGIN)

    # $P permissive ceiling calibrated on valid dev strokes (95th percentile).
    templates = b2.build_canonical_templates(b2.POINT_COUNT)
    valid_dev_dists = np.array(
        [b2.dollar_p_predict(s["points"], templates)[1] for s in dev_samples if s["expected"] != "invalid"],
        dtype=np.float64,
    )
    dp_thr = float(np.quantile(valid_dev_dists, 0.95))

    return {
        "profile": rmds_profile,
        "energy_temperature": float(best_temp),
        "min_energy": float(best_energy_thr),
        "min_rmds": float(rmds_thr),
        "max_geometric_distance": float(dp_thr),
        "shrinkage": float(shrinkage),
        "templates": templates,
        "dev_dp_q95": float(dp_thr),
        "dev_dp_q99": float(np.quantile(valid_dev_dists, 0.99)),
        "dev_rmds_stats": {
            "min_valid": float(dev_rmds[dev_valid_idx].min()),
            "median_valid": float(np.median(dev_rmds[dev_valid_idx])),
        },
    }


def _evaluate_combos(
    args: argparse.Namespace,
    refs: np.ndarray,
    test_samples: Sequence[dict],
    test_tensors: Sequence[np.ndarray],
    cal: dict,
) -> dict:
    id_indices = [i for i, s in enumerate(test_samples) if s["expected"] != "invalid"]
    real_inv_indices = [i for i, s in enumerate(test_samples) if s["expected"] == "invalid"]
    id_samples = [test_samples[i] for i in id_indices]
    real_inv_samples = [test_samples[i] for i in real_inv_indices]

    synth_ood = ood.generate_ood_strokes(args.seed)
    near_raw = [s for s in synth_ood if s["group"] == "near_ood"]
    far_raw = [s for s in synth_ood if s["group"] == "far_ood"]
    near_samples, near_tensors = ood._render_group(near_raw)
    far_samples, far_tensors = ood._render_group(far_raw)
    if len(near_samples) != ood.NEAR_OOD_COUNT or len(far_samples) != ood.FAR_OOD_COUNT:
        raise RuntimeError(f"Expected 70 near + 70 far OOD, got {len(near_samples)} + {len(far_samples)}.")

    eval_tensors = list(test_tensors) + near_tensors + far_tensors
    eval_samples = list(test_samples) + near_samples + far_samples
    n_test = len(test_tensors)
    n_near = len(near_tensors)

    def split_arrays(arr: np.ndarray):
        test_part = arr[:n_test]
        near_part = arr[n_test:n_test + n_near]
        far_part = arr[n_test + n_near:]
        return test_part[id_indices], test_part[real_inv_indices], near_part, far_part

    def build_method(name: str, scores: np.ndarray, conf: np.ndarray, threshold: float, extra: np.ndarray | None = None) -> dict:
        id_s, ri_s, near_s, far_s = split_arrays(scores)
        id_c, ri_c, near_c, far_c = split_arrays(conf)
        if extra is not None:
            id_e, ri_e, near_e, far_e = split_arrays(extra)
            all_e = np.concatenate([ri_e, near_e, far_e], axis=0)
        else:
            id_e = ri_e = near_e = far_e = all_e = None
        all_samples = real_inv_samples + near_samples + far_samples
        all_s = np.concatenate([ri_s, near_s, far_s], axis=0)
        all_c = np.concatenate([ri_c, near_c, far_c], axis=0)
        subsets = {
            "real_invalid": ood._evaluate_subset(id_samples, id_s, id_c, id_e, real_inv_samples, ri_s, ri_c, ri_e, threshold, b2.DEFAULT_MARGIN),
            "near_ood": ood._evaluate_subset(id_samples, id_s, id_c, id_e, near_samples, near_s, near_c, near_e, threshold, b2.DEFAULT_MARGIN),
            "far_ood": ood._evaluate_subset(id_samples, id_s, id_c, id_e, far_samples, far_s, far_c, far_e, threshold, b2.DEFAULT_MARGIN),
            "all_ood": ood._evaluate_subset(id_samples, id_s, id_c, id_e, all_samples, all_s, all_c, all_e, threshold, b2.DEFAULT_MARGIN),
        }
        return {"name": name, "threshold": threshold, "subsets": subsets}

    dp_thr = cal["max_geometric_distance"]
    rmds_thr = cal["min_rmds"]
    profile = cal["profile"]

    dp_dists = np.array([b2.dollar_p_predict(s["points"], cal["templates"])[1] for s in eval_samples], dtype=np.float64)
    dp_pass = dp_dists <= dp_thr

    fp32_sess = b2._create_ort_session(args.onnx, threads=4)
    fp32_emb, fp32_p50, fp32_p95 = b2._run_embeddings(fp32_sess, eval_tensors)
    fp32_scores = np.stack([b2.class_max_cosines(e, refs) for e in fp32_emb], axis=0)
    fp32_conf = fp32_scores.max(axis=1)
    fp32_rmds = np.array([b2.compute_rmds(e, profile)[0] for e in fp32_emb], dtype=np.float64)
    fp32_rmds_pass = fp32_rmds >= rmds_thr
    fp32_penalty = float(fp32_rmds.max() - fp32_rmds.min() + 100.0)
    fp32_dp_rmds_conf = np.where(dp_pass, fp32_rmds, fp32_rmds - fp32_penalty)

    methods = [
        build_method("FP32 (0.80)", fp32_scores, fp32_conf, b2.FLEXIBLE_THRESHOLD),
        build_method("RMDS + FP32 (0.80)", fp32_scores, fp32_rmds, b2.FLEXIBLE_THRESHOLD, fp32_rmds_pass),
        build_method("$P + RMDS + FP32 (0.80)", fp32_scores, fp32_dp_rmds_conf, b2.FLEXIBLE_THRESHOLD, dp_pass & fp32_rmds_pass),
    ]

    args.work_dir.mkdir(parents=True, exist_ok=True)
    fp16_res = b2._try_export_fp16(args.onnx, args.work_dir / "ViTTinyRune.fp16.onnx")
    if fp16_res["status"] == "ok":
        fp16_sess = b2._create_ort_session(Path(fp16_res["path"]), threads=4)
        fp16_emb, fp16_p50, fp16_p95 = b2._run_embeddings(fp16_sess, eval_tensors)
        fp16_scores = np.stack([b2.class_max_cosines(e, refs) for e in fp16_emb], axis=0)
        fp16_conf = fp16_scores.max(axis=1)
        fp16_rmds = np.array([b2.compute_rmds(e, profile)[0] for e in fp16_emb], dtype=np.float64)
        fp16_rmds_pass = fp16_rmds >= rmds_thr
        fp16_penalty = float(fp16_rmds.max() - fp16_rmds.min() + 100.0)
        fp16_dp_rmds_conf = np.where(dp_pass, fp16_rmds, fp16_rmds - fp16_penalty)
        fp16_res["parity"] = b2._cosine_parity(fp32_emb, fp16_emb)
        fp16_res["p50_ms"] = fp16_p50
        fp16_res["p95_ms"] = fp16_p95

        methods.insert(1, build_method("FP16 (0.80)", fp16_scores, fp16_conf, b2.FLEXIBLE_THRESHOLD))
        methods.insert(3, build_method("RMDS + FP16 (0.80)", fp16_scores, fp16_rmds, b2.FLEXIBLE_THRESHOLD, fp16_rmds_pass))
        methods.append(build_method("$P + RMDS + FP16 (0.80)", fp16_scores, fp16_dp_rmds_conf, b2.FLEXIBLE_THRESHOLD, dp_pass & fp16_rmds_pass))

    # Also evaluate using the fixed reference $P ceiling (0.135) if different from dev q95.
    dp_pass_135 = dp_dists <= ood.DP_PREFILTER_THRESHOLD
    fp32_dp135_conf = np.where(dp_pass_135, fp32_rmds, fp32_rmds - fp32_penalty)
    methods.append(build_method(
        f"$P ({ood.DP_PREFILTER_THRESHOLD:.3f}) + RMDS + FP32 (0.80)",
        fp32_scores,
        fp32_dp135_conf,
        b2.FLEXIBLE_THRESHOLD,
        dp_pass_135 & fp32_rmds_pass,
    ))

    return {
        "counts": {
            "test_valid": len(id_samples),
            "real_invalid": len(real_inv_samples),
            "near_ood": len(near_samples),
            "far_ood": len(far_samples),
            "all_ood": len(real_inv_samples) + len(near_samples) + len(far_samples),
        },
        "fp32_latency_ms": {"p50": fp32_p50, "p95": fp32_p95},
        "fp16": fp16_res,
        "dp_pass_rate_valid_test": float(dp_pass[id_indices].mean()),
        "dp_pass_rate_135_valid_test": float(dp_pass_135[id_indices].mean()),
        "methods": methods,
    }


def export_profile(args: argparse.Namespace) -> dict:
    refs = b2.load_lsru_references(args.refs)
    dev_raw, test_raw = b2.load_dataset(args.samples, args.split)
    dev_samples, dev_tensors = ood._render_group(dev_raw)
    test_samples, test_tensors = ood._render_group(test_raw)

    fp32_sess = b2._create_ort_session(args.onnx, threads=4)
    dev_emb, _, _ = b2._run_embeddings(fp32_sess, dev_tensors)

    cal = _calibrate_on_dev(dev_samples, dev_emb, refs, shrinkage=args.shrinkage)
    dp_ceiling = args.max_geo_distance if args.max_geo_distance is not None else cal["max_geometric_distance"]
    cal["max_geometric_distance"] = float(dp_ceiling)

    blob, crc32 = pack_lsoo_profile(
        cal["profile"],
        energy_temperature=cal["energy_temperature"],
        min_energy=cal["min_energy"],
        min_rmds=cal["min_rmds"],
        max_geometric_distance=dp_ceiling,
        shrinkage=args.shrinkage,
    )
    # Round-trip self-check before writing to Assets/Resources.
    parsed = unpack_lsoo_profile(blob)
    sha256 = hashlib.sha256(blob).hexdigest()

    args.out.parent.mkdir(parents=True, exist_ok=True)
    args.out.write_bytes(blob)

    slash_ref_rmds, slash_ref_cls = b2.compute_rmds(refs[0, 0], parsed["profile"])
    eval_report = _evaluate_combos(args, refs, test_samples, test_tensors, cal)

    report = {
        "format": "LSOO v1",
        "output_path": str(args.out),
        "bytes": len(blob),
        "header_bytes": HEADER_SIZE,
        "payload_bytes": PAYLOAD_BYTES,
        "crc32_uint32": crc32,
        "crc32_hex": f"0x{crc32:08X}",
        "sha256": sha256,
        "calibration": {
            "development_count": len(dev_samples),
            "energy_temperature": parsed["energy_temperature"],
            "min_energy": parsed["min_energy"],
            "min_rmds": parsed["min_rmds"],
            "max_geometric_distance": parsed["max_geometric_distance"],
            "dev_dp_q95": cal["dev_dp_q95"],
            "dev_dp_q99": cal["dev_dp_q99"],
            "shrinkage": parsed["shrinkage"],
        },
        "parity": {
            "slash_ref0_rmds": float(slash_ref_rmds),
            "slash_ref0_class": int(slash_ref_cls),
        },
        "seed": args.seed,
        **eval_report,
    }
    return report


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--onnx", type=Path, default=b2.DEFAULT_ONNX)
    parser.add_argument("--refs", type=Path, default=b2.DEFAULT_REFS)
    parser.add_argument("--samples", type=Path, default=b2.DEFAULT_SAMPLES)
    parser.add_argument("--split", type=Path, default=b2.DEFAULT_SPLIT)
    parser.add_argument("--work-dir", type=Path, default=b2.DEFAULT_WORK_DIR)
    parser.add_argument("--out", type=Path, default=DEFAULT_OUT)
    parser.add_argument("--json-out", type=Path, default=None)
    parser.add_argument("--seed", type=int, default=ood.DEFAULT_SEED)
    parser.add_argument("--shrinkage", type=float, default=DEFAULT_SHRINKAGE)
    parser.add_argument("--max-geo-distance", type=float, default=None, help="Override $P ceiling (defaults to dev q95).")
    args = parser.parse_args()

    try:
        report = export_profile(args)
    except ModuleNotFoundError as exc:
        print(f"Missing required dependency: {exc}.", file=sys.stderr)
        return 2

    cal = report["calibration"]
    print(f"Wrote {report['output_path']} ({report['bytes']} bytes)")
    print(f"SHA-256: {report['sha256']}")
    print(f"CRC-32:  {report['crc32_hex']} ({report['crc32_uint32']})")
    print(
        f"Calibration (dev={cal['development_count']}): "
        f"T={cal['energy_temperature']:.4f}, min_energy={cal['min_energy']:.6f}, "
        f"min_rmds={cal['min_rmds']:.6f}, max_geo_dist={cal['max_geometric_distance']:.6f} "
        f"(q95={cal['dev_dp_q95']:.6f}, q99={cal['dev_dp_q99']:.6f}), shrinkage={cal['shrinkage']:.3f}"
    )
    print(
        f"Parity slash ref[0,0]: class={report['parity']['slash_ref0_class']}, "
        f"rmds={report['parity']['slash_ref0_rmds']:.6f}"
    )
    print(
        f"FP32 latency p50/p95: {report['fp32_latency_ms']['p50']:.2f}/{report['fp32_latency_ms']['p95']:.2f} ms"
    )
    if report["fp16"].get("status") == "ok":
        p = report["fp16"]["parity"]
        print(
            f"FP16 size={report['fp16']['size_mb']:.2f} MB, "
            f"min_cos={p['min_cosine']:.6f}, mean_cos={p['mean_cosine']:.6f}, "
            f"p50/p95={report['fp16']['p50_ms']:.2f}/{report['fp16']['p95_ms']:.2f} ms"
        )
    print()
    ood._print_markdown_table(report)

    if args.json_out is not None:
        args.json_out.parent.mkdir(parents=True, exist_ok=True)
        args.json_out.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        print(f"\nSaved JSON report to {args.json_out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
