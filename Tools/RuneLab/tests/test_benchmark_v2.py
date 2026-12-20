from __future__ import annotations

import importlib.util
import struct
import sys
import tempfile
import unittest
from pathlib import Path

import numpy as np

RUNE_LAB_DIR = Path(__file__).resolve().parents[1]
if str(RUNE_LAB_DIR) not in sys.path:
    sys.path.insert(0, str(RUNE_LAB_DIR))

import benchmark_v2 as b2  # noqa: E402
from runes import RUNES, RUNE_BY_ID  # noqa: E402


class DollarPTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.templates = b2.build_canonical_templates()

    def test_single_stroke_matches_all_canonical_runes(self):
        for rune in RUNES:
            pred, dist, margin = b2.dollar_p_predict(rune.points, self.templates)
            self.assertEqual(pred, rune.id)
            self.assertLess(dist, 1e-3)
            self.assertGreater(margin, 0.05)

    def test_orientation_distinction_slash_vs_thrust(self):
        slash_pred, slash_dist, slash_margin = b2.dollar_p_predict(RUNE_BY_ID["slash"].points, self.templates)
        thrust_pred, thrust_dist, thrust_margin = b2.dollar_p_predict(RUNE_BY_ID["thrust"].points, self.templates)
        self.assertEqual(slash_pred, "slash")
        self.assertEqual(thrust_pred, "thrust")
        self.assertLess(slash_dist, 1e-3)
        self.assertLess(thrust_dist, 1e-3)
        self.assertGreater(slash_margin, 0.09)
        self.assertGreater(thrust_margin, 0.09)
        # Reversed horizontal stroke stays slash.
        rev_pred, rev_dist, _ = b2.dollar_p_predict(RUNE_BY_ID["slash"].points[::-1], self.templates)
        self.assertEqual(rev_pred, "slash")
        self.assertLess(rev_dist, 1e-3)

    def test_multi_stroke_matching_wall_and_ward(self):
        wall_strokes = [
            [(0.18, 0.18), (0.82, 0.18)],
            [(0.82, 0.18), (0.82, 0.82)],
            [(0.82, 0.82), (0.18, 0.82)],
            [(0.18, 0.82), (0.18, 0.18)],
        ]
        pred, dist, _ = b2.dollar_p_predict(wall_strokes, self.templates, multistroke=True)
        self.assertEqual(pred, "wall")
        self.assertLess(dist, 0.05)

        ward_strokes = [
            [(0.50, 0.13), (0.87, 0.82)],
            [(0.87, 0.82), (0.13, 0.82)],
            [(0.13, 0.82), (0.50, 0.13)],
        ]
        pred_w, dist_w, _ = b2.dollar_p_predict(ward_strokes, self.templates, multistroke=True)
        self.assertEqual(pred_w, "ward")
        self.assertLess(dist_w, 0.05)


class OpenSetTests(unittest.TestCase):
    def test_energy_separation_and_stability(self):
        sharp = b2.compute_energy([0.95, 0.20, 0.10], 0.1)
        flat = b2.compute_energy([0.35, 0.34, 0.33], 0.1)
        self.assertGreater(sharp, flat)
        huge = b2.compute_energy([1000.0, 999.0], 1.0)
        self.assertTrue(np.isfinite(huge))
        with self.assertRaises(ValueError):
            b2.compute_energy([0.5, 0.5], 0.0)

    def test_rmds_separates_in_distribution_from_ood(self):
        rng = np.random.default_rng(7)
        embeddings = []
        labels = []
        for c in range(b2.CLASS_COUNT):
            center = np.zeros(b2.EMBED_DIM, dtype=np.float32)
            center[c] = 1.0
            for _ in range(15):
                noisy = center + rng.normal(0.0, 0.03, b2.EMBED_DIM).astype(np.float32)
                embeddings.append(noisy / np.linalg.norm(noisy))
                labels.append(c)
        profile = b2.fit_rmds_profile(np.stack(embeddings), labels, shrinkage=0.5)
        in_dist = np.zeros(b2.EMBED_DIM, dtype=np.float32)
        in_dist[4] = 1.0
        ood = np.zeros(b2.EMBED_DIM, dtype=np.float32)
        ood[100] = 1.0
        in_score, in_cls = b2.compute_rmds(in_dist, profile)
        ood_score, _ = b2.compute_rmds(ood, profile)
        self.assertEqual(in_cls, 4)
        self.assertGreater(in_score, ood_score + 1.0)


class ReferenceBankTests(unittest.TestCase):
    def test_lsru_roundtrip_and_validation(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "refs.bytes"
            vectors = np.zeros((b2.CLASS_COUNT, b2.REFS_PER_CLASS, b2.EMBED_DIM), dtype="<f4")
            for c in range(b2.CLASS_COUNT):
                vectors[c, :, c] = 1.0
            path.write_bytes(struct.pack("<4sIIII", b"LSRU", 1, b2.CLASS_COUNT, b2.REFS_PER_CLASS, b2.EMBED_DIM) + vectors.tobytes())
            parsed = b2.load_lsru_references(path)
            self.assertEqual(parsed.shape, (12, 10, 192))
            np.testing.assert_allclose(parsed, vectors)

            path.write_bytes(b"BAD!" + b"\x00" * 32)
            with self.assertRaises(ValueError):
                b2.load_lsru_references(path)

    def test_actual_repo_reference_bank_if_present(self):
        if not b2.DEFAULT_REFS.exists():
            self.skipTest("RuneReferences.bytes not present.")
        refs = b2.load_lsru_references(b2.DEFAULT_REFS)
        self.assertEqual(refs.shape, (12, 10, 192))
        np.testing.assert_allclose(np.linalg.norm(refs, axis=-1), 1.0, atol=5e-3)

    @unittest.skipUnless(importlib.util.find_spec("onnxruntime") is not None, "onnxruntime not installed")
    def test_onnx_fp32_session_smoke(self):
        if not b2.DEFAULT_ONNX.exists():
            self.skipTest("ViTTinyRune.onnx not present.")
        sess = b2._create_ort_session(b2.DEFAULT_ONNX, threads=1)
        self.assertEqual(sess.get_inputs()[0].shape, [1, 3, 224, 224])


if __name__ == "__main__":
    unittest.main()
