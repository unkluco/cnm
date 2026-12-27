from __future__ import annotations

import struct
import sys
import unittest
import zlib
from pathlib import Path

import numpy as np

RUNE_LAB_DIR = Path(__file__).resolve().parents[1]
if str(RUNE_LAB_DIR) not in sys.path:
    sys.path.insert(0, str(RUNE_LAB_DIR))

import benchmark_v2 as b2  # noqa: E402
import export_ood_profile as exp  # noqa: E402


def _make_dummy_profile() -> b2.RmdsProfile:
    rng = np.random.default_rng(7)
    class_means = rng.normal(0.0, 0.1, (b2.CLASS_COUNT, b2.EMBED_DIM)).astype(np.float32)
    class_inv_var = rng.uniform(0.5, 5.0, (b2.CLASS_COUNT, b2.EMBED_DIM)).astype(np.float32)
    bg_mean = rng.normal(0.0, 0.05, (b2.EMBED_DIM,)).astype(np.float32)
    bg_inv_var = rng.uniform(0.5, 2.0, (b2.EMBED_DIM,)).astype(np.float32)
    return b2.RmdsProfile(class_means, class_inv_var, bg_mean, bg_inv_var)


class LsooFormatTests(unittest.TestCase):
    def test_header_and_payload_sizes(self):
        self.assertEqual(exp.HEADER_SIZE, 48)
        self.assertEqual(exp.PAYLOAD_BYTES, 19968)
        self.assertEqual(exp.TOTAL_BYTES, 20016)
        self.assertEqual(struct.calcsize("<4sIIIIfffffII"), 48)

    def test_round_trip_pack_unpack(self):
        profile = _make_dummy_profile()
        blob, crc = exp.pack_lsoo_profile(
            profile,
            energy_temperature=0.02,
            min_energy=0.8125,
            min_rmds=12.5,
            max_geometric_distance=0.135,
            shrinkage=0.5,
        )
        self.assertEqual(len(blob), 20016)
        self.assertEqual(blob[:4], b"LSOO")

        parsed = exp.unpack_lsoo_profile(blob)
        self.assertEqual(parsed["format_version"], 1)
        self.assertEqual(parsed["num_classes"], 12)
        self.assertEqual(parsed["embedding_dim"], 192)
        self.assertEqual(parsed["payload_bytes"], 19968)
        self.assertEqual(parsed["crc32"], crc)
        self.assertEqual(parsed["crc32"], zlib.crc32(blob[48:]) & 0xFFFFFFFF)
        self.assertEqual(parsed["reserved"], 0)
        self.assertAlmostEqual(parsed["energy_temperature"], 0.02, places=6)
        self.assertAlmostEqual(parsed["min_energy"], 0.8125, places=6)
        self.assertAlmostEqual(parsed["min_rmds"], 12.5, places=6)
        self.assertAlmostEqual(parsed["max_geometric_distance"], 0.135, places=6)
        self.assertAlmostEqual(parsed["shrinkage"], 0.5, places=6)

        p = parsed["profile"]
        np.testing.assert_array_equal(p.class_means, profile.class_means)
        np.testing.assert_array_equal(p.class_inv_var, profile.class_inv_var)
        np.testing.assert_array_equal(p.bg_mean, profile.bg_mean)
        np.testing.assert_array_equal(p.bg_inv_var, profile.bg_inv_var)

    def test_crc32_tamper_detection(self):
        blob, _ = exp.pack_lsoo_profile(_make_dummy_profile(), 0.05, 0.7, 1.0, 0.14, 0.5)
        tampered = bytearray(blob)
        tampered[100] ^= 0x01
        with self.assertRaisesRegex(ValueError, "CRC-32 mismatch"):
            exp.unpack_lsoo_profile(bytes(tampered))

    def test_rejects_bad_header(self):
        blob, _ = exp.pack_lsoo_profile(_make_dummy_profile(), 0.05, 0.7, 1.0, 0.14, 0.5)
        with self.assertRaises(ValueError):
            exp.unpack_lsoo_profile(b"LSOO")
        bad_magic = b"XXXX" + blob[4:]
        with self.assertRaisesRegex(ValueError, "magic"):
            exp.unpack_lsoo_profile(bad_magic)
        bad_ver = blob[:4] + struct.pack("<I", 2) + blob[8:]
        with self.assertRaisesRegex(ValueError, "version"):
            exp.unpack_lsoo_profile(bad_ver)

    def test_rejects_non_finite_and_negative_inv_var(self):
        p = _make_dummy_profile()
        bad_mean = p.class_means.copy()
        bad_mean[0, 0] = np.nan
        with self.assertRaises(ValueError):
            exp.pack_lsoo_profile(b2.RmdsProfile(bad_mean, p.class_inv_var, p.bg_mean, p.bg_inv_var), 0.05, 0.7, 1.0, 0.14)

        bad_bg = p.bg_mean.copy()
        bad_bg[3] = np.inf
        with self.assertRaises(ValueError):
            exp.pack_lsoo_profile(b2.RmdsProfile(p.class_means, p.class_inv_var, bad_bg, p.bg_inv_var), 0.05, 0.7, 1.0, 0.14)

        bad_var = p.class_inv_var.copy()
        bad_var[2, 5] = -0.1
        with self.assertRaises(ValueError):
            exp.pack_lsoo_profile(b2.RmdsProfile(p.class_means, bad_var, p.bg_mean, p.bg_inv_var), 0.05, 0.7, 1.0, 0.14)

        bad_bg_var = p.bg_inv_var.copy()
        bad_bg_var[0] = -1e-4
        with self.assertRaises(ValueError):
            exp.pack_lsoo_profile(b2.RmdsProfile(p.class_means, p.class_inv_var, p.bg_mean, bad_bg_var), 0.05, 0.7, 1.0, 0.14)

        with self.assertRaises(ValueError):
            exp.pack_lsoo_profile(p, 0.0, 0.7, 1.0, 0.14)
        with self.assertRaises(ValueError):
            exp.pack_lsoo_profile(p, 0.05, float("nan"), 1.0, 0.14)
        with self.assertRaises(ValueError):
            exp.pack_lsoo_profile(p, 0.05, 0.7, 1.0, -0.01)

    def test_generated_profile_asset_integrity(self):
        path = exp.DEFAULT_OUT
        if not path.exists():
            self.skipTest(f"{path} has not been generated yet.")
        data = path.read_bytes()
        self.assertEqual(len(data), 20016)
        parsed = exp.unpack_lsoo_profile(data)
        self.assertGreater(parsed["energy_temperature"], 0.0)
        self.assertGreater(parsed["max_geometric_distance"], 0.0)
        self.assertTrue(0.0 <= parsed["shrinkage"] <= 1.0)
        self.assertTrue(np.isfinite(parsed["profile"].class_means).all())
        self.assertTrue((parsed["profile"].class_inv_var >= 0.0).all())
        self.assertTrue(np.isfinite(parsed["profile"].bg_mean).all())
        self.assertTrue((parsed["profile"].bg_inv_var >= 0.0).all())


if __name__ == "__main__":
    unittest.main()
