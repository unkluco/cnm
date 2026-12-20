"""One-command FP16 ONNX export & parity checker for Sentis mobile optimization.

Exports ViTTinyRune.fp16.onnx to an external candidate directory (never overwrites
the source FP32 model) and verifies cosine parity >= threshold plus 12/12 top-1 parity.
"""

from __future__ import annotations

import argparse
import json
import sys
import tempfile
from pathlib import Path

import numpy as np

RUNE_LAB_DIR = Path(__file__).resolve().parent
if str(RUNE_LAB_DIR) not in sys.path:
    sys.path.insert(0, str(RUNE_LAB_DIR))

import benchmark_v2 as b2  # noqa: E402
from runes import RUNES  # noqa: E402


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Export and validate ViTTinyRune FP16 ONNX candidate.")
    parser.add_argument("--fp32", type=Path, default=b2.DEFAULT_ONNX, help="Source FP32 ONNX path.")
    parser.add_argument(
        "--out",
        type=Path,
        default=Path(tempfile.gettempdir()) / "ls_fp16_candidate",
        help="Output directory for candidate FP16 model.",
    )
    parser.add_argument("--min-cosine", type=float, default=0.9999, help="Minimum required cosine parity.")
    parser.add_argument("--report-json", type=Path, default=None, help="Optional JSON report output path.")
    return parser.parse_args()


def main() -> int:
    args = parse_args()
    fp32_path = args.fp32.resolve()
    if not fp32_path.is_file():
        print(f"ERROR: Missing source FP32 model: {fp32_path}", file=sys.stderr)
        return 1

    out_dir = args.out.resolve()
    out_dir.mkdir(parents=True, exist_ok=True)
    out_onnx = (out_dir / "ViTTinyRune.fp16.onnx").resolve()
    if out_onnx == fp32_path:
        print("ERROR: Refusing to overwrite source FP32 ONNX file.", file=sys.stderr)
        return 1

    export_res = b2._try_export_fp16(fp32_path, out_onnx)
    if export_res.get("status") != "ok":
        print(f"ERROR: FP16 export failed: {export_res.get('reason')}", file=sys.stderr)
        return 1

    tensors = []
    labels = []
    for idx, rune in enumerate(RUNES):
        tensor = b2.render_tensor(rune.points)
        if tensor is not None:
            tensors.append(tensor)
            labels.append(idx)

    refs = b2.load_lsru_references(b2.DEFAULT_REFS)
    sess_fp32 = b2._create_ort_session(fp32_path, threads=4)
    sess_fp16 = b2._create_ort_session(out_onnx, threads=4)

    emb32, p50_32, p95_32 = b2._run_embeddings(sess_fp32, tensors)
    emb16, p50_16, p95_16 = b2._run_embeddings(sess_fp16, tensors)
    parity = b2._cosine_parity(emb32, emb16)

    hits32 = sum(1 for e, y in zip(emb32, labels) if int(np.argmax(b2.class_max_cosines(e, refs))) == y)
    hits16 = sum(1 for e, y in zip(emb16, labels) if int(np.argmax(b2.class_max_cosines(e, refs))) == y)

    fp32_mb = fp32_path.stat().st_size / (1024.0 * 1024.0)
    fp16_mb = out_onnx.stat().st_size / (1024.0 * 1024.0)
    saved_mb = fp32_mb - fp16_mb
    saved_pct = (saved_mb / fp32_mb * 100.0) if fp32_mb > 0 else 0.0

    passed = (
        parity["min_cosine"] >= args.min_cosine
        and hits32 == len(labels)
        and hits16 == len(labels)
    )

    report = {
        "status": "OK" if passed else "FAILED",
        "fp32Path": str(fp32_path),
        "fp16Path": str(out_onnx),
        "fp32Mb": round(fp32_mb, 3),
        "fp16Mb": round(fp16_mb, 3),
        "savedMb": round(saved_mb, 3),
        "savedPercent": round(saved_pct, 2),
        "minCosine": parity["min_cosine"],
        "meanCosine": parity["mean_cosine"],
        "requiredMinCosine": args.min_cosine,
        "fp32CanonicalTop1": f"{hits32}/{len(labels)}",
        "fp16CanonicalTop1": f"{hits16}/{len(labels)}",
        "fp32P50Ms": round(p50_32, 2),
        "fp32P95Ms": round(p95_32, 2),
        "fp16P50Ms": round(p50_16, 2),
        "fp16P95Ms": round(p95_16, 2),
    }

    print(json.dumps(report, indent=2))
    if args.report_json is not None:
        args.report_json.parent.mkdir(parents=True, exist_ok=True)
        args.report_json.write_text(json.dumps(report, indent=2), encoding="utf-8")

    return 0 if passed else 1


if __name__ == "__main__":
    raise SystemExit(main())
