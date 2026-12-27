"""One-command stdlib release gate aggregator for Light Souls (Unity + Python).

Modes:
  --dry-summary      Aggregate existing NUnit XML, JUnit XML, and JSON reports into a JSON/Markdown certificate.
  --run-python-gates Execute PlayerProfileApi pytest and RuneLab unittest subprocesses directly.
  --self-test        Run built-in assertions validating required gates, assembly checks, JUnit XML, commit & freshness rules.
"""

from __future__ import annotations

import argparse
import json
import re
import subprocess
import sys
import tempfile
import time
import xml.etree.ElementTree as ET
from datetime import datetime, timezone
from pathlib import Path

REQUIRED_GATES: tuple[str, ...] = (
    "unity_editmode",
    "unity_playmode",
    "player_profile_api_pytest",
    "runelab_unittest",
    "asset_size_budget_gate",
    "fp16_parity_export",
)

REQUIRED_EDITMODE_ASSEMBLIES: tuple[str, ...] = (
    "LightSouls.MapGeneration.Tests",
    "LightSouls.Account.Tests",
    "LightSouls.Onboarding.Tests",
    "LightSouls.Progression.Tests",
    "LightSouls.Replay.Tests",
)

REQUIRED_PLAYMODE_ASSEMBLIES: tuple[str, ...] = (
    "LightSouls.Stability.Tests",
    "LightSouls.EnemyExpansion.Tests",
)

REPO_ROOT = Path(__file__).resolve().parent.parent


def _file_mtime_utc(path: Path) -> tuple[float | None, str | None]:
    if not path.is_file():
        return None, None
    ts = path.stat().st_mtime
    iso = datetime.fromtimestamp(ts, tz=timezone.utc).isoformat()
    return ts, iso


def _normalize_assembly_name(raw_name: str) -> str:
    text = (raw_name or "").strip().replace("\\", "/")
    if not text:
        return ""
    leaf = text.rsplit("/", 1)[-1]
    if leaf.lower().endswith(".dll"):
        leaf = leaf[:-4]
    return leaf


def _check_freshness(
    mtime_ts: float | None,
    head_commit_ts: float | None,
    max_age_minutes: float | None,
    now_ts: float,
) -> tuple[bool, str | None]:
    if mtime_ts is None:
        return False, "file_missing"
    if head_commit_ts is not None and mtime_ts + 1.0 < head_commit_ts:
        return False, "stale_before_head_commit"
    if max_age_minutes is not None and (now_ts - mtime_ts) > max_age_minutes * 60.0:
        return False, f"stale_older_than_{max_age_minutes:g}m"
    return True, None


def get_git_metadata(repo_root: Path = REPO_ROOT) -> dict:
    commit = "unknown"
    commit_ts: float | None = None
    dirty: bool | None = None
    try:
        sha_res = subprocess.run(
            ["git", "rev-parse", "HEAD"],
            cwd=str(repo_root),
            capture_output=True,
            text=True,
            timeout=10,
            check=False,
        )
        if sha_res.returncode == 0 and sha_res.stdout.strip():
            commit = sha_res.stdout.strip()

        ts_res = subprocess.run(
            ["git", "show", "-s", "--format=%ct", "HEAD"],
            cwd=str(repo_root),
            capture_output=True,
            text=True,
            timeout=10,
            check=False,
        )
        if ts_res.returncode == 0 and ts_res.stdout.strip().isdigit():
            commit_ts = float(int(ts_res.stdout.strip()))

        status_res = subprocess.run(
            ["git", "status", "--porcelain"],
            cwd=str(repo_root),
            capture_output=True,
            text=True,
            timeout=10,
            check=False,
        )
        if status_res.returncode == 0:
            dirty = bool(status_res.stdout.strip())
    except Exception:
        pass
    return {"gitCommit": commit, "gitCommitTimestamp": commit_ts, "gitDirty": dirty}


def parse_nunit_xml(
    path: Path | None,
    gate_name: str = "unity_tests",
    required_assemblies: tuple[str, ...] = (),
) -> dict:
    if path is None or not path.is_file():
        return {
            "gate": gate_name,
            "source": str(path) if path is not None else "",
            "status": "MISSING",
            "passed": 0,
            "failed": 0,
            "inconclusive": 0,
            "skipped": 0,
            "total": 0,
            "missingAssemblies": list(required_assemblies),
            "failedAssemblies": [],
            "mtimeUtc": None,
            "_mtimeTs": None,
        }

    mtime_ts, mtime_utc = _file_mtime_utc(path)
    try:
        tree = ET.parse(path)
    except ET.ParseError as exc:
        return {
            "gate": gate_name,
            "source": str(path),
            "status": "FAILED",
            "detail": f"xml_parse_error: {exc}",
            "passed": 0,
            "failed": 1,
            "inconclusive": 0,
            "skipped": 0,
            "total": 0,
            "missingAssemblies": list(required_assemblies),
            "failedAssemblies": [],
            "mtimeUtc": mtime_utc,
            "_mtimeTs": mtime_ts,
        }

    root = tree.getroot()
    total = int(root.attrib.get("total", "0"))
    passed = int(root.attrib.get("passed", "0"))
    failed = int(root.attrib.get("failed", "0"))
    inconclusive = int(root.attrib.get("inconclusive", "0"))
    skipped = int(root.attrib.get("skipped", "0"))

    assemblies: dict[str, dict] = {}
    for suite in root.iter("test-suite"):
        if suite.attrib.get("type", "").lower() != "assembly":
            continue
        raw_name = suite.attrib.get("name") or suite.attrib.get("fullname") or ""
        asm_name = _normalize_assembly_name(raw_name)
        if not asm_name:
            continue
        asm_result = suite.attrib.get("result", "")
        asm_passed = int(suite.attrib.get("passed", "0"))
        asm_failed = int(suite.attrib.get("failed", "0"))
        asm_inconclusive = int(suite.attrib.get("inconclusive", "0"))
        asm_total = int(suite.attrib.get("total", str(asm_passed + asm_failed + asm_inconclusive)))
        inconclusive = max(inconclusive, asm_inconclusive)
        # Unity NUnit marks an assembly containing [Ignore] tests as result="Skipped" even when all executed tests pass.
        asm_ok = (
            asm_failed == 0
            and asm_inconclusive == 0
            and asm_passed > 0
            and (not asm_result or asm_result.lower() in {"passed", "skipped", "skipped:ignored"})
        )
        assemblies[asm_name] = {
            "result": asm_result or ("Passed" if asm_ok else "Failed"),
            "total": asm_total,
            "passed": asm_passed,
            "failed": asm_failed,
            "inconclusive": asm_inconclusive,
            "ok": asm_ok,
        }

    # Count any inconclusive test-case elements even if root attribute omitted it.
    inconclusive_cases = sum(
        1 for tc in root.iter("test-case") if tc.attrib.get("result", "").lower() == "inconclusive"
    )
    inconclusive = max(inconclusive, inconclusive_cases)

    missing_assemblies: list[str] = []
    failed_assemblies: list[str] = []
    for req in required_assemblies:
        info = assemblies.get(req)
        if info is None:
            missing_assemblies.append(req)
        elif not info["ok"]:
            failed_assemblies.append(req)

    ok = (
        failed == 0
        and inconclusive == 0
        and passed > 0
        and not missing_assemblies
        and not failed_assemblies
    )
    detail_parts: list[str] = []
    if missing_assemblies:
        detail_parts.append("missing_assemblies=" + ",".join(missing_assemblies))
    if failed_assemblies:
        detail_parts.append("failed_assemblies=" + ",".join(failed_assemblies))
    if inconclusive > 0:
        detail_parts.append(f"inconclusive={inconclusive}")

    return {
        "gate": gate_name,
        "source": str(path),
        "status": "OK" if ok else "FAILED",
        "total": total,
        "passed": passed,
        "failed": failed,
        "inconclusive": inconclusive,
        "skipped": skipped,
        "assemblies": sorted(assemblies.keys()),
        "missingAssemblies": missing_assemblies,
        "failedAssemblies": failed_assemblies,
        "detail": "; ".join(detail_parts),
        "mtimeUtc": mtime_utc,
        "_mtimeTs": mtime_ts,
    }


def parse_junit_xml(path: Path | None, gate_name: str = "player_profile_api_pytest") -> dict:
    if path is None or not path.is_file():
        return {
            "gate": gate_name,
            "source": str(path) if path is not None else "",
            "status": "MISSING",
            "total": 0,
            "passed": 0,
            "failed": 0,
            "errors": 0,
            "skipped": 0,
            "mtimeUtc": None,
            "_mtimeTs": None,
        }

    mtime_ts, mtime_utc = _file_mtime_utc(path)
    try:
        tree = ET.parse(path)
    except ET.ParseError as exc:
        return {
            "gate": gate_name,
            "source": str(path),
            "status": "FAILED",
            "detail": f"xml_parse_error: {exc}",
            "total": 0,
            "passed": 0,
            "failed": 1,
            "errors": 0,
            "skipped": 0,
            "mtimeUtc": mtime_utc,
            "_mtimeTs": mtime_ts,
        }

    root = tree.getroot()
    suites = [root] if root.tag == "testsuite" else list(root.findall("testsuite"))
    if not suites:
        suites = list(root.iter("testsuite"))

    tests = 0
    failures = 0
    errors = 0
    skipped = 0
    for suite in suites:
        tests += int(suite.attrib.get("tests", "0"))
        failures += int(suite.attrib.get("failures", "0"))
        errors += int(suite.attrib.get("errors", "0"))
        skipped += int(suite.attrib.get("skipped", suite.attrib.get("disabled", "0")))

    passed = max(0, tests - failures - errors - skipped)
    ok = failures == 0 and errors == 0 and tests > 0 and passed > 0
    return {
        "gate": gate_name,
        "source": str(path),
        "status": "OK" if ok else "FAILED",
        "total": tests,
        "passed": passed,
        "failed": failures + errors,
        "failures": failures,
        "errors": errors,
        "skipped": skipped,
        "mtimeUtc": mtime_utc,
        "_mtimeTs": mtime_ts,
    }


def parse_json_gate(name: str, path: Path | None) -> dict:
    if path is None or not path.is_file():
        return {
            "gate": name,
            "source": str(path) if path is not None else "",
            "status": "MISSING",
            "mtimeUtc": None,
            "_mtimeTs": None,
        }
    mtime_ts, mtime_utc = _file_mtime_utc(path)
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
    except Exception as exc:
        return {
            "gate": name,
            "source": str(path),
            "status": "FAILED",
            "detail": f"json_parse_error: {exc}",
            "mtimeUtc": mtime_utc,
            "_mtimeTs": mtime_ts,
        }
    raw_status = str(data.get("status", data.get("result", "UNKNOWN"))).upper()
    ok = raw_status in {"OK", "PASSED", "SUCCEEDED"}
    return {
        "gate": name,
        "source": str(path),
        "status": "OK" if ok else "FAILED",
        "detail": raw_status,
        "mtimeUtc": mtime_utc,
        "_mtimeTs": mtime_ts,
    }


def _resolve_python_executable(explicit_python: Path | None = None) -> str:
    if explicit_python is not None and explicit_python.is_file():
        return str(explicit_python)
    venv_win = REPO_ROOT / "Tools" / "PlayerProfileApi" / ".venv" / "Scripts" / "python.exe"
    if venv_win.is_file():
        return str(venv_win)
    venv_posix = REPO_ROOT / "Tools" / "PlayerProfileApi" / ".venv" / "bin" / "python"
    if venv_posix.is_file():
        return str(venv_posix)
    return sys.executable


def run_pytest_gate(python_exe: str, junit_out: Path | None = None) -> dict:
    api_dir = REPO_ROOT / "Tools" / "PlayerProfileApi"
    with tempfile.TemporaryDirectory() as tmp:
        xml_path = junit_out if junit_out is not None else (Path(tmp) / "pytest_junit.xml")
        xml_path.parent.mkdir(parents=True, exist_ok=True)
        proc = subprocess.run(
            [python_exe, "-m", "pytest", "-q", f"--junitxml={xml_path}"],
            cwd=str(api_dir),
            capture_output=True,
            text=True,
            timeout=300,
            check=False,
        )
        gate = parse_junit_xml(xml_path, "player_profile_api_pytest")
        if proc.returncode != 0:
            gate["status"] = "FAILED"
            gate["detail"] = f"pytest_exit={proc.returncode}"
        gate["source"] = str(junit_out) if junit_out is not None else "subprocess:pytest"
        gate["mtimeUtc"] = datetime.now(timezone.utc).isoformat()
        gate["_mtimeTs"] = time.time()
        return gate


def run_runelab_unittest_gate(python_exe: str) -> dict:
    runelab_dir = REPO_ROOT / "Tools" / "RuneLab"
    proc = subprocess.run(
        [python_exe, "-m", "unittest", "discover", "-s", "tests", "-v"],
        cwd=str(runelab_dir),
        capture_output=True,
        text=True,
        timeout=300,
        check=False,
    )
    combined = (proc.stdout or "") + "\n" + (proc.stderr or "")
    m = re.search(r"Ran\s+(\d+)\s+tests?", combined)
    total = int(m.group(1)) if m else 0
    failed = 0
    fail_m = re.search(r"failures=(\d+)", combined)
    err_m = re.search(r"errors=(\d+)", combined)
    skip_m = re.search(r"skipped=(\d+)", combined)
    if fail_m:
        failed += int(fail_m.group(1))
    if err_m:
        failed += int(err_m.group(1))
    skipped = int(skip_m.group(1)) if skip_m else 0
    passed = max(0, total - failed - skipped) if proc.returncode == 0 else max(0, total - max(1, failed) - skipped)
    ok = proc.returncode == 0 and total > 0 and failed == 0
    return {
        "gate": "runelab_unittest",
        "source": "subprocess:unittest",
        "status": "OK" if ok else "FAILED",
        "total": total,
        "passed": passed,
        "failed": failed if ok else max(1, failed),
        "skipped": skipped,
        "detail": "" if ok else f"unittest_exit={proc.returncode}",
        "mtimeUtc": datetime.now(timezone.utc).isoformat(),
        "_mtimeTs": time.time(),
    }


def render_markdown(cert: dict) -> str:
    lines = [
        "# Light Souls — Release Gate Certificate",
        "",
        f"- **Generated (UTC):** `{cert['generatedAtUtc']}`",
        f"- **Git Commit:** `{cert.get('gitCommit', 'unknown')}` (dirty=`{cert.get('gitDirty')}`)",
        f"- **Overall Status:** **{cert['status']}**",
    ]
    if cert.get("policyFailures"):
        lines.append(f"- **Policy Failures:** `{', '.join(cert['policyFailures'])}`")
    lines.extend([
        "",
        "| Gate | Status | Report MTime (UTC) | Summary |",
        "| --- | :---: | --- | --- |",
    ])
    for g in cert["gates"]:
        mtime = g.get("mtimeUtc") or "-"
        if "passed" in g and g.get("status") != "MISSING":
            parts = [
                f"passed={g['passed']}",
                f"failed={g['failed']}",
                f"skipped={g.get('skipped', 0)}",
                f"total={g.get('total', 0)}",
            ]
            if g.get("inconclusive", 0) > 0:
                parts.append(f"inconclusive={g['inconclusive']}")
            if g.get("detail"):
                parts.append(g["detail"])
            summary = ", ".join(parts)
        else:
            summary = g.get("detail") or g.get("source") or "not provided"
        lines.append(f"| `{g['gate']}` | **{g['status']}** | `{mtime}` | {summary} |")
    lines.append("")
    return "\n".join(lines)


def evaluate_release_gate(
    args: argparse.Namespace,
    git_meta: dict | None = None,
    now_ts: float | None = None,
) -> tuple[dict, int]:
    meta = git_meta if git_meta is not None else get_git_metadata()
    current_ts = now_ts if now_ts is not None else time.time()

    gate_map: dict[str, dict] = {}
    gate_map["unity_editmode"] = parse_nunit_xml(
        args.editmode_xml, "unity_editmode", REQUIRED_EDITMODE_ASSEMBLIES
    )
    gate_map["unity_playmode"] = parse_nunit_xml(
        args.playmode_xml, "unity_playmode", REQUIRED_PLAYMODE_ASSEMBLIES
    )

    if args.run_python_gates:
        py_exe = _resolve_python_executable(args.python_exe)
        gate_map["player_profile_api_pytest"] = run_pytest_gate(py_exe, args.pytest_xml)
        gate_map["runelab_unittest"] = run_runelab_unittest_gate(py_exe)
    else:
        if args.pytest_xml is not None:
            gate_map["player_profile_api_pytest"] = parse_junit_xml(
                args.pytest_xml, "player_profile_api_pytest"
            )
        elif args.pytest_passed is not None:
            ok = args.pytest_failed == 0 and args.pytest_passed > 0
            gate_map["player_profile_api_pytest"] = {
                "gate": "player_profile_api_pytest",
                "source": "legacy_cli_counts",
                "status": "OK" if ok else "FAILED",
                "passed": args.pytest_passed,
                "failed": args.pytest_failed,
                "skipped": 0,
                "total": args.pytest_passed + args.pytest_failed,
                "mtimeUtc": None,
                "_mtimeTs": None,
            }
        else:
            gate_map["player_profile_api_pytest"] = {
                "gate": "player_profile_api_pytest",
                "source": "",
                "status": "MISSING",
                "detail": "not provided",
                "mtimeUtc": None,
                "_mtimeTs": None,
            }

        if args.runelab_passed is not None:
            ok = args.runelab_failed == 0 and args.runelab_passed > 0
            gate_map["runelab_unittest"] = {
                "gate": "runelab_unittest",
                "source": "legacy_cli_counts",
                "status": "OK" if ok else "FAILED",
                "passed": args.runelab_passed,
                "failed": args.runelab_failed,
                "skipped": 0,
                "total": args.runelab_passed + args.runelab_failed,
                "mtimeUtc": None,
                "_mtimeTs": None,
            }
        else:
            gate_map["runelab_unittest"] = {
                "gate": "runelab_unittest",
                "source": "",
                "status": "MISSING",
                "detail": "not provided",
                "mtimeUtc": None,
                "_mtimeTs": None,
            }

    gate_map["asset_size_budget_gate"] = parse_json_gate("asset_size_budget_gate", args.asset_gate_json)
    gate_map["fp16_parity_export"] = parse_json_gate("fp16_parity_export", args.fp16_json)

    policy_failures: list[str] = []

    if args.expected_commit:
        expected = args.expected_commit.strip().lower()
        actual = str(meta.get("gitCommit", "")).strip().lower()
        if not actual or actual == "unknown" or not actual.startswith(expected):
            policy_failures.append(f"commit_mismatch(expected={expected},actual={actual})")

    if args.require_clean and meta.get("gitDirty") is not False:
        policy_failures.append("git_worktree_dirty")

    gates: list[dict] = []
    for gate_name in REQUIRED_GATES:
        g = dict(gate_map[gate_name])
        mtime_ts = g.pop("_mtimeTs", None)
        if args.verify_freshness and g["status"] == "OK" and mtime_ts is not None:
            fresh, reason = _check_freshness(
                mtime_ts,
                meta.get("gitCommitTimestamp"),
                args.max_report_age_minutes,
                current_ts,
            )
            if not fresh:
                g["status"] = "FAILED"
                prev_detail = g.get("detail", "")
                g["detail"] = f"{prev_detail}; {reason}".strip("; ")
        gates.append(g)

    missing_gates = [g["gate"] for g in gates if g["status"] == "MISSING"]
    failed_gates = [g["gate"] for g in gates if g["status"] not in {"OK", "MISSING"}]

    if failed_gates or policy_failures:
        overall_status = "FAILED"
        exit_code = 1
    elif missing_gates:
        overall_status = "PARTIAL" if args.allow_partial else "FAILED"
        exit_code = 1
    else:
        overall_status = "OK"
        exit_code = 0

    cert = {
        "generatedAtUtc": datetime.now(timezone.utc).isoformat(),
        "gitCommit": meta.get("gitCommit", "unknown"),
        "gitDirty": meta.get("gitDirty"),
        "status": overall_status,
        "missingGates": missing_gates,
        "policyFailures": policy_failures,
        "gates": gates,
    }
    return cert, exit_code


def _build_nunit_xml(
    assemblies: list[tuple[str, int, int, int]],
    root_inconclusive: int = 0,
) -> str:
    total = sum(p + f + inc for _, p, f, inc in assemblies)
    passed = sum(p for _, p, _, _ in assemblies)
    failed = sum(f for _, _, f, _ in assemblies)
    inconclusive = max(root_inconclusive, sum(inc for _, _, _, inc in assemblies))
    suites = []
    for name, p, f, inc in assemblies:
        res = "Passed" if (f == 0 and inc == 0 and p > 0) else "Failed"
        suites.append(
            f'  <test-suite type="Assembly" name="{name}.dll" result="{res}" '
            f'total="{p + f + inc}" passed="{p}" failed="{f}" inconclusive="{inc}" />'
        )
    body = "\n".join(suites)
    return (
        f'<test-run total="{total}" passed="{passed}" failed="{failed}" '
        f'inconclusive="{inconclusive}" skipped="0">\n{body}\n</test-run>'
    )


def run_self_test() -> int:
    with tempfile.TemporaryDirectory() as tmp:
        tmp_path = Path(tmp)
        edit_ok = tmp_path / "editmode_ok.xml"
        edit_ok.write_text(
            _build_nunit_xml([(asm, 4, 0, 0) for asm in REQUIRED_EDITMODE_ASSEMBLIES]),
            encoding="utf-8",
        )
        edit_missing_asm = tmp_path / "editmode_missing_asm.xml"
        edit_missing_asm.write_text(
            _build_nunit_xml([(asm, 4, 0, 0) for asm in REQUIRED_EDITMODE_ASSEMBLIES[:-1]]),
            encoding="utf-8",
        )
        edit_inconclusive = tmp_path / "editmode_inc.xml"
        edit_inconclusive.write_text(
            _build_nunit_xml(
                [(asm, 4, 0, 1 if i == 0 else 0) for i, asm in enumerate(REQUIRED_EDITMODE_ASSEMBLIES)],
                root_inconclusive=1,
            ),
            encoding="utf-8",
        )
        play_ok = tmp_path / "playmode_ok.xml"
        play_ok.write_text(
            _build_nunit_xml([(asm, 3, 0, 0) for asm in REQUIRED_PLAYMODE_ASSEMBLIES]),
            encoding="utf-8",
        )
        junit_ok = tmp_path / "pytest_ok.xml"
        junit_ok.write_text(
            '<testsuites><testsuite name="pytest" tests="12" failures="0" errors="0" skipped="0" /></testsuites>',
            encoding="utf-8",
        )
        junit_fail = tmp_path / "pytest_fail.xml"
        junit_fail.write_text(
            '<testsuites><testsuite name="pytest" tests="12" failures="1" errors="0" skipped="0" /></testsuites>',
            encoding="utf-8",
        )
        asset_ok = tmp_path / "asset_gate.json"
        asset_ok.write_text('{"status":"OK"}', encoding="utf-8")
        fp16_ok = tmp_path / "fp16_gate.json"
        fp16_ok.write_text('{"status":"PASSED"}', encoding="utf-8")

        fake_meta = {"gitCommit": "abc1234deadbeef", "gitCommitTimestamp": time.time() - 60.0, "gitDirty": False}

        def make_args(**overrides) -> argparse.Namespace:
            base = dict(
                dry_summary=True,
                self_test=False,
                allow_partial=False,
                run_python_gates=False,
                python_exe=None,
                editmode_xml=edit_ok,
                playmode_xml=play_ok,
                pytest_xml=junit_ok,
                asset_gate_json=asset_ok,
                fp16_json=fp16_ok,
                pytest_passed=None,
                pytest_failed=0,
                runelab_passed=10,
                runelab_failed=0,
                expected_commit="abc1234",
                require_clean=True,
                verify_freshness=True,
                max_report_age_minutes=30.0,
                out_json=None,
                out_md=None,
            )
            base.update(overrides)
            return argparse.Namespace(**base)

        # (f) Complete valid set passes (exit == 0)
        cert_ok, code_ok = evaluate_release_gate(make_args(), git_meta=fake_meta)
        assert code_ok == 0 and cert_ok["status"] == "OK", f"Expected OK, got {cert_ok}"
        md = render_markdown(cert_ok)
        assert "abc1234deadbeef" in md and "asset_size_budget_gate" in md

        # Assembly with an [Ignore] test (result="Skipped") passes only when passed > 0 and failed == 0.
        edit_ignored_ok = tmp_path / "editmode_ignored_ok.xml"
        edit_ignored_ok.write_text(
            '<test-run total="11" passed="10" failed="0" inconclusive="0" skipped="1">'
            '  <test-suite type="Assembly" name="TestAsm.dll" result="Skipped" total="11" passed="10" failed="0" inconclusive="0" />'
            '</test-run>',
            encoding="utf-8",
        )
        edit_ignored_zero = tmp_path / "editmode_ignored_zero.xml"
        edit_ignored_zero.write_text(
            '<test-run total="1" passed="0" failed="0" inconclusive="0" skipped="1">'
            '  <test-suite type="Assembly" name="TestAsm.dll" result="Skipped" total="1" passed="0" failed="0" inconclusive="0" />'
            '</test-run>',
            encoding="utf-8",
        )
        assert parse_nunit_xml(edit_ignored_ok, "unity_editmode", ("TestAsm",))["status"] == "OK"
        assert parse_nunit_xml(edit_ignored_zero, "unity_editmode", ("TestAsm",))["status"] == "FAILED"

        # (a) Missing required gate fails (exit != 0)
        cert_miss, code_miss = evaluate_release_gate(make_args(fp16_json=None), git_meta=fake_meta)
        assert code_miss != 0 and cert_miss["status"] == "FAILED", f"Expected FAILED on missing gate, got {cert_miss}"
        assert "fp16_parity_export" in cert_miss["missingGates"]

        cert_partial, code_partial = evaluate_release_gate(
            make_args(fp16_json=None, allow_partial=True), git_meta=fake_meta
        )
        assert code_partial != 0 and cert_partial["status"] == "PARTIAL", f"Expected PARTIAL, got {cert_partial}"

        # (b) NUnit XML missing a required assembly fails
        cert_asm, code_asm = evaluate_release_gate(make_args(editmode_xml=edit_missing_asm), git_meta=fake_meta)
        assert code_asm != 0 and cert_asm["status"] == "FAILED", f"Expected FAILED on missing assembly, got {cert_asm}"
        edit_gate = next(g for g in cert_asm["gates"] if g["gate"] == "unity_editmode")
        assert REQUIRED_EDITMODE_ASSEMBLIES[-1] in edit_gate["missingAssemblies"]

        # (c) Inconclusive > 0 fails
        cert_inc, code_inc = evaluate_release_gate(make_args(editmode_xml=edit_inconclusive), git_meta=fake_meta)
        assert code_inc != 0 and cert_inc["status"] == "FAILED", f"Expected FAILED on inconclusive, got {cert_inc}"

        # (d) Mismatched expected commit fails
        cert_sha, code_sha = evaluate_release_gate(make_args(expected_commit="9999999"), git_meta=fake_meta)
        assert code_sha != 0 and cert_sha["status"] == "FAILED", f"Expected FAILED on commit mismatch, got {cert_sha}"
        assert any("commit_mismatch" in p for p in cert_sha["policyFailures"])

        # (e) JUnit XML failure fails
        cert_junit, code_junit = evaluate_release_gate(make_args(pytest_xml=junit_fail), git_meta=fake_meta)
        assert code_junit != 0 and cert_junit["status"] == "FAILED", f"Expected FAILED on JUnit failure, got {cert_junit}"

        # Extra check: stale report fails --verify-freshness
        future_commit_meta = {
            "gitCommit": "abc1234deadbeef",
            "gitCommitTimestamp": time.time() + 3600.0,
            "gitDirty": False,
        }
        cert_stale, code_stale = evaluate_release_gate(make_args(), git_meta=future_commit_meta)
        assert code_stale != 0 and cert_stale["status"] == "FAILED", f"Expected FAILED on stale report, got {cert_stale}"

    print("SELF_TEST_OK")
    return 0


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Aggregate Light Souls test and build gate artifacts.")
    parser.add_argument("--dry-summary", action="store_true", help="Aggregate existing XML/JSON reports.")
    parser.add_argument("--self-test", action="store_true", help="Run built-in unit self-test.")
    parser.add_argument("--allow-partial", action="store_true", help="Emit PARTIAL (still non-zero exit) when required gates are omitted.")
    parser.add_argument("--run-python-gates", action="store_true", help="Execute pytest and RuneLab unittest subprocesses directly.")
    parser.add_argument("--python-exe", type=Path, default=None, help="Optional Python executable for --run-python-gates.")
    parser.add_argument("--editmode-xml", type=Path, default=None)
    parser.add_argument("--playmode-xml", type=Path, default=None)
    parser.add_argument("--pytest-xml", type=Path, default=None, help="JUnit XML output from PlayerProfileApi pytest.")
    parser.add_argument("--asset-gate-json", type=Path, default=None)
    parser.add_argument("--fp16-json", type=Path, default=None)
    parser.add_argument("--pytest-passed", type=int, default=None, help="Legacy fallback count if --pytest-xml is not supplied.")
    parser.add_argument("--pytest-failed", type=int, default=0)
    parser.add_argument("--runelab-passed", type=int, default=None, help="Legacy fallback count if --run-python-gates is not used.")
    parser.add_argument("--runelab-failed", type=int, default=0)
    parser.add_argument("--expected-commit", type=str, default=None, help="Require HEAD commit SHA (or prefix) to match.")
    parser.add_argument("--require-clean", action="store_true", help="Fail if git worktree has uncommitted changes.")
    parser.add_argument("--verify-freshness", action="store_true", help="Require report file mtimes to be >= HEAD commit timestamp.")
    parser.add_argument("--max-report-age-minutes", type=float, default=None, help="Optional maximum report file age in minutes (used with --verify-freshness).")
    parser.add_argument("--out-json", type=Path, default=None)
    parser.add_argument("--out-md", type=Path, default=None)
    return parser.parse_args()


def main() -> int:
    args = parse_args()
    if args.self_test:
        return run_self_test()

    cert, exit_code = evaluate_release_gate(args)
    md = render_markdown(cert)

    if args.out_json is not None:
        args.out_json.parent.mkdir(parents=True, exist_ok=True)
        args.out_json.write_text(json.dumps(cert, indent=2), encoding="utf-8")
    if args.out_md is not None:
        args.out_md.parent.mkdir(parents=True, exist_ok=True)
        args.out_md.write_text(md, encoding="utf-8")

    print(md)
    return exit_code


if __name__ == "__main__":
    raise SystemExit(main())
