# Light Souls — Kiến trúc Tổng thể, Build Report & Sẵn sàng Dự thi

> Tài liệu 1 trang tổng kết kiến trúc kỹ thuật, số liệu thực nghiệm qua 4 Wave phát triển tự hành và hướng dẫn tối ưu dung lượng phát hành cho **Light Souls** (`Unity 6000.5.7f1` + `Python 3.12 FastAPI / SQLite WAL`).

---

## 1. Sơ đồ kiến trúc tổng thể

```mermaid
flowchart LR
    Player["Người chơi (Touch / Mouse / Keyboard)"]
    subgraph Client["Unity 6000.5.7f1 Client"]
        direction TB
        MainMenu["MainMenu / Lobby / Game / ARArena"]
        RuneHUD["RuneCastingHud (45 vũ khí · 180 chiêu · 225 ô)"]
        Prefilter["$P Geometric Prefilter"]
        Sentis["ViT-Tiny LoRA (Sentis 2.6.1 · 100% Offline)"]
        RMDS["RMDS Open-Set Profile (LSOO v1 · 20 KB · CRC-32)"]
        Director["RoomCombatDirectorBridge + CombatDirector"]
        Juice["TraumaCameraShaker + SafeHitStopController"]
        DailyCtrl["DailyRunSessionController + Hash-Chain Replay"]
        Queue["DailySubmissionQueue (Atomic JSON Offline)"]
        Overlay["PitchTelemetryOverlay [F9] (4 Hz Zero-Jank)"]
    end

    subgraph Backend["PlayerProfileApi (Docker / Caddy HTTPS)"]
        direction TB
        ASGI["FastAPI + SecurityHeadersMiddleware (ASGI)"]
        Verifier["SHA-256 Replay & Daily Seed Verifier"]
        DB["SQLite WAL Leaderboard & Saves"]
        Adafruit["Adafruit IO (Stats Sync · Optional)"]
    end

    Player --> MainMenu
    MainMenu --> RuneHUD
    RuneHUD --> Prefilter --> Sentis --> RMDS
    MainMenu --> Director
    MainMenu --> Juice
    MainMenu --> DailyCtrl --> Queue
    Client -.-> Overlay
    Queue -->|"HTTPS Bearer JWT"| ASGI
    ASGI --> Verifier --> DB
    ASGI -.-> Adafruit
```

---

## 2. Tổng hợp 4 Wave phát triển

| Wave | Trọng tâm chính | Kết quả kỹ thuật |
| --- | --- | --- |
| **Wave 1** | Rune Casting v2/v3 | Tiền lọc `$P` + `ViT-Tiny` LoRA (ONNX opset 17 / Sentis 2.6.1) + profile `LSOO` v1 (`20.016 B`, CRC-32 `0x824D7031`), `RMDS` giảm Near-OOD FAR **35.7% → 25.7%**, Real Invalid FAR **20.0% → 0.0%**. |
| **Wave 2** | Combat Director & Game Feel | `AttackTokenPool` + `TacticalSlotPlanner` chống quây đánh vô lý, `TraumaCameraShaker` zero-drift, `SafeHitStopController` capped 80 ms tôn trọng Pause. |
| **Wave 3** | Daily Run & Leaderboard | `DailySeedProvider` cross-platform C#/Python (`2026-12-20` → `1431930203`), hash-chain replay SHA-256, `DailySubmissionQueue` atomic offline, SQLite WAL `[SQLITE_LOAD] ops=60 errors=0`. |
| **Wave 4** | Live Wiring, Telemetry & Build | Nối sống `RuneFeedbackFormatter` + opt-in `LSOO`, trauma pivot, hit-stop, `RoomCombatDirectorBridge`; thêm `PitchTelemetryOverlay` (`F9`), `DailyRunSessionController`, ASGI security headers, `Assets/link.xml` và scripted `BuildPipeline.BuildPlayer`. |

---

## 3. Kết quả kiểm thử & Build Report thật (Wave 4)

### Kiểm thử tự động
- **Unity `6000.5.7f1` EditMode (full suite):** `143 passed, 0 failed, 1 skipped` (`total = 144`, `exit = 0`, +8 test mới so với baseline Wave 3).
- **Unity `6000.5.7f1` PlayMode (`CombatDirectorPlayTests`, `CombatDirectorSoakPlayTests`, `CombatPerformanceGatePlayTests`, `RuneCastingPlayTests`, `RuneCastingV2PlayTests`, `LiveWiringPlayTests`):** `16 passed, 0 failed, 0 skipped` (`exit = 0`).
- **Python `Tools/PlayerProfileApi` (`pytest -s -v`):** `34 passed, 0 failed` (`[SQLITE_LOAD] ops=60 p50=46.3ms p95=477.2ms errors=0`, +3 test deployment readiness & ASGI security headers).
- **Python `Tools/RuneLab` (`unittest`):** `20/20 passed` cho các suite không dùng PyTorch (`test_benchmark_v2`, `test_export_ood_profile`, `test_ood_stress_v2`).
- **Android Dry-Check CLI:** `status = OK`, `targetSupported = true`, `linkXmlValid = true`, `scenesValid = true` (`4` scene), `IL2CPP`, stripping `Minimal`.

### Build Report thật — Windows Standalone (`StandaloneWindows64`)
- **Đầu ra:** `%TEMP%\ls_wave4_build\LightSouls.exe` (`Build Finished, Result: Success`)
- **Tổng dung lượng trên đĩa:** `189.73 MB` (`198.951.124 B`, gồm `UnityPlayer.dll` `35.6 MB`, `DirectML.dll` `13.4 MB`, `LightSouls_Data`, `MonoBleedingEdge`)
- **Complete build size (Unity report):** `189.2 MB` | **Total User Assets:** `77.1 MB` (`4.729` asset) | **Thời gian build:** `425.4s` (`7m 05s`)

| Nhóm tài nguyên | Dung lượng | Tỉ lệ User Assets |
| --- | ---: | ---: |
| Other Assets | `34.1 MB` | `44.2%` |
| Textures | `24.5 MB` | `31.8%` |
| Meshes | `14.6 MB` | `18.9%` |
| Shaders | `1.7 MB` | `2.3%` |
| File headers | `1.1 MB` | `1.5%` |
| Levels | `700.6 KB` | `0.9%` |

#### Top 10 asset nặng nhất trong bản build
| # | Dung lượng | Tỉ lệ | Đường dẫn |
| ---: | ---: | ---: | --- |
| 1 | `21.100 MB` | `11.2%` | `Assets/Resources/RuneCasting/ViTTinyRune.onnx` |
| 2 | `6.400 MB` | `3.4%` | `Packages/com.unity.ai.inference/Runtime/Core/Resources/Sentis/ComputeShaders/ConvGeneric.compute` |
| 3 | `2.700 MB` | `1.4%` | `Built-in Texture2D: Splash Screen Unity Logo` |
| 4 | `1.000 MB` | `0.5%` | `Assets/TextMesh Pro/Resources/Fonts & Materials/LiberationSans SDF.asset` |
| 5 | `0.529 MB` | `0.3%` | `Resources/unity_builtin_extra` |
| 6 | `0.442 MB` | `0.2%` | `Packages/com.unity.ai.inference/Runtime/Core/Resources/Sentis/ComputeShaders/Dense.compute` |
| 7 | `0.336 MB` | `0.2%` | `Assets/TextMesh Pro/Fonts/LiberationSans.ttf` |
| 8 | `0.296 MB` | `0.2%` | `Packages/com.unity.render-pipelines.universal/Shaders/Lit.shader` |
| 9 | `0.256 MB` | `0.1%` | `Packages/com.unity.render-pipelines.universal/Textures/SMAA/AreaTex.tga` |
| 10 | `0.255 MB` | `0.1%` | `Assets/TextMesh Pro/Resources/Fonts & Materials/LiberationSans SDF - Fallback.asset` |

> **Lưu ý:** Đã phát hiện và sửa lỗi lặp getter `pack.contents` ($O(N^2)$) trong `LightSoulsBuildPipeline.BuildAuditFromReport` sau lần build đầu tiên (build thành công ở `425.4s`, sau đó bị treo ở bước tổng hợp JSON do marshaling lại mảng `contents` mỗi vòng lặp). Số liệu trên được trích xuất trực tiếp từ `Used Assets` trong log `wave4-winbuild.log`.

---

## 4. Định hướng tối ưu dung lượng cho Android / iOS

1. **Lượng tử hóa trọng số Sentis FP16:** Chuyển `ViTTinyRune.onnx` từ **21.15 MB (FP32)** xuống **10.69 MB (FP16)** (~50% nhỏ hơn) với `minCos = 0.999999` (giữ nguyên độ chính xác & FAR/Recall).
2. **Texture & Audio:** Dùng ASTC `6x6` (Android/iOS) thay cho RGBA32, tắt Read/Write nếu không cần, nén nhạc nền Vorbis (~70–96 kbps) và SFX ngắn ADPCM.
3. **Managed Code Stripping + `Assets/link.xml`:** Duy trì IL2CPP stripping ở mức `Medium` hoặc `High` nhờ `Assets/link.xml` bảo vệ tối giản DTO của `LightSouls.Account`, `LightSouls.Game.Replay`, `LightSouls.Combat.Runes` và `Unity.InferenceEngine`.
4. **Kiểm soát tài nguyên Build:** Chạy `Light Souls -> Build -> Android Dry-Check` hoặc `-executeMethod LightSouls.Editor.Build.LightSoulsBuildPipeline.BuildWindowsCli` trước mỗi bản demo để theo dõi Top 15 asset nặng nhất.
