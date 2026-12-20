"""OOD stress-test benchmark for Rune Casting v2.5.

Generates 140 deterministic synthetic OOD strokes (70 near-OOD + 70 far-OOD)
and evaluates FP32, FP16, $P prefilter hybrids, Energy, and RMDS against the
real test split (60 valid + 5 real invalid) with calibration fit strictly on
the development split.
"""

from __future__ import annotations

import argparse
import json
import math
import sys
from pathlib import Path
from typing import Sequence

import numpy as np

RUNE_LAB_DIR = Path(__file__).resolve().parent
if str(RUNE_LAB_DIR) not in sys.path:
    sys.path.insert(0, str(RUNE_LAB_DIR))

import benchmark_v2 as b2  # noqa: E402
from runes import RUNES, is_too_short, polyline, stroke_metrics  # noqa: E402

DEFAULT_SEED = 20261220
DP_PREFILTER_THRESHOLD = 0.135
NEAR_OOD_COUNT = 70
FAR_OOD_COUNT = 70
RESAMPLED_POINTS = 65


def _fit_to_canvas(points: np.ndarray, rng: np.random.Generator, target_span: tuple[float, float] = (0.50, 0.78)) -> np.ndarray:
    """Scale, center with slight jitter, and strictly clamp coordinates into [0, 1]."""
    arr = np.asarray(points, dtype=np.float64)
    lo = arr.min(axis=0)
    hi = arr.max(axis=0)
    span = float(np.max(hi - lo))
    if not math.isfinite(span) or span <= 1e-6:
        raise ValueError("Cannot fit degenerate stroke to canvas.")
    desired = float(rng.uniform(target_span[0], target_span[1]))
    centered = (arr - (lo + hi) * 0.5) * (desired / span)
    half_ext = np.max(np.abs(centered), axis=0)
    slack_x = max(0.0, 0.48 - float(half_ext[0]))
    slack_y = max(0.0, 0.48 - float(half_ext[1]))
    shift = np.array([
        0.5 + float(rng.uniform(-slack_x, slack_x)) * 0.6,
        0.5 + float(rng.uniform(-slack_y, slack_y)) * 0.6,
    ])
    return np.clip(centered + shift, 0.0, 1.0)


def _rotate_points(points: np.ndarray, angle_rad: float) -> np.ndarray:
    c, s = math.cos(angle_rad), math.sin(angle_rad)
    rot = np.array([[c, -s], [s, c]], dtype=np.float64)
    center = (points.min(axis=0) + points.max(axis=0)) * 0.5
    return (points - center) @ rot.T + center


def _smooth_wobble(points: np.ndarray, rng: np.random.Generator, amp_range: tuple[float, float]) -> np.ndarray:
    t = np.linspace(0.0, 1.0, len(points))
    out = points.copy()
    for axis in range(2):
        amp = float(rng.uniform(amp_range[0], amp_range[1]))
        phase = float(rng.uniform(0.0, 2.0 * math.pi))
        freq = float(rng.uniform(1.5, 3.5))
        out[:, axis] += amp * np.sin(2.0 * math.pi * freq * t + phase)
    return out


def _ensure_valid_stroke(builder, rng: np.random.Generator, max_tries: int = 32) -> np.ndarray:
    for _ in range(max_tries):
        pts = np.clip(np.asarray(builder(rng), dtype=np.float64), 0.0, 1.0)
        if pts.ndim == 2 and pts.shape[1] == 2 and np.isfinite(pts).all():
            if not is_too_short(stroke_metrics(pts)):
                return pts
    raise RuntimeError("Failed to generate a valid non-short synthetic OOD stroke.")


def _make_truncated_canonical(base_pts: np.ndarray, rng: np.random.Generator) -> np.ndarray:
    diffs = np.linalg.norm(np.diff(base_pts, axis=0), axis=1)
    cum = np.r_[0.0, np.cumsum(diffs)]
    total = float(cum[-1])
    frac = float(rng.uniform(0.45, 0.65))
    keep_len = total * frac
    mode = int(rng.integers(0, 3))
    if mode == 0:
        start_d = 0.0
    elif mode == 1:
        start_d = (total - keep_len) * 0.5
    else:
        start_d = total - keep_len
    end_d = start_d + keep_len
    sample_d = np.linspace(start_d, end_d, RESAMPLED_POINTS)
    xs = np.interp(sample_d, cum, base_pts[:, 0])
    ys = np.interp(sample_d, cum, base_pts[:, 1])
    seg = np.column_stack([xs, ys])
    seg = _rotate_points(seg, math.radians(float(rng.uniform(-12.0, 12.0))))
    seg = _smooth_wobble(seg, rng, (0.005, 0.02))
    return _fit_to_canvas(seg, rng, (0.38, 0.72))


def _make_non_vocab_polygon(kind: str, rng: np.random.Generator) -> np.ndarray:
    angle0 = float(rng.uniform(0.0, 2.0 * math.pi))
    if kind == "pentagon":
        angles = np.linspace(0.0, 2.0 * math.pi, 6) + angle0
        verts = np.column_stack([np.cos(angles), np.sin(angles)])
    elif kind == "hexagon":
        angles = np.linspace(0.0, 2.0 * math.pi, 7) + angle0
        verts = np.column_stack([np.cos(angles), np.sin(angles)])
    elif kind == "star":
        angles = np.linspace(0.0, 2.0 * math.pi, 11) + angle0
        radii = np.array([1.0 if i % 2 == 0 else float(rng.uniform(0.36, 0.48)) for i in range(11)])
        verts = np.column_stack([radii * np.cos(angles), radii * np.sin(angles)])
    elif kind == "open_box":
        raw = np.array([[0.0, 0.0], [0.0, 1.0], [1.0, 1.0], [1.0, 0.0]], dtype=np.float64)
        raw = _rotate_points(raw, math.radians(float(rng.uniform(-35.0, 35.0))))
        gap = float(rng.uniform(0.18, 0.35))
        verts = np.vstack([raw, raw[-1] + np.array([-gap, 0.0]) * 0.5])
    else:
        raise ValueError(f"Unknown polygon kind: {kind}")

    aspect = np.array([float(rng.uniform(0.75, 1.35)), float(rng.uniform(0.75, 1.35))])
    verts = verts * aspect
    pts = polyline(verts, count=RESAMPLED_POINTS)
    pts = _smooth_wobble(pts, rng, (0.008, 0.025))
    return _fit_to_canvas(pts, rng)


def _make_sheared_stretched(base_pts: np.ndarray, rng: np.random.Generator) -> np.ndarray:
    center = (base_pts.min(axis=0) + base_pts.max(axis=0)) * 0.5
    pts = base_pts - center
    shear_x = float(rng.choice([-1.0, 1.0]) * rng.uniform(0.45, 0.90))
    shear_y = float(rng.uniform(-0.35, 0.35))
    sx = float(rng.uniform(0.55, 1.80))
    sy = float(rng.uniform(0.55, 1.80))
    transform = np.array([[sx, shear_x], [shear_y, sy]], dtype=np.float64)
    pts = pts @ transform.T
    pts = _rotate_points(pts, math.radians(float(rng.uniform(18.0, 48.0) * rng.choice([-1.0, 1.0]))))
    pts = _smooth_wobble(pts, rng, (0.01, 0.028))
    return _fit_to_canvas(pts, rng)


def _make_scribble(rng: np.random.Generator) -> np.ndarray:
    turns = int(rng.integers(8, 15))
    verts = np.column_stack([rng.uniform(0.08, 0.92, turns), rng.uniform(0.08, 0.92, turns)])
    pts = polyline(verts, count=RESAMPLED_POINTS + 16)
    pts = _smooth_wobble(pts, rng, (0.012, 0.035))
    return _fit_to_canvas(pts, rng, (0.62, 0.86))


def _make_zigzag(rng: np.random.Generator) -> np.ndarray:
    spikes = int(rng.integers(7, 13))
    xs = np.linspace(0.0, 1.0, spikes)
    ys = np.array([float(rng.uniform(0.32, 0.52)) * (1.0 if i % 2 == 0 else -1.0) for i in range(spikes)])
    verts = np.column_stack([xs, ys])
    verts[:, 0] += rng.uniform(-0.04, 0.04, spikes)
    verts = _rotate_points(verts, float(rng.uniform(0.0, math.pi)))
    pts = polyline(verts, count=RESAMPLED_POINTS + 16)
    return _fit_to_canvas(pts, rng, (0.62, 0.86))


def _make_composite(rng: np.random.Generator) -> np.ndarray:
    idx_a, idx_b = rng.choice(len(RUNES), size=2, replace=False)
    a = RUNES[int(idx_a)].points.copy()
    b = RUNES[int(idx_b)].points.copy()
    b = _rotate_points(b, math.radians(float(rng.uniform(-65.0, 65.0))))
    b = (b - 0.5) * float(rng.uniform(0.70, 1.10)) + 0.5 + rng.uniform(-0.14, 0.14, 2)
    merged = np.vstack([a[::2], b[::2]])
    pts = polyline(merged, count=RESAMPLED_POINTS + 24)
    return _fit_to_canvas(pts, rng, (0.60, 0.84))


def _make_chaotic_loop(rng: np.random.Generator) -> np.ndarray:
    t = np.linspace(0.0, 1.0, RESAMPLED_POINTS + 32)
    fx = float(rng.integers(2, 6))
    fy = float(rng.integers(3, 7))
    ph = float(rng.uniform(0.0, 2.0 * math.pi))
    turns = float(rng.uniform(2.5, 4.5))
    r_mod = 0.5 + 0.35 * np.sin(2.0 * math.pi * float(rng.uniform(2.0, 5.0)) * t + ph)
    x = r_mod * np.cos(2.0 * math.pi * fx * t) + 0.25 * np.sin(2.0 * math.pi * turns * t + ph)
    y = r_mod * np.sin(2.0 * math.pi * fy * t + ph * 0.5) + 0.25 * np.cos(2.0 * math.pi * (turns + 1.0) * t)
    pts = np.column_stack([x, y])
    return _fit_to_canvas(pts, rng, (0.62, 0.86))


def generate_ood_strokes(seed: int = DEFAULT_SEED) -> list[dict]:
    """Generate exactly 70 near-OOD + 70 far-OOD deterministic strokes in [0, 1]."""
    rng = np.random.default_rng(seed)
    samples: list[dict] = []

    # Near-OOD (70): 24 truncated + 24 non-vocab polygons + 22 sheared/stretched.
    for i in range(24):
        base = RUNES[i % len(RUNES)].points
        pts = _ensure_valid_stroke(lambda r, b=base: _make_truncated_canonical(b, r), rng)
        samples.append({
            "id": f"near_trunc_{i:02d}",
            "expected": "invalid",
            "group": "near_ood",
            "subtype": "truncated",
            "points": pts.tolist(),
        })

    poly_kinds = ("pentagon", "hexagon", "star", "open_box")
    for i in range(24):
        kind = poly_kinds[i % len(poly_kinds)]
        pts = _ensure_valid_stroke(lambda r, k=kind: _make_non_vocab_polygon(k, r), rng)
        samples.append({
            "id": f"near_poly_{kind}_{i:02d}",
            "expected": "invalid",
            "group": "near_ood",
            "subtype": f"polygon_{kind}",
            "points": pts.tolist(),
        })

    for i in range(22):
        base = RUNES[i % len(RUNES)].points
        pts = _ensure_valid_stroke(lambda r, b=base: _make_sheared_stretched(b, r), rng)
        samples.append({
            "id": f"near_shear_{i:02d}",
            "expected": "invalid",
            "group": "near_ood",
            "subtype": "sheared_stretched",
            "points": pts.tolist(),
        })

    # Far-OOD (70): 18 scribbles + 18 zigzags + 18 2-glyph composites + 16 chaotic loops.
    far_specs = (
        ("scribble", 18, _make_scribble),
        ("zigzag", 18, _make_zigzag),
        ("composite", 18, _make_composite),
        ("chaotic_loop", 16, _make_chaotic_loop),
    )
    for subtype, count, builder in far_specs:
        for i in range(count):
            pts = _ensure_valid_stroke(builder, rng)
            samples.append({
                "id": f"far_{subtype}_{i:02d}",
                "expected": "invalid",
                "group": "far_ood",
                "subtype": subtype,
                "points": pts.tolist(),
            })

    return samples


def compute_openood_roc_metrics(id_conf: Sequence[float], ood_conf: Sequence[float]) -> dict[str, float]:
    """Compute AUROC, EER, and FAR@95TPR using OpenOOD's -conf ROC convention (OOD=positive).

    Labels: y=1 for OOD (anomaly score s = -conf), y=0 for ID.
    `far_at_95_tpr` reports OOD false-accept rate at the highest confidence
    threshold keeping >=95% valid ID acceptance (`1 - fpr_ood >= 0.95`).
    `fpr_at_95_ood_tpr` is also returned for OpenOOD FPR95 comparison.
    """
    id_arr = np.asarray(id_conf, dtype=np.float64)
    ood_arr = np.asarray(ood_conf, dtype=np.float64)
    if id_arr.ndim != 1 or ood_arr.ndim != 1 or id_arr.size == 0 or ood_arr.size == 0:
        raise ValueError("id_conf and ood_conf must be non-empty 1D arrays.")
    if not (np.isfinite(id_arr).all() and np.isfinite(ood_arr).all()):
        raise ValueError("id_conf and ood_conf must contain only finite values.")

    scores = np.concatenate([-id_arr, -ood_arr])
    labels = np.concatenate([np.zeros(id_arr.size, dtype=np.int64), np.ones(ood_arr.size, dtype=np.int64)])
    order = np.argsort(-scores, kind="mergesort")
    sorted_scores = scores[order]
    sorted_labels = labels[order]

    distinct_end = np.r_[np.where(np.diff(sorted_scores) != 0)[0], sorted_scores.size - 1]
    tp = np.cumsum(sorted_labels)[distinct_end]
    fp = (distinct_end + 1) - tp

    tpr = np.r_[0.0, tp / float(ood_arr.size)]
    fpr = np.r_[0.0, fp / float(id_arr.size)]
    auroc = float(np.sum((fpr[1:] - fpr[:-1]) * (tpr[1:] + tpr[:-1]) * 0.5))

    # EER where FPR == FNR (= 1 - TPR) on the OOD=positive ROC curve.
    diff = fpr - (1.0 - tpr)
    zero_hits = np.where(diff == 0.0)[0]
    if zero_hits.size > 0:
        eer = float(fpr[zero_hits[0]])
    else:
        cross = np.where(diff > 0.0)[0][0]
        prev = cross - 1
        d0, d1 = diff[prev], diff[cross]
        alpha = float(-d0 / (d1 - d0)) if d1 != d0 else 0.0
        eer = float(fpr[prev] + alpha * (fpr[cross] - fpr[prev]))

    # FAR@95TPR (ID=accepted recall >= 95%): highest conf threshold with mean(id >= thr) >= 0.95.
    id_sorted = np.sort(id_arr)
    min_accept = math.ceil(0.95 * id_arr.size)
    conf_thr_95 = float(id_sorted[id_arr.size - min_accept])
    far_at_95_tpr = float(np.mean(ood_arr >= conf_thr_95))

    # Standard OpenOOD FPR@95TPR (fraction of ID rejected when >=95% OOD caught).
    ood_idx = np.where(tpr >= 0.95)[0][0]
    fpr_at_95_ood_tpr = float(fpr[ood_idx])

    return {
        "auroc": auroc,
        "eer": eer,
        "far_at_95_tpr": far_at_95_tpr,
        "fpr_at_95_ood_tpr": fpr_at_95_ood_tpr,
    }


def _evaluate_subset(
    id_samples: Sequence[dict],
    id_scores: np.ndarray,
    id_conf: np.ndarray,
    id_extra: np.ndarray | None,
    ood_samples: Sequence[dict],
    ood_scores: np.ndarray,
    ood_conf: np.ndarray,
    ood_extra: np.ndarray | None,
    threshold: float,
    margin: float,
) -> dict[str, float]:
    combined_samples = list(id_samples) + list(ood_samples)
    combined_scores = np.concatenate([id_scores, ood_scores], axis=0)
    combined_extra = None
    if id_extra is not None and ood_extra is not None:
        combined_extra = np.concatenate([id_extra, ood_extra], axis=0)
    op = b2.evaluate_predictions(combined_samples, combined_scores, threshold, margin, combined_extra)
    roc = compute_openood_roc_metrics(id_conf, ood_conf)
    return {
        "auroc": roc["auroc"],
        "eer": roc["eer"],
        "far_at_95_tpr": roc["far_at_95_tpr"],
        "fpr_at_95_ood_tpr": roc["fpr_at_95_ood_tpr"],
        "recall": op["accepted_recall"],
        "far": op["invalid_far"],
        "top1_accuracy": op["top1_accuracy"],
        "ood_count": len(ood_samples),
    }


def _render_group(samples: Sequence[dict]) -> tuple[list[dict], list[np.ndarray]]:
    kept_samples: list[dict] = []
    kept_tensors: list[np.ndarray] = []
    for row in samples:
        tensor = b2.render_tensor(row["points"])
        if tensor is not None:
            kept_samples.append(row)
            kept_tensors.append(tensor)
    return kept_samples, kept_tensors


def _print_markdown_table(report: dict) -> None:
    groups = ("real_invalid", "near_ood", "far_ood", "all_ood")
    labels = {
        "real_invalid": "Real Inv (5)",
        "near_ood": "Near-OOD (70)",
        "far_ood": "Far-OOD (70)",
        "all_ood": "All OOD (145)",
    }
    print("| Method | Subset | AUROC | EER | FAR@95TPR | Recall | FAR |")
    print("|---|---|---:|---:|---:|---:|---:|")
    for row in report["methods"]:
        for key in groups:
            m = row["subsets"][key]
            print(
                f"| {row['name']} | {labels[key]} | {m['auroc']:.4f} | {m['eer']:.4f} | "
                f"{m['far_at_95_tpr']:.1%} | {m['recall']:.1%} | {m['far']:.1%} |"
            )


def run_stress_benchmark(args: argparse.Namespace) -> dict:
    refs = b2.load_lsru_references(args.refs)
    dev_raw, test_raw = b2.load_dataset(args.samples, args.split)
    dev_samples, dev_tensors = _render_group(dev_raw)
    test_samples, test_tensors = _render_group(test_raw)

    id_indices = [i for i, s in enumerate(test_samples) if s["expected"] != "invalid"]
    real_inv_indices = [i for i, s in enumerate(test_samples) if s["expected"] == "invalid"]
    id_samples = [test_samples[i] for i in id_indices]
    real_inv_samples = [test_samples[i] for i in real_inv_indices]

    synth_ood = generate_ood_strokes(args.seed)
    near_raw = [s for s in synth_ood if s["group"] == "near_ood"]
    far_raw = [s for s in synth_ood if s["group"] == "far_ood"]
    near_samples, near_tensors = _render_group(near_raw)
    far_samples, far_tensors = _render_group(far_raw)
    if len(near_samples) != NEAR_OOD_COUNT or len(far_samples) != FAR_OOD_COUNT:
        raise RuntimeError(f"Expected 70 near + 70 far OOD after render, got {len(near_samples)} + {len(far_samples)}.")

    # Build a single tensor batch for test valid/real-invalid, near, and far.
    eval_tensors = test_tensors + near_tensors + far_tensors
    n_test = len(test_tensors)
    n_near = len(near_tensors)

    def split_arrays(arr: np.ndarray):
        test_part = arr[:n_test]
        near_part = arr[n_test:n_test + n_near]
        far_part = arr[n_test + n_near:]
        return test_part[id_indices], test_part[real_inv_indices], near_part, far_part

    fp32_sess = b2._create_ort_session(args.onnx, threads=4)
    dev_emb, _, _ = b2._run_embeddings(fp32_sess, dev_tensors)
    fp32_eval_emb, fp32_p50, fp32_p95 = b2._run_embeddings(fp32_sess, eval_tensors)
    dev_scores = np.stack([b2.class_max_cosines(e, refs) for e in dev_emb], axis=0)
    fp32_scores = np.stack([b2.class_max_cosines(e, refs) for e in fp32_eval_emb], axis=0)
    fp32_conf = fp32_scores.max(axis=1)

    # Export / run FP16 ONNX model via benchmark_v2 helper.
    args.work_dir.mkdir(parents=True, exist_ok=True)
    fp16_res = b2._try_export_fp16(args.onnx, args.work_dir / "ViTTinyRune.fp16.onnx")
    fp16_scores = fp16_conf = None
    if fp16_res["status"] == "ok":
        fp16_sess = b2._create_ort_session(Path(fp16_res["path"]), threads=4)
        fp16_eval_emb, fp16_p50, fp16_p95 = b2._run_embeddings(fp16_sess, eval_tensors)
        fp16_scores = np.stack([b2.class_max_cosines(e, refs) for e in fp16_eval_emb], axis=0)
        fp16_conf = fp16_scores.max(axis=1)
        fp16_res["parity"] = b2._cosine_parity(fp32_eval_emb, fp16_eval_emb)
        fp16_res["p50_ms"] = fp16_p50
        fp16_res["p95_ms"] = fp16_p95

    # $P distances computed with canonical templates from benchmark_v2.
    templates = b2.build_canonical_templates(b2.POINT_COUNT)
    eval_samples = test_samples + near_samples + far_samples
    dp_dists = np.array([b2.dollar_p_predict(s["points"], templates)[1] for s in eval_samples], dtype=np.float64)
    dp_pass = dp_dists <= DP_PREFILTER_THRESHOLD

    # Fit Energy strictly on development split.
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
    eval_energy = np.array([b2.compute_energy(s, best_temp) for s in fp32_scores], dtype=np.float64)
    energy_pass = eval_energy >= best_energy_thr

    # Fit RMDS strictly on valid development embeddings + reference bank embeddings.
    dev_valid_idx = [i for i, s in enumerate(dev_samples) if s["expected"] != "invalid"]
    fit_embs = np.concatenate([dev_emb[dev_valid_idx], refs.reshape(-1, b2.EMBED_DIM)], axis=0)
    fit_labels = [b2.RUNE_INDEX[dev_samples[i]["expected"]] for i in dev_valid_idx]
    for c in range(b2.CLASS_COUNT):
        fit_labels.extend([c] * b2.REFS_PER_CLASS)
    rmds_profile = b2.fit_rmds_profile(fit_embs, fit_labels, shrinkage=0.5)
    dev_rmds = np.array([b2.compute_rmds(e, rmds_profile)[0] for e in dev_emb], dtype=np.float64)
    rmds_thr = b2._tune_gate_on_dev(dev_samples, dev_scores, dev_rmds, b2.FLEXIBLE_THRESHOLD, b2.DEFAULT_MARGIN)
    eval_rmds = np.array([b2.compute_rmds(e, rmds_profile)[0] for e in fp32_eval_emb], dtype=np.float64)
    rmds_pass = eval_rmds >= rmds_thr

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
            "real_invalid": _evaluate_subset(id_samples, id_s, id_c, id_e, real_inv_samples, ri_s, ri_c, ri_e, threshold, b2.DEFAULT_MARGIN),
            "near_ood": _evaluate_subset(id_samples, id_s, id_c, id_e, near_samples, near_s, near_c, near_e, threshold, b2.DEFAULT_MARGIN),
            "far_ood": _evaluate_subset(id_samples, id_s, id_c, id_e, far_samples, far_s, far_c, far_e, threshold, b2.DEFAULT_MARGIN),
            "all_ood": _evaluate_subset(id_samples, id_s, id_c, id_e, all_samples, all_s, all_c, all_e, threshold, b2.DEFAULT_MARGIN),
        }
        return {"name": name, "threshold": threshold, "subsets": subsets}

    # Penalize $P-rejected strokes below [-1, 1] cosine range so ROC reflects hard prefilter ordering.
    fp32_dp_conf = np.where(dp_pass, fp32_conf, fp32_conf - 2.0)

    methods = [
        build_method("FP32 THOÁNG (0.80)", fp32_scores, fp32_conf, b2.FLEXIBLE_THRESHOLD),
        build_method("FP32 CHẶT (0.90)", fp32_scores, fp32_conf, b2.STRICT_THRESHOLD),
    ]
    if fp16_scores is not None and fp16_conf is not None:
        fp16_dp_conf = np.where(dp_pass, fp16_conf, fp16_conf - 2.0)
        methods.append(build_method("FP16 THOÁNG (0.80)", fp16_scores, fp16_conf, b2.FLEXIBLE_THRESHOLD))
    methods.append(build_method(f"$P prefilter (d<={DP_PREFILTER_THRESHOLD:.3f}) + FP32 (0.80)", fp32_scores, fp32_dp_conf, b2.FLEXIBLE_THRESHOLD, dp_pass))
    if fp16_scores is not None and fp16_conf is not None:
        methods.append(build_method(f"$P prefilter (d<={DP_PREFILTER_THRESHOLD:.3f}) + FP16 (0.80)", fp16_scores, fp16_dp_conf, b2.FLEXIBLE_THRESHOLD, dp_pass))
    methods.append(build_method("FP32 + Energy", fp32_scores, eval_energy, b2.FLEXIBLE_THRESHOLD, energy_pass))
    methods.append(build_method("FP32 + RMDS", fp32_scores, eval_rmds, b2.FLEXIBLE_THRESHOLD, rmds_pass))

    return {
        "seed": args.seed,
        "counts": {
            "development": len(dev_samples),
            "test_valid": len(id_samples),
            "real_invalid": len(real_inv_samples),
            "near_ood": len(near_samples),
            "far_ood": len(far_samples),
            "all_ood": len(real_inv_samples) + len(near_samples) + len(far_samples),
        },
        "calibration": {
            "dp_threshold": DP_PREFILTER_THRESHOLD,
            "energy_temperature": best_temp,
            "energy_threshold": best_energy_thr,
            "rmds_shrinkage": 0.5,
            "rmds_threshold": rmds_thr,
        },
        "fp32_latency_ms": {"p50": fp32_p50, "p95": fp32_p95},
        "fp16": fp16_res,
        "methods": methods,
    }


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--onnx", type=Path, default=b2.DEFAULT_ONNX)
    parser.add_argument("--refs", type=Path, default=b2.DEFAULT_REFS)
    parser.add_argument("--samples", type=Path, default=b2.DEFAULT_SAMPLES)
    parser.add_argument("--split", type=Path, default=b2.DEFAULT_SPLIT)
    parser.add_argument("--work-dir", type=Path, default=b2.DEFAULT_WORK_DIR)
    parser.add_argument("--json-out", type=Path, default=None)
    parser.add_argument("--seed", type=int, default=DEFAULT_SEED)
    args = parser.parse_args()

    try:
        report = run_stress_benchmark(args)
    except ModuleNotFoundError as exc:
        print(f"Missing required dependency: {exc}.", file=sys.stderr)
        return 2

    _print_markdown_table(report)
    if args.json_out is not None:
        args.json_out.parent.mkdir(parents=True, exist_ok=True)
        args.json_out.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        print(f"\nSaved JSON report to {args.json_out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
