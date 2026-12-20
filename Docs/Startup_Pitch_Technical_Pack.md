# Light Souls — Hồ sơ Kỹ thuật Dự thi Khởi nghiệp (5-Wave Pack)

> **Dự án:** Light Souls — Action Roguelike thi triển kỹ năng bằng nét vẽ cổ ngữ **100% Offline AI**
> **Engine & Stack:** Unity `6000.5.7f1` (URP, Sentis 2.6.1, New Input System) + Python `3.12` (`FastAPI`, `SQLite WAL`, `Caddy HTTPS`)

---

## 1. Lợi thế Công nghệ Cốt lõi (USP)

1. **Vẽ cổ ngữ 100% offline trên thiết bị:** Pipeline `$P` Geometric Prefilter → `ViT-Tiny` LoRA (Sentis 2.6.1) → cổng Open-Set `RMDS` (`LSOO v1`, `20.016 B`, CRC-32 `0x824D7031`). Không gửi nét vẽ người chơi lên máy chủ, không phụ thuộc mạng khi chiến đấu.
2. **Chống đoán bừa nét rác vượt trội:** `RMDS` giảm Near-OOD FAR từ **35.7% → 25.7%**; kết hợp `$P + RMDS` chặn tuyệt đối lỗi thật (**0/5 lọt**, `0.0% FAR`), giữ `91.7–93.3%` Recall trên **45 vũ khí / 180 chiêu / 225 ô chiêu**.
3. **Âm thanh tổng hợp không bản quyền & zero-bloat:** `ProceduralSoundBank` + `CombatAudioManager` (12 voice pool, priority stealing, cooldown throttling, 2 tầng nhạc `Ambient`/`Combat` crossfade equal-power) — **0 MB gói âm thanh mua ngoài**, sạch bản quyền thương mại.
4. **Onboarding < 60 giây cho người mới & giám khảo:** FSM 4 bước độc lập (`Di chuyển` → `Lướt Né /` → `Cổ ngữ cơ bản —` → `Tuyệt kỹ cổ ngữ`), banner không khóa input, hỗ trợ Bỏ qua / Reset demo.
5. **Chống gian lận & Giữ chân người chơi (Retention):** Daily Seed đồng bộ C#/Python, Replay Hash-Chain SHA-256, hàng đợi offline atomic JSON, cùng **Meta-Progression tinh thông cổ ngữ cấp 1–5 + 5 thành tựu** đồng bộ Cloud bằng Optimistic Locking & `max-merge` đơn điệu.

---

## 2. Tổng hợp kiểm chứng qua 5 Wave

| Wave | Nội dung chính | Trạng thái |
| --- | --- | --- |
| **Wave 1** | Rune Casting v2/v3 (`$P` + `ViT-Tiny` LoRA + `LSOO` RMDS) | ✅ Hoàn tất |
| **Wave 2** | Combat Director (`AttackTokenPool` + `TacticalSlotPlanner`) + Trauma Shake + Safe Hit-Stop | ✅ Hoàn tất |
| **Wave 3** | Daily Run Seed + Hash-Chain Replay + SQLite WAL Leaderboard (`60` ops, `0` lỗi) | ✅ Hoàn tất |
| **Wave 4** | Live Scene Wiring + `PitchTelemetryOverlay [F9]` + Security Headers + Build Pipeline (`189.73 MB` Win64) | ✅ Hoàn tất |
| **Wave 5** | Procedural Audio Engine + 4-Step Rune Onboarding + Cloud Meta-Progression + Asset Size Gate | ✅ Hoàn tất |

### Số liệu kiểm thử thật (Wave 5)
- **Unity EditMode (full suite):** `154 passed, 0 failed, 1 skipped` (`total = 155`, `exit = 0`, +11 test mới so với Wave 4).
- **Unity PlayMode (8 suites):** `18 passed, 0 failed, 0 skipped` (`exit = 0`, +2 test mới: `CombatAudioPlayTests`, `RuneOnboardingPlayTests`).
- **Python `Tools/PlayerProfileApi` (`pytest -s -v`):** `36 passed, 0 failed` (`[SQLITE_LOAD] ops=60 p50=40.1ms p95=502.3ms errors=0`, +2 test `test_progression_api.py`).
- **Python `Tools/RuneLab` (`unittest`):** `20/20 passed` (`test_benchmark_v2`, `test_export_ood_profile`, `test_ood_stress_v2`).
- **Asset Size Budget Gate (`AssetSizeBudgetGateCli`):** `status = OK` (`ViTTinyRune.onnx` `22.18/26.21 MB`, `LSOO` `20.0/65.5 KB`, `LSRU` `92.2/262.1 KB`, `link.xml` `2.9/65.5 KB`, `androidTargetSupported = true`).
- **Windows Build JSON (`BuildWindowsCli`):** `Succeeded` trong `92.78s`, `189.19 MB` (`source: "packedAssets"`, `0` errors), ghi tự động `wave5-build-report.json` & `LightSouls.exe`!
- **GUID Hygiene:** `1,909` file `.meta`, `0` trùng lặp GUID.

---

## 3. Lộ trình Thương mại hóa & Offline-First

- **Giai đoạn 1 (Demo / Soft-Launch):** Phát hành bản Windows/Android free-to-try kèm Daily Run bảng xếp hạng toàn cầu & telemetry `F9`. Chuyển `ViTTinyRune.onnx` sang FP16 để cắt ~10.4 MB bộ nhớ cài đặt.
- **Giai đoạn 2 (Retention & Meta):** Mở rộng bộ tinh thông 12 cổ ngữ (skin nét mực, aura hiệu ứng theo cấp 1–5) và mùa giải Daily Challenge theo tuần.
- **Giai đoạn 3 (Monetization sạch):** Gói ngoại trang ấn chú / hiệu ứng kiếm khí / mở khóa sảnh cổ ngữ (không pay-to-win, giữ nguyên tính công bằng Daily Leaderboard).

---

## 4. Kịch bản Demo Trực tiếp 3 Phút trước Ban Giám khảo

1. **0:00–0:45 (Onboarding + Âm thanh):** Mở game với onboarding reset → bước đi nghe nhạc nền `Ambient`, vẽ `/` lướt né, vẽ `—` chém cơ bản, vẽ tuyệt kỹ nghe âm thanh nguyên tố & hiệu ứng hit-stop/camera shake.
2. **0:45–1:45 (AI Offline + Telemetry `F9`):** Bấm **`F9`** mở `PitchTelemetryOverlay`. Vẽ ngoáy ngẫu nhiên để chứng minh từ chối nét lạ tiếng Việt (không ép chiêu). Đổi vũ khí ngay để show độ đa dạng 45 vũ khí.
3. **1:45–2:30 (Combat Director & Nhạc thích ứng):** Bước vào phòng chiến đấu → nhạc crossfade mượt sang tầng `Combat`, chỉ đúng ngân sách token tấn công vào người chơi (`used/max` hiển thị trên `F9`).
4. **2:30–3:00 (Daily Run, Cloud Meta-Progression & Chống gian lận):** Chỉ Daily Seed & SHA-256 hash prefix, nhắc lại `PlayerProfileApi` SQLite WAL + `max-merge` tiến độ 2 thiết bị và `0` lỗi tải đồng thời.
