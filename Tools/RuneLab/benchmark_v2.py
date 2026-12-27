"""Offline Rune Casting v2 benchmark: quantization, open-set OOD gates, and $P prefilter.

Calibration parameters are fit strictly on the `development` split (195 samples)
and final metrics are evaluated strictly on the `test` split (65 samples).
"""

from __future__ import annotations

import argparse
import json
import math
import struct
import sys
import tempfile
import time
from dataclasses import dataclass
from pathlib import Path
from typing import Sequence

import numpy as np

RUNE_LAB_DIR = Path(__file__).resolve().parent
REPO_ROOT = RUNE_LAB_DIR.parents[1]
if str(RUNE_LAB_DIR) not in sys.path:
    sys.path.insert(0, str(RUNE_LAB_DIR))

from runes import RUNES, is_too_short, rasterize, stroke_metrics  # noqa: E402

RUNE_IDS = tuple(r.id for r in RUNES)
RUNE_INDEX = {rid: idx for idx, rid in enumerate(RUNE_IDS)}
CLASS_COUNT = len(RUNE_IDS)
EMBED_DIM = 192
REFS_PER_CLASS = 10
POINT_COUNT = 32
DEFAULT_MARGIN = 0.05
STRICT_THRESHOLD = 0.90
FLEXIBLE_THRESHOLD = 0.80
IMAGENET_MEAN = np.array([0.485, 0.456, 0.406], dtype=np.float32)[None, :, None, None]
IMAGENET_STD = np.array([0.229, 0.224, 0.225], dtype=np.float32)[None, :, None, None]
FP16_BLOCK_OPS = ["LayerNormalization", "Softmax", "ReduceMean", "MeanVarianceNormalization"]
INT8_QUANT_OPS = ["MatMul", "Gemm", "Conv"]

DEFAULT_ONNX = REPO_ROOT / "Assets" / "Resources" / "RuneCasting" / "ViTTinyRune.onnx"
DEFAULT_REFS = REPO_ROOT / "Assets" / "Resources" / "RuneCasting" / "RuneReferences.bytes"
DEFAULT_SAMPLES = RUNE_LAB_DIR / "data" / "samples.jsonl"
DEFAULT_SPLIT = RUNE_LAB_DIR / "data" / "split.json"
DEFAULT_WORK_DIR = Path(tempfile.gettempdir()) / "ls_rune_v2_models"


def load_lsru_references(path: Path) -> np.ndarray:
    """Parse and strictly validate an LSRU v1 binary reference bank (12x10x192 float32)."""
    data = path.read_bytes()
    if len(data) < 20:
        raise ValueError("LSRU reference file is truncated.")
    magic, version, classes, per_class, dim = struct.unpack_from("<4sIIII", data, 0)
    if magic != b"LSRU" or version != 1:
        raise ValueError(f"Unsupported LSRU header: magic={magic!r}, version={version}")
    if (classes, per_class, dim) != (CLASS_COUNT, REFS_PER_CLASS, EMBED_DIM):
        raise ValueError(f"Unexpected LSRU shape: ({classes}, {per_class}, {dim})")
    expected_bytes = 20 + classes * per_class * dim * 4
    if len(data) != expected_bytes:
        raise ValueError(f"LSRU size mismatch: got {len(data)}, expected {expected_bytes}")
    vectors = np.frombuffer(data, dtype="<f4", offset=20).reshape(classes, per_class, dim).copy()
    if not np.isfinite(vectors).all():
        raise ValueError("LSRU reference bank contains non-finite values.")
    norms = np.linalg.norm(vectors, axis=-1)
    if not np.allclose(norms, 1.0, atol=5e-3):
        raise ValueError("LSRU reference bank contains unnormalized vectors.")
    return vectors


def load_dataset(samples_path: Path, split_path: Path):
    rows = [json.loads(line) for line in samples_path.read_text(encoding="utf-8").splitlines() if line.strip()]
    split = json.loads(split_path.read_text(encoding="utf-8"))
    by_id = {row["id"]: row for row in rows}
    dev_ids = list(split["development"])
    test_ids = list(split["test"])
    if set(dev_ids) & set(test_ids):
        raise ValueError("Data leakage detected: development and test splits overlap.")
    dev = [by_id[sid] for sid in dev_ids]
    test = [by_id[sid] for sid in test_ids]
    return dev, test


def render_tensor(points: Sequence[Sequence[float]]) -> np.ndarray | None:
    arr = np.asarray(points, dtype=np.float64)
    if is_too_short(stroke_metrics(arr)):
        return None
    img = rasterize(arr)
    rgb = np.asarray(img.convert("RGB"), dtype=np.float32)[None, ...]
    chw = rgb.transpose(0, 3, 1, 2) / 255.0
    return np.ascontiguousarray((chw - IMAGENET_MEAN) / IMAGENET_STD, dtype=np.float32)


def normalize_embedding(vec: np.ndarray) -> np.ndarray:
    arr = np.asarray(vec, dtype=np.float32)
    norm = float(np.linalg.norm(arr))
    if not math.isfinite(norm) or norm <= 1e-12:
        raise ValueError("Zero or non-finite embedding vector.")
    return arr / norm


def class_max_cosines(embedding: np.ndarray, refs: np.ndarray) -> np.ndarray:
    """Return 12 max-over-reference cosine scores for one normalized embedding."""
    x = normalize_embedding(embedding)
    # refs shape: (12, 10, 192)
    sims = np.einsum("crd,d->cr", refs, x, optimize=False)
    return np.clip(sims.max(axis=1), -1.0, 1.0)


def compute_energy(class_scores: Sequence[float], temperature: float) -> float:
    """Numerically stable temperature-scaled energy: T * logsumexp(scores / T)."""
    if temperature <= 0.0 or not math.isfinite(temperature):
        raise ValueError("Temperature must be finite and positive.")
    arr = np.asarray(class_scores, dtype=np.float64)
    if arr.ndim != 1 or arr.size == 0 or not np.isfinite(arr).all():
        raise ValueError("class_scores must be a non-empty 1D finite array.")
    scaled = arr / temperature
    peak = float(scaled.max())
    return float(temperature * (peak + math.log(float(np.exp(scaled - peak).sum()))))


@dataclass(frozen=True)
class RmdsProfile:
    class_means: np.ndarray  # (12, 192)
    class_inv_var: np.ndarray  # (12, 192)
    bg_mean: np.ndarray  # (192,)
    bg_inv_var: np.ndarray  # (192,)


def fit_rmds_profile(
    embeddings: np.ndarray,
    labels: Sequence[int],
    shrinkage: float = 0.5,
    eps: float = 1e-5,
) -> RmdsProfile:
    """Fit shrinkage diagonal RMDS parameters on valid dev + reference embeddings only."""
    x = np.asarray(embeddings, dtype=np.float64)
    y = np.asarray(labels, dtype=np.int64)
    if x.ndim != 2 or y.ndim != 1 or x.shape[0] != y.shape[0] or x.shape[0] == 0:
        raise ValueError("Invalid embeddings/labels shape for RMDS fit.")
    if not (0.0 <= shrinkage <= 1.0):
        raise ValueError("shrinkage must be in [0, 1].")
    valid_mask = (y >= 0) & (y < CLASS_COUNT)
    xv = x[valid_mask]
    yv = y[valid_mask]
    if xv.shape[0] < CLASS_COUNT:
        raise ValueError("Not enough valid labeled embeddings to fit RMDS.")

    dim = xv.shape[1]
    bg_mean = xv.mean(axis=0)
    bg_var = xv.var(axis=0)
    global_var = float(bg_var.mean())
    bg_var_shrunk = (1.0 - shrinkage) * bg_var + shrinkage * global_var + eps

    class_means = np.zeros((CLASS_COUNT, dim), dtype=np.float64)
    class_inv_var = np.zeros((CLASS_COUNT, dim), dtype=np.float64)
    for c in range(CLASS_COUNT):
        xc = xv[yv == c]
        if xc.shape[0] == 0:
            raise ValueError(f"Class {c} has no samples in RMDS fit.")
        mu = xc.mean(axis=0)
        var = xc.var(axis=0) if xc.shape[0] > 1 else np.full(dim, global_var, dtype=np.float64)
        var_shrunk = (1.0 - shrinkage) * var + shrinkage * bg_var_shrunk + eps
        class_means[c] = mu
        class_inv_var[c] = 1.0 / var_shrunk

    return RmdsProfile(
        class_means=class_means.astype(np.float32),
        class_inv_var=class_inv_var.astype(np.float32),
        bg_mean=bg_mean.astype(np.float32),
        bg_inv_var=(1.0 / bg_var_shrunk).astype(np.float32),
    )


def compute_rmds(embedding: np.ndarray, profile: RmdsProfile) -> tuple[float, int]:
    """Return (rmds_score, best_class_index) for one embedding."""
    x = np.asarray(embedding, dtype=np.float64)
    if x.ndim != 1 or x.shape[0] != profile.bg_mean.shape[0] or not np.isfinite(x).all():
        raise ValueError("Invalid embedding for RMDS scoring.")
    bg_diff = x - profile.bg_mean.astype(np.float64)
    bg_logp = -0.5 * float((bg_diff * bg_diff * profile.bg_inv_var.astype(np.float64)).sum())
    cls_diff = x[None, :] - profile.class_means.astype(np.float64)
    cls_logp = -0.5 * (cls_diff * cls_diff * profile.class_inv_var.astype(np.float64)).sum(axis=1)
    best_class = int(np.argmax(cls_logp))
    return float(cls_logp[best_class] - bg_logp), best_class


def _resample_segments(strokes: Sequence[np.ndarray], point_count: int = POINT_COUNT) -> np.ndarray:
    """Resample single or multi-stroke paths by within-stroke arc length only."""
    valid = [np.asarray(s, dtype=np.float64) for s in strokes if s is not None and len(s) >= 2]
    if not valid:
        raise ValueError("Need at least one stroke with >= 2 points.")
    total_length = 0.0
    for s in valid:
        if s.ndim != 2 or s.shape[1] != 2 or not np.isfinite(s).all():
            raise ValueError("Stroke coordinates must be finite (N, 2) arrays.")
        total_length += float(np.linalg.norm(np.diff(s, axis=0), axis=1).sum())
    if total_length <= 1e-8:
        raise ValueError("Stroke total length is degenerate.")

    interval = total_length / (point_count - 1)
    out = []
    carried = 0.0
    last_point = valid[-1][-1]
    for s in valid:
        prev = s[0].copy()
        if not out:
            out.append(prev.copy())
        for i in range(1, len(s)):
            curr = s[i]
            seg_len = float(np.linalg.norm(curr - prev))
            if seg_len <= 1e-8:
                continue
            dist = carried + seg_len
            while dist >= interval and len(out) < point_count:
                alpha = (interval - carried) / seg_len
                sample = prev + (curr - prev) * alpha
                out.append(sample.copy())
                prev = sample
                seg_len = float(np.linalg.norm(curr - prev))
                carried = 0.0
                dist = seg_len
                if seg_len <= 1e-8:
                    break
            carried = dist
            prev = curr
            if len(out) >= point_count:
                break
        last_point = s[-1]
        if len(out) >= point_count:
            break
    while len(out) < point_count:
        out.append(last_point.copy())
    return np.asarray(out, dtype=np.float64)


def _aspect_center(points: np.ndarray) -> np.ndarray:
    lo = points.min(axis=0)
    hi = points.max(axis=0)
    span = float(np.max(hi - lo))
    if span <= 1e-6:
        raise ValueError("Point cloud extent is degenerate.")
    scaled = (points - lo) / span
    return scaled - scaled.mean(axis=0)


def normalize_point_cloud(points: Sequence[Sequence[float]], point_count: int = POINT_COUNT) -> np.ndarray:
    """Orientation-preserving $P normalization for a single stroke."""
    return _aspect_center(_resample_segments([np.asarray(points, dtype=np.float64)], point_count))


def normalize_multistroke_cloud(strokes: Sequence[Sequence[Sequence[float]]], point_count: int = POINT_COUNT) -> np.ndarray:
    """Orientation-preserving $P normalization for multi-stroke shapes."""
    return _aspect_center(_resample_segments([np.asarray(s, dtype=np.float64) for s in strokes], point_count))


def cloud_distance(pts1: np.ndarray, pts2: np.ndarray, start: int) -> float:
    n = len(pts1)
    matched = np.zeros(n, dtype=bool)
    total = 0.0
    weight_sum = 0.0
    for k in range(n):
        i = (start + k) % n
        diff = pts2 - pts1[i]
        dists_sq = (diff[:, 0] * diff[:, 0]) + (diff[:, 1] * diff[:, 1])
        dists_sq[matched] = np.inf
        best_j = int(np.argmin(dists_sq))
        matched[best_j] = True
        weight = 1.0 - (k / n)
        total += weight * math.sqrt(float(dists_sq[best_j]))
        weight_sum += weight
    return total / weight_sum


def greedy_cloud_match(a: np.ndarray, b: np.ndarray) -> float:
    n = len(a)
    step = max(1, int(math.floor(n ** 0.5)))
    best = math.inf
    for start in range(0, n, step):
        best = min(best, cloud_distance(a, b, start), cloud_distance(b, a, start))
    return best


def build_canonical_templates(point_count: int = POINT_COUNT) -> dict[str, np.ndarray]:
    return {rune.id: normalize_point_cloud(rune.points, point_count) for rune in RUNES}


def dollar_p_predict(
    points_or_strokes,
    templates: dict[str, np.ndarray],
    multistroke: bool = False,
) -> tuple[str, float, float]:
    cloud = normalize_multistroke_cloud(points_or_strokes) if multistroke else normalize_point_cloud(points_or_strokes)
    ranked = sorted((greedy_cloud_match(cloud, tpl), rid) for rid, tpl in templates.items())
    best_dist, best_id = ranked[0]
    second_dist = ranked[1][0] if len(ranked) > 1 else math.inf
    return best_id, float(best_dist), float(second_dist - best_dist)


def evaluate_predictions(samples: Sequence[dict], scores_list: Sequence[np.ndarray], threshold: float, margin: float, extra_accept: Sequence[bool] | None = None) -> dict:
    valid = invalid = top1 = accepted_correct = wrong_accept = false_accept = 0
    for idx, (sample, scores) in enumerate(zip(samples, scores_list)):
        order = np.argsort(-scores)
        best_idx = int(order[0])
        best_score = float(scores[best_idx])
        gap = float(best_score - scores[int(order[1])])
        pred_id = RUNE_IDS[best_idx]
        ok = best_score >= threshold and gap >= margin
        if extra_accept is not None:
            ok = ok and bool(extra_accept[idx])
        if sample["expected"] == "invalid":
            invalid += 1
            if ok:
                false_accept += 1
        else:
            valid += 1
            if pred_id == sample["expected"]:
                top1 += 1
            if ok:
                if pred_id == sample["expected"]:
                    accepted_correct += 1
                else:
                    wrong_accept += 1
    return {
        "valid": valid,
        "invalid": invalid,
        "top1_accuracy": top1 / valid if valid else 0.0,
        "accepted_recall": accepted_correct / valid if valid else 0.0,
        "wrong_accept_rate": wrong_accept / valid if valid else 0.0,
        "invalid_far": false_accept / invalid if invalid else 0.0,
    }


def _create_ort_session(onnx_path: Path, threads: int = 4):
    import onnxruntime as ort

    opts = ort.SessionOptions()
    opts.intra_op_num_threads = threads
    return ort.InferenceSession(str(onnx_path), sess_options=opts, providers=["CPUExecutionProvider"])


def _run_embeddings(session, tensors: Sequence[np.ndarray]) -> tuple[np.ndarray, float, float]:
    input_name = session.get_inputs()[0].name
    output_name = session.get_outputs()[0].name
    # Warm-up run excluded from timing.
    session.run([output_name], {input_name: tensors[0]})
    embeds = []
    times_ms = []
    for x in tensors:
        t0 = time.perf_counter()
        out = session.run([output_name], {input_name: x})[0][0]
        times_ms.append((time.perf_counter() - t0) * 1000.0)
        embeds.append(normalize_embedding(out))
    return (
        np.stack(embeds, axis=0),
        float(np.percentile(times_ms, 50)),
        float(np.percentile(times_ms, 95)),
    )


def _cosine_parity(ref_embeds: np.ndarray, test_embeds: np.ndarray) -> dict:
    cos = np.sum(ref_embeds * test_embeds, axis=1)
    return {"min_cosine": float(cos.min()), "mean_cosine": float(cos.mean())}


def _try_export_fp16(fp32_path: Path, out_path: Path) -> dict:
    try:
        import onnx
        from onnxconverter_common import float16

        model = onnx.load(str(fp32_path))
        model_fp16 = float16.convert_float_to_float16(
            model,
            keep_io_types=True,
            op_block_list=FP16_BLOCK_OPS,
        )
        onnx.save(model_fp16, str(out_path))
        return {"status": "ok", "path": str(out_path), "size_mb": out_path.stat().st_size / (1024.0 * 1024.0)}
    except Exception as exc:
        return {"status": "failed", "reason": f"{type(exc).__name__}: {exc}"}


def _try_export_int8_qdq(fp32_path: Path, out_path: Path, dev_tensors: Sequence[np.ndarray]) -> dict:
    try:
        from onnxruntime.quantization import CalibrationDataReader, QuantFormat, QuantType, quantize_static

        tmp_sess = _create_ort_session(fp32_path, threads=1)
        input_name = tmp_sess.get_inputs()[0].name

        class DevCalibrationReader(CalibrationDataReader):
            def __init__(self, items):
                self._iter = iter(items)

            def get_next(self):
                item = next(self._iter, None)
                return {input_name: item} if item is not None else None

        quantize_static(
            model_input=str(fp32_path),
            model_output=str(out_path),
            calibration_data_reader=DevCalibrationReader(dev_tensors),
            quant_format=QuantFormat.QDQ,
            op_types_to_quantize=INT8_QUANT_OPS,
            activation_type=QuantType.QUInt8,
            weight_type=QuantType.QInt8,
        )
        return {"status": "ok", "path": str(out_path), "size_mb": out_path.stat().st_size / (1024.0 * 1024.0)}
    except Exception as exc:
        return {"status": "failed", "reason": f"{type(exc).__name__}: {exc}"}


def _tune_gate_on_dev(dev_samples: Sequence[dict], dev_scores: np.ndarray, dev_metric: np.ndarray, threshold: float, margin: float) -> float:
    """Select the highest threshold preserving >=90% of baseline dev valid recalls while minimizing dev FAR."""
    base = evaluate_predictions(dev_samples, dev_scores, threshold, margin)
    min_recall = max(0.0, base["accepted_recall"] - 0.05)
    valid_vals = np.array([v for s, v in zip(dev_samples, dev_metric) if s["expected"] != "invalid"])
    candidates = np.unique(np.quantile(valid_vals, np.linspace(0.0, 0.50, 51)))
    best_thr = float(candidates[0])
    best_key = (-1.0, -1.0)
    for thr in candidates:
        gate = dev_metric >= thr
        metrics = evaluate_predictions(dev_samples, dev_scores, threshold, margin, gate)
        # Prefer lowest FAR while keeping recall within 5pp of baseline.
        feasible = 1.0 if metrics["accepted_recall"] >= min_recall else 0.0
        key = (feasible, -metrics["invalid_far"] * 10.0 + metrics["accepted_recall"])
        if key > best_key:
            best_key = key
            best_thr = float(thr)
    return best_thr


def _print_markdown_table(report: dict) -> None:
    print("| Variant | Size (MB) | Min/Mean Cos | p50/p95 (ms) | Top-1 | Recall | FAR |")
    print("|---|---:|---:|---:|---:|---:|---:|")
    for row in report["summary_rows"]:
        size = f"{row['size_mb']:.2f}" if "size_mb" in row else "-"
        cos = f"{row['min_cosine']:.5f}/{row['mean_cosine']:.5f}" if "min_cosine" in row else "-"
        lat = f"{row['p50_ms']:.1f}/{row['p95_ms']:.1f}" if "p50_ms" in row else "-"
        print(
            f"| {row['name']} | {size} | {cos} | {lat} | "
            f"{row['top1_accuracy']:.1%} | {row['accepted_recall']:.1%} | {row['invalid_far']:.1%} |"
        )


def run_benchmark(args: argparse.Namespace) -> dict:
    refs = load_lsru_references(args.refs)
    dev_raw, test_raw = load_dataset(args.samples, args.split)
    dev_samples, dev_tensors = [], []
    for row in dev_raw:
        t = render_tensor(row["points"])
        if t is not None:
            dev_samples.append(row)
            dev_tensors.append(t)
    test_samples, test_tensors = [], []
    for row in test_raw:
        t = render_tensor(row["points"])
        if t is not None:
            test_samples.append(row)
            test_tensors.append(t)

    fp32_sess = _create_ort_session(args.onnx, threads=4)
    dev_emb, _, _ = _run_embeddings(fp32_sess, dev_tensors)
    test_emb, p50_ms, p95_ms = _run_embeddings(fp32_sess, test_tensors)
    fp32_size_mb = args.onnx.stat().st_size / (1024.0 * 1024.0)

    dev_scores = np.stack([class_max_cosines(e, refs) for e in dev_emb], axis=0)
    test_scores = np.stack([class_max_cosines(e, refs) for e in test_emb], axis=0)

    summary_rows = []
    fp32_flex = evaluate_predictions(test_samples, test_scores, FLEXIBLE_THRESHOLD, DEFAULT_MARGIN)
    fp32_strict = evaluate_predictions(test_samples, test_scores, STRICT_THRESHOLD, DEFAULT_MARGIN)
    summary_rows.append({"name": "FP32 THOÁNG (0.80)", "size_mb": fp32_size_mb, "min_cosine": 1.0, "mean_cosine": 1.0, "p50_ms": p50_ms, "p95_ms": p95_ms, **fp32_flex})
    summary_rows.append({"name": "FP32 CHẶT (0.90)", "size_mb": fp32_size_mb, "min_cosine": 1.0, "mean_cosine": 1.0, "p50_ms": p50_ms, "p95_ms": p95_ms, **fp32_strict})

    quant_report = {}
    if not args.skip_quant:
        args.work_dir.mkdir(parents=True, exist_ok=True)
        for label, fn in (
            ("fp16", lambda: _try_export_fp16(args.onnx, args.work_dir / "ViTTinyRune.fp16.onnx")),
            ("int8_qdq", lambda: _try_export_int8_qdq(args.onnx, args.work_dir / "ViTTinyRune.int8.qdq.onnx", dev_tensors)),
        ):
            res = fn()
            if res["status"] == "ok":
                sess = _create_ort_session(Path(res["path"]), threads=4)
                q_emb, q_p50, q_p95 = _run_embeddings(sess, test_tensors)
                parity = _cosine_parity(test_emb, q_emb)
                q_scores = np.stack([class_max_cosines(e, refs) for e in q_emb], axis=0)
                q_flex = evaluate_predictions(test_samples, q_scores, FLEXIBLE_THRESHOLD, DEFAULT_MARGIN)
                res.update({"parity": parity, "p50_ms": q_p50, "p95_ms": q_p95, "test_flexible": q_flex})
                summary_rows.append({"name": f"{label.upper()} THOÁNG (0.80)", "size_mb": res["size_mb"], **parity, "p50_ms": q_p50, "p95_ms": q_p95, **q_flex})
            quant_report[label] = res

    # Open-Set OOD gates tuned on development split only.
    best_temp = 0.05
    best_energy_score = (-1.0, -1.0)
    best_energy_thr = 0.0
    for temp in (0.02, 0.05, 0.1, 0.2, 0.5):
        dev_e = np.array([compute_energy(s, temp) for s in dev_scores])
        thr = _tune_gate_on_dev(dev_samples, dev_scores, dev_e, FLEXIBLE_THRESHOLD, DEFAULT_MARGIN)
        m = evaluate_predictions(dev_samples, dev_scores, FLEXIBLE_THRESHOLD, DEFAULT_MARGIN, dev_e >= thr)
        key = (-m["invalid_far"], m["accepted_recall"])
        if key > best_energy_score:
            best_energy_score = key
            best_temp = temp
            best_energy_thr = thr
    test_energy = np.array([compute_energy(s, best_temp) for s in test_scores])
    energy_test = evaluate_predictions(test_samples, test_scores, FLEXIBLE_THRESHOLD, DEFAULT_MARGIN, test_energy >= best_energy_thr)
    summary_rows.append({"name": f"FP32 + Energy (T={best_temp})", **energy_test})

    # Fit RMDS on valid dev embeddings + reference bank embeddings.
    dev_valid_idx = [i for i, s in enumerate(dev_samples) if s["expected"] != "invalid"]
    fit_embs = np.concatenate([dev_emb[dev_valid_idx], refs.reshape(-1, EMBED_DIM)], axis=0)
    fit_labels = [RUNE_INDEX[dev_samples[i]["expected"]] for i in dev_valid_idx]
    for c in range(CLASS_COUNT):
        fit_labels.extend([c] * REFS_PER_CLASS)
    profile = fit_rmds_profile(fit_embs, fit_labels, shrinkage=0.5)
    dev_rmds = np.array([compute_rmds(e, profile)[0] for e in dev_emb])
    rmds_thr = _tune_gate_on_dev(dev_samples, dev_scores, dev_rmds, FLEXIBLE_THRESHOLD, DEFAULT_MARGIN)
    test_rmds = np.array([compute_rmds(e, profile)[0] for e in test_emb])
    rmds_test = evaluate_predictions(test_samples, test_scores, FLEXIBLE_THRESHOLD, DEFAULT_MARGIN, test_rmds >= rmds_thr)
    summary_rows.append({"name": "FP32 + RMDS", **rmds_test})

    # $P 32-point recognizer standalone & hybrid pre-filter before ViT.
    templates = build_canonical_templates(POINT_COUNT)
    dev_dp = [dollar_p_predict(s["points"], templates) for s in dev_samples]
    test_dp = [dollar_p_predict(s["points"], templates) for s in test_samples]
    dp_dist_dev = np.array([r[1] for r in dev_dp])
    dp_dist_test = np.array([r[1] for r in test_dp])
    # Tune max cloud distance on dev so >=95% of valid dev strokes pass.
    valid_dev_dists = np.array([d for s, d in zip(dev_samples, dp_dist_dev) if s["expected"] != "invalid"])
    dp_thr = float(np.quantile(valid_dev_dists, 0.95))

    dp_valid = dp_invalid = dp_top1 = dp_ok = dp_far = 0
    for s, (pred, dist, _) in zip(test_samples, test_dp):
        passed = dist <= dp_thr
        if s["expected"] == "invalid":
            dp_invalid += 1
            if passed:
                dp_far += 1
        else:
            dp_valid += 1
            if pred == s["expected"]:
                dp_top1 += 1
                if passed:
                    dp_ok += 1
    dp_standalone = {
        "valid": dp_valid,
        "invalid": dp_invalid,
        "top1_accuracy": dp_top1 / dp_valid if dp_valid else 0.0,
        "accepted_recall": dp_ok / dp_valid if dp_valid else 0.0,
        "wrong_accept_rate": 0.0,
        "invalid_far": dp_far / dp_invalid if dp_invalid else 0.0,
        "max_cloud_distance": dp_thr,
    }
    summary_rows.append({"name": f"$P standalone (d<={dp_thr:.3f})", **dp_standalone})

    hybrid_test = evaluate_predictions(test_samples, test_scores, FLEXIBLE_THRESHOLD, DEFAULT_MARGIN, dp_dist_test <= dp_thr)
    summary_rows.append({"name": "$P prefilter + FP32 (0.80)", **hybrid_test})

    report = {
        "split_sizes": {"development": len(dev_samples), "test": len(test_samples)},
        "fp32": {"size_mb": fp32_size_mb, "p50_ms": p50_ms, "p95_ms": p95_ms, "flexible": fp32_flex, "strict": fp32_strict},
        "quantization": quant_report,
        "energy": {"temperature": best_temp, "threshold": best_energy_thr, "test": energy_test},
        "rmds": {"shrinkage": 0.5, "threshold": rmds_thr, "test": rmds_test},
        "dollar_p": {"threshold": dp_thr, "standalone": dp_standalone, "hybrid_test": hybrid_test},
        "summary_rows": summary_rows,
    }
    return report


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--onnx", type=Path, default=DEFAULT_ONNX)
    parser.add_argument("--refs", type=Path, default=DEFAULT_REFS)
    parser.add_argument("--samples", type=Path, default=DEFAULT_SAMPLES)
    parser.add_argument("--split", type=Path, default=DEFAULT_SPLIT)
    parser.add_argument("--work-dir", type=Path, default=DEFAULT_WORK_DIR)
    parser.add_argument("--json-out", type=Path, default=None)
    parser.add_argument("--skip-quant", action="store_true")
    args = parser.parse_args()

    try:
        report = run_benchmark(args)
    except ModuleNotFoundError as exc:
        print(f"Missing required dependency: {exc}. Install onnxruntime/onnx/onnxconverter-common to run full benchmark.", file=sys.stderr)
        return 2

    _print_markdown_table(report)
    if args.json_out is not None:
        args.json_out.parent.mkdir(parents=True, exist_ok=True)
        args.json_out.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        print(f"\nSaved JSON report to {args.json_out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
