# Light Souls — Chứng chỉ Sẵn sàng Phát hành (6-Wave Sign-Off)

> **Dự án:** Light Souls (`C:\LightSouls\cnm`, Unity `6000.5.7f1` + Python `3.12 FastAPI / SQLite WAL`)
> **Nhánh chứng nhận:** `feat/overnight-v6-global-release` (tổng chuỗi 18 commit sạch qua 6 Wave)

---

## 1. Tổng kết 6 Wave hoàn thiện sản phẩm

| Wave | Trọng tâm | Giá trị thương mại / kỹ thuật |
| --- | --- | --- |
| **Wave 1** | Rune Casting v2/v3 | `$P` prefilter + `ViT-Tiny` LoRA (Sentis 2.6.1) + `LSOO` RMDS (giảm Near-OOD FAR 35.7% → 25.7%, Real Invalid 0% lọt). |
| **Wave 2** | Combat Director & Game Feel | `AttackTokenPool`, `TacticalSlotPlanner`, `TraumaCameraShaker` zero-drift, `SafeHitStopController` capped 80 ms. |
| **Wave 3** | Daily Run & Anti-Cheat | Daily Seed C#/Python, SHA-256 hash-chain replay, offline atomic queue, SQLite WAL leaderboard. |
| **Wave 4** | Live Wiring & Build Pipeline | Nối dây sống gameplay, `PitchTelemetryOverlay [F9]`, ASGI security headers, `Assets/link.xml`, scripted `BuildWindowsCli` (`189.19 MB`). |
| **Wave 5** | Commercial Polish | Procedural PCM Audio Engine (15 cues, 12 voices, Ambient↔Combat crossfade), Onboarding 4 bước, Meta-Progression Cloud Sync (`max-merge`). |
| **Wave 6** | Global Readiness | Song ngữ `VI`/`EN` tức thời (key & placeholder parity 100%), Privacy-First Telemetry & Crash Breadcrumbs, Multi-Scene Integrity (`0` Missing Script), FP16 export CLI & `Tools/release_gate.py`. |

---

## 2. Số liệu kiểm chứng thật (Wave 6 Release Gate)

- **Unity EditMode (full suite):** `162 passed, 0 failed, 1 skipped` (`total = 163`, `exit = 0`, +8 test mới: `LocalizationTests`, `TelemetryClientTests`, `SceneIntegrityTests`).
- **Unity PlayMode (9 suites):** `20 passed, 0 failed, 0 skipped` (`exit = 0`, +2 test mới: `MultiSceneSmokePlayTests`).
- **Scene Integrity (`AllProductionBuildScenes_HaveZeroMissingScripts`):** **PASS — `0` Missing Scripts** trên toàn bộ 4 scene production (`MainMenu`, `Game`, `Lobby`, `ARArena`).
- **Python `Tools/PlayerProfileApi` (`pytest -s -v`):** `39 passed, 0 failed` (`[SQLITE_LOAD] ops=60 p50=36.2ms p95=285.2ms errors=0` + 40 batch telemetry SQLite WAL đồng thời `0` lỗi).
- **Python `Tools/RuneLab` (`unittest` + `export_fp16_sentis.py`):** `20/20 OK`; FP16 export `21.153 MB → 10.686 MB` (**tiết kiệm `10.467 MB` / `49.48%`**), `minCosine = 0.999981`, `meanCosine = 0.999996`, `12/12` canonical top-1 parity.
- **Asset Size Budget Gate:** `status = OK` (`ViTTinyRune.onnx`, `LSOO`, `LSRU`, `link.xml` trong ngân sách; `androidTargetSupported = true`, `scenesValid = true`).
- **Release Gate Certificate (`Tools/release_gate.py --dry-summary`):** **`Overall Status: OK`** (`6/6` gate đạt, `exit = 0`).
- **GUID Hygiene:** `1,924` file `.meta`, `0` trùng lặp GUID.

---

## 3. Sẵn sàng Merge `develop` & Dự thi Khởi nghiệp

- Không chạm `main`/`develop`, không push tự động.
- Toàn bộ dependency Python chạy cô lập trong `%TEMP%`, không cài bẩn vào repository.
- Bản build Windows Standalone đã xác minh chạy ổn định (`ls_wave5_build\LightSouls.exe`), kèm `PitchTelemetryOverlay [F9]`, âm thanh tổng hợp sạch bản quyền, và chứng chỉ Release Gate 1 lệnh (`py Tools\release_gate.py --dry-summary ...`).
