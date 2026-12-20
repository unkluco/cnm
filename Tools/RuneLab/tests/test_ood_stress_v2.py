from __future__ import annotations

import py_compile
import sys
import unittest
from pathlib import Path

import numpy as np

RUNE_LAB_DIR = Path(__file__).resolve().parents[1]
if str(RUNE_LAB_DIR) not in sys.path:
    sys.path.insert(0, str(RUNE_LAB_DIR))

import ood_stress_v2 as ood  # noqa: E402
from runes import is_too_short, stroke_metrics  # noqa: E402


class OodStressGenerationTests(unittest.TestCase):
    def test_deterministic_counts_bounds_and_min_length(self):
        first = ood.generate_ood_strokes(20261220)
        second = ood.generate_ood_strokes(20261220)
        other = ood.generate_ood_strokes(123456)

        near = [s for s in first if s["group"] == "near_ood"]
        far = [s for s in first if s["group"] == "far_ood"]
        self.assertEqual(len(first), 140)
        self.assertEqual(len(near), 70)
        self.assertEqual(len(far), 70)
        self.assertEqual(first, second)
        self.assertNotEqual(first[0]["points"], other[0]["points"])

        near_subtypes = {s["subtype"] for s in near}
        far_subtypes = {s["subtype"] for s in far}
        self.assertIn("truncated", near_subtypes)
        self.assertIn("sheared_stretched", near_subtypes)
        self.assertTrue(any(st.startswith("polygon_") for st in near_subtypes))
        self.assertEqual(far_subtypes, {"scribble", "zigzag", "composite", "chaotic_loop"})

        for sample in first:
            self.assertEqual(sample["expected"], "invalid")
            pts = np.asarray(sample["points"], dtype=np.float64)
            self.assertEqual(pts.ndim, 2)
            self.assertEqual(pts.shape[1], 2)
            self.assertTrue(np.isfinite(pts).all(), sample["id"])
            self.assertGreaterEqual(float(pts.min()), 0.0, sample["id"])
            self.assertLessEqual(float(pts.max()), 1.0, sample["id"])
            self.assertFalse(is_too_short(stroke_metrics(pts)), sample["id"])


class OpenOodRocMathTests(unittest.TestCase):
    def test_separable_distributions(self):
        id_conf = np.linspace(0.80, 0.99, 40)
        ood_conf = np.linspace(0.10, 0.50, 40)
        m = ood.compute_openood_roc_metrics(id_conf, ood_conf)
        self.assertAlmostEqual(m["auroc"], 1.0, places=6)
        self.assertAlmostEqual(m["eer"], 0.0, places=6)
        self.assertAlmostEqual(m["far_at_95_tpr"], 0.0, places=6)
        self.assertAlmostEqual(m["fpr_at_95_ood_tpr"], 0.0, places=6)

    def test_inverted_distributions(self):
        id_conf = np.linspace(0.10, 0.40, 20)
        ood_conf = np.linspace(0.70, 0.95, 20)
        m = ood.compute_openood_roc_metrics(id_conf, ood_conf)
        self.assertAlmostEqual(m["auroc"], 0.0, places=6)
        self.assertAlmostEqual(m["eer"], 1.0, places=6)
        self.assertAlmostEqual(m["far_at_95_tpr"], 1.0, places=6)

    def test_identical_and_overlapping_distributions(self):
        vals = np.linspace(0.0, 1.0, 100)
        same = ood.compute_openood_roc_metrics(vals, vals)
        self.assertAlmostEqual(same["auroc"], 0.5, places=6)
        self.assertAlmostEqual(same["eer"], 0.5, delta=0.02)
        self.assertAlmostEqual(same["far_at_95_tpr"], 0.95, delta=0.02)

        rng = np.random.default_rng(99)
        id_conf = rng.normal(0.80, 0.12, 200)
        ood_conf = rng.normal(0.55, 0.15, 200)
        overlap = ood.compute_openood_roc_metrics(id_conf, ood_conf)
        self.assertGreater(overlap["auroc"], 0.80)
        self.assertLess(overlap["auroc"], 0.99)
        self.assertGreater(overlap["eer"], 0.05)
        self.assertLess(overlap["eer"], 0.30)
        self.assertGreaterEqual(overlap["far_at_95_tpr"], 0.0)
        self.assertLessEqual(overlap["far_at_95_tpr"], 1.0)

    def test_invalid_inputs_rejected(self):
        with self.assertRaises(ValueError):
            ood.compute_openood_roc_metrics([], [0.1, 0.2])
        with self.assertRaises(ValueError):
            ood.compute_openood_roc_metrics([0.8, float("nan")], [0.2])
        with self.assertRaises(ValueError):
            ood.compute_openood_roc_metrics([0.8], [float("inf")])


class SyntaxAndImportTests(unittest.TestCase):
    def test_py_compile_ood_stress_v2(self):
        target = RUNE_LAB_DIR / "ood_stress_v2.py"
        compiled = py_compile.compile(str(target), doraise=True)
        self.assertTrue(compiled)


if __name__ == "__main__":
    unittest.main()
