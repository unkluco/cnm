"""One-command stdlib release gate aggregator for Light Souls (Unity + Python).

Modes:
  --dry-summary  Aggregate existing NUnit XML and JSON reports into a JSON/Markdown sign-off certificate.
  --self-test    Run built-in assertions validating NUnit XML parsing and failure exit-code logic.
"""

from __future__ import annotations

import argparse
import json
import sys
import tempfile
import xml.etree.ElementTree as ET
from datetime import datetime, timezone
from pathlib import Path


def parse_nunit_xml(path: Path) -> dict:
    if not path.is_file():
        return {"gate": path.stem, "status": "MISSING", "passed": 0, "failed": 1, "skipped": 0, "total": 0}
    tree = ET.parse(path)
    root = tree.getroot()
    total = int(root.attrib.get("total", "0"))
    passed = int(root.attrib.get("passed", "0"))
    failed = int(root.attrib.get("failed", "0"))
    skipped = int(root.attrib.get("skipped", "0"))
    status = "OK" if (failed == 0 and passed > 0) else "FAILED"
    return {
        "gate": path.stem,
        "source": str(path),
        "status": status,
        "total": total,
        "passed": passed,
        "failed": failed,
        "skipped": skipped,
    }


def parse_json_gate(name: str, path: Path) -> dict:
    if not path.is_file():
        return {"gate": name, "source": str(path), "status": "MISSING"}
    data = json.loads(path.read_text(encoding="utf-8"))
    raw_status = str(data.get("status", data.get("result", "UNKNOWN"))).upper()
    ok = raw_status in {"OK", "PASSED", "SUCCEEDED"}
    return {
        "gate": name,
        "source": str(path),
        "status": "OK" if ok else "FAILED",
        "detail": raw_status,
    }


def render_markdown(cert: dict) -> str:
    lines = [
        "# Light Souls — Release Gate Certificate",
        "",
        f"- **Generated (UTC):** `{cert['generatedAtUtc']}`",
        f"- **Overall Status:** **{cert['status']}**",
        "",
        "| Gate | Status | Summary |",
        "| --- | :---: | --- |",
    ]
    for g in cert["gates"]:
        if "passed" in g:
            summary = f"passed={g['passed']}, failed={g['failed']}, skipped={g['skipped']}, total={g['total']}"
        else:
            summary = g.get("detail", g.get("source", "-"))
        lines.append(f"| `{g['gate']}` | **{g['status']}** | {summary} |")
    lines.append("")
    return "\n".join(lines)


def run_self_test() -> int:
    with tempfile.TemporaryDirectory() as tmp:
        ok_xml = Path(tmp) / "ok.xml"
        ok_xml.write_text('<test-run total="10" passed="10" failed="0" skipped="0" />', encoding="utf-8")
        fail_xml = Path(tmp) / "fail.xml"
        fail_xml.write_text('<test-run total="10" passed="9" failed="1" skipped="0" />', encoding="utf-8")
        ok_json = Path(tmp) / "gate.json"
        ok_json.write_text('{"status":"OK"}', encoding="utf-8")

        r_ok = parse_nunit_xml(ok_xml)
        r_fail = parse_nunit_xml(fail_xml)
        r_json = parse_json_gate("asset_gate", ok_json)
        r_miss = parse_nunit_xml(Path(tmp) / "missing.xml")

        assert r_ok["status"] == "OK" and r_ok["passed"] == 10
        assert r_fail["status"] == "FAILED" and r_fail["failed"] == 1
        assert r_json["status"] == "OK"
        assert r_miss["status"] == "MISSING"

        md = render_markdown({"generatedAtUtc": "2026-12-20T00:00:00Z", "status": "OK", "gates": [r_ok, r_json]})
        assert "passed=10" in md and "asset_gate" in md
    print("SELF_TEST_OK")
    return 0


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Aggregate Light Souls test and build gate artifacts.")
    parser.add_argument("--dry-summary", action="store_true", help="Aggregate existing XML/JSON reports.")
    parser.add_argument("--self-test", action="store_true", help="Run built-in unit self-test.")
    parser.add_argument("--editmode-xml", type=Path, default=None)
    parser.add_argument("--playmode-xml", type=Path, default=None)
    parser.add_argument("--asset-gate-json", type=Path, default=None)
    parser.add_argument("--fp16-json", type=Path, default=None)
    parser.add_argument("--pytest-passed", type=int, default=None)
    parser.add_argument("--pytest-failed", type=int, default=0)
    parser.add_argument("--runelab-passed", type=int, default=None)
    parser.add_argument("--runelab-failed", type=int, default=0)
    parser.add_argument("--out-json", type=Path, default=None)
    parser.add_argument("--out-md", type=Path, default=None)
    return parser.parse_args()


def main() -> int:
    args = parse_args()
    if args.self_test:
        return run_self_test()

    gates: list[dict] = []
    if args.editmode_xml is not None:
        gates.append(parse_nunit_xml(args.editmode_xml))
    if args.playmode_xml is not None:
        gates.append(parse_nunit_xml(args.playmode_xml))
    if args.asset_gate_json is not None:
        gates.append(parse_json_gate("asset_size_budget_gate", args.asset_gate_json))
    if args.fp16_json is not None:
        gates.append(parse_json_gate("fp16_parity_export", args.fp16_json))
    if args.pytest_passed is not None:
        ok = args.pytest_failed == 0 and args.pytest_passed > 0
        gates.append({
            "gate": "player_profile_api_pytest",
            "status": "OK" if ok else "FAILED",
            "passed": args.pytest_passed,
            "failed": args.pytest_failed,
            "skipped": 0,
            "total": args.pytest_passed + args.pytest_failed,
        })
    if args.runelab_passed is not None:
        ok = args.runelab_failed == 0 and args.runelab_passed > 0
        gates.append({
            "gate": "runelab_unittest",
            "status": "OK" if ok else "FAILED",
            "passed": args.runelab_passed,
            "failed": args.runelab_failed,
            "skipped": 0,
            "total": args.runelab_passed + args.runelab_failed,
        })

    if not gates:
        print("ERROR: No gates provided. Use --self-test or pass XML/JSON report flags.", file=sys.stderr)
        return 1

    overall_ok = all(g["status"] == "OK" for g in gates)
    cert = {
        "generatedAtUtc": datetime.now(timezone.utc).isoformat(),
        "status": "OK" if overall_ok else "FAILED",
        "gates": gates,
    }
    md = render_markdown(cert)

    if args.out_json is not None:
        args.out_json.parent.mkdir(parents=True, exist_ok=True)
        args.out_json.write_text(json.dumps(cert, indent=2), encoding="utf-8")
    if args.out_md is not None:
        args.out_md.parent.mkdir(parents=True, exist_ok=True)
        args.out_md.write_text(md, encoding="utf-8")

    print(md)
    return 0 if overall_ok else 1


if __name__ == "__main__":
    raise SystemExit(main())
