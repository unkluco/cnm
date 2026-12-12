# Khải — Đóng gói Mobile (Android / iOS) & Tối ưu lưu tiến trình mượt mà (2026-12-12)

- **Ngày lập** 12/12/2026
- **Người phụ trách** Khải (`Khai810`)
- **Nhánh thực hiện** `feature/mobile-packaging-autosave` (tách từ `develop` mới nhất sau khi PR `feature/account-profile` được merge)
- **PR bàn giao** `feature/mobile-packaging-autosave` $\rightarrow$ `develop`

Đọc trước: [`Docs/Conventions.md`](../../Docs/Conventions.md) (mục 1, 3, 4.6, 4.9, 4.10, 6, 7), [`Docs/AccountProfileIntegration.md`](../../Docs/AccountProfileIntegration.md), [`Docs/PlayerProfileCloudApi.md`](../../Docs/PlayerProfileCloudApi.md), [`Docs/ARMobile.md`](../../Docs/ARMobile.md), và [`Tools/PlayerProfileApi/README.md`](../../Tools/PlayerProfileApi/README.md).

---

## Mục tiêu

Đưa toàn bộ hệ thống game + tài khoản + lưu tiến trình (`Unity ⇄ Docker FastAPI + Caddy HTTPS ⇄ SQLite + Adafruit IO`) từ môi trường Editor lên **thiết bị di động thật (Android và iOS)** hoạt động mượt mà, không mất xu/vật phẩm/nguyên liệu khi người chơi chuyển ứng dụng ra nền, mất mạng tạm thời hoặc thoát game.

---

## Hiện trạng

**Đã xong:**
- `LightSouls.Account` đã tích hợp đăng ký, đăng nhập, hồ sơ (`Adafruit IO`) và lưu/khôi phục xu + vật phẩm + nguyên liệu (`SQLite` `GET/PUT /me/save`).
- `ProjectSettings/ProjectSettings.asset` đã đặt `ForceInternetPermission: 1` (`Require`) và giữ `insecureHttpOption: 0`.
- Bố cục UI cảm ứng có `SafeAreaFitter`, `BackButtonStack`, `Combat_TouchControls`.
- Android đã có sẵn cấu hình `com.unity.xr.arcore` (`6.7.1`, `Optional`) + `CameraGyroFallback` cho `ARArena` (xem `Docs/ARMobile.md`).

**Còn thiếu (việc của đợt này):**
- `AccountService` hiện mới lưu khi thua (`FinishGameDefeat`), về sảnh (`LoadLobby`) hoặc bấm **Về menu chính** (`LoadMainMenu`); chưa tự lưu khi app xuống nền (`OnApplicationPause`) trên Android/iOS.
- Chưa có gom thay đổi (`debounce`) và kiểm soát phiên bản (`saveVersion`) ở endpoint `/me/save` để tránh ghi đè ngược khi người chơi nhặt đồ liên tục hoặc mạng chậm.
- `ProfileApiConfig.asset` mặc định trỏ `https://localhost:8443` — chưa có cấu hình HTTPS công khai (domain + Let's Encrypt / Cloudflare Tunnel) cho bản **Release APK / iOS TestFlight**.
- Phía **iOS** chưa cấu hình `com.unity.xr.arkit` / `CameraUsageDescription` (cho `ARArena`), chưa có cơ chế xin thêm thời gian chạy nền (`beginBackgroundTask`) khi iOS đóng băng app, và chưa thử build trên iPhone qua Xcode.

---

## Ngoại lệ về quyền sửa file (xin nhóm trưởng duyệt trước khi thực hiện)

Theo mục 3, 5 và 6 của `Docs/Conventions.md`, các file sau thuộc nhóm trưởng — nếu cần chỉnh sửa để đóng gói Android/iOS thì phải xin phép trước, tách thành commit riêng và ghi rõ trong PR:

| File | Phần dự kiến sửa (nếu nhóm trưởng duyệt) |
| :--- | :--- |
| `Tools/PlayerProfileApi/Caddyfile` & `compose.yaml` | Hỗ trợ domain TLS công khai (Let's Encrypt) hoặc giữ `tls internal` cho LAN dev |
| `Assets/Scripts/Common/RunState.cs` | Bổ sung nếu cần event/phiên bản lưu (`SaveVersion`) |
| `ProjectSettings/ProjectSettings.asset` | Đặt `CameraUsageDescription`, `iOSRequireARKit` (nếu hỗ trợ AR iOS), kiểm tra `git diff` không chứa thay đổi thừa của Editor |
| `Packages/manifest.json` & `Assets/XR/` | Thêm `com.unity.xr.arkit` và cấu hình XR iOS (chỉ khi chốt hỗ trợ `ARArena` trên iOS) |
| `Docs/Conventions.md` | Cập nhật quy định build/lưu tiến trình mobile nếu có thay đổi quy ước |

> **Lưu ý:** Không thêm các Scene thử nghiệm (`AccountTest`, `CharacterCombatTest`, `InventoryTest`, `LobbyTest`, `HazardRoomsTest`) vào `ProjectSettings/EditorBuildSettings.asset`. Bản build thật chỉ giữ đúng 4 Scene: `MainMenu`, `Game`, `Lobby`, `ARArena`.

---

## Quyết định thiết kế (cần chốt với nhóm trước khi code)

1. **Bắt buộc giữ `insecureHttpOption: 0`** (không mở HTTP thường; đáp ứng cả App Transport Security của iOS lẫn quy ước bảo mật dự án).
2. **Bản phát hành thật dùng chứng chỉ TLS công khai:**
   - **Test nhanh trong LAN (Development Build):** `baseUrl = https://<IP-LAN>:8443`, điền `pinnedRootCaSha256` & `pinnedRootCaPem` trong `ProfileApiConfig.asset`.
   - **Phát hành rộng rãi (Release APK / iOS TestFlight):** trỏ `ProfileApiConfig.baseUrl` tới domain HTTPS thật (Caddy tự cấp Let's Encrypt hoặc qua Cloudflare Tunnel), để trống 2 trường `pinnedRootCa*`.
3. **Lưu tiến trình theo mô hình Local-First + Debounce:**
   - Mọi thay đổi xu/túi đồ/nguyên liệu ghi ngay vào `RunState` và bản nháp cục bộ (`PlayerPrefs`, có `PlayerPrefs.Save()`).
   - Đồng bộ nền lên `PUT /me/save` theo chu kỳ debounce `2–3 giây` và **bắt buộc kích hoạt ngay khi `OnApplicationPause(true)`** (trước khi Android/iOS suspend hoặc kill app).
   - Giữ nguyên nguyên tắc: **SQLite (`/me/save`)** cho dữ liệu túi đồ/xu/nguyên liệu thường xuyên; **Adafruit IO (`/me/stats`)** chỉ ghi 1 lần khi `EndRun`.
4. **Quyết định về `ARArena` trên iOS:** Chốt với nhóm chọn 1 trong 2 phương án: (a) Cài `com.unity.xr.arkit` + bật ARKit + điền `CameraUsageDescription`, hoặc (b) Tạm ẩn/chặn nút Đấu trường AR trên build iOS (`#if !UNITY_IOS`).
5. **Không dùng `git checkout` hay chạy lại các prototype builder cũ** (`InventoryPrototypeBuilder`, `CombatPrototypeBuilder`) để tránh ghi đè `ItemDatabase.asset` (109 item).

---

## Việc cần làm

### 1. Chuẩn bị & Triển khai Backend HTTPS truy cập từ điện thoại
- Đóng Unity, cập nhật `develop` mới nhất và tách nhánh `feature/mobile-packaging-autosave`.
- Với môi trường **LAN**: đặt `TLS_SITE=<IP-LAN>` trong `Tools/PlayerProfileApi/.env`, dựng lại Docker (`docker compose up -d --build`), mở firewall cổng `8443`, kiểm tra từ máy khác bằng `curl --cacert caddy-local-root.crt https://<IP-LAN>:8443/health`.
- Với môi trường **Internet / Release**: cấu hình tên miền thật (hoặc Cloudflare Tunnel) vào `Caddyfile` để Caddy dùng HTTPS công khai thay cho `tls internal`, đảm bảo volume `player_profile_data` (`/data/player_profiles.db`) được backup định kỳ và chạy đúng 1 replica SQLite `WAL`.

### 2. Nâng cấp lưu tiến trình mượt mà trong Unity (`LightSouls.Account`)
- Bắt vòng đời mobile trong `AccountService`:
  - `OnApplicationPause(bool paused)` và `OnApplicationFocus(bool hasFocus)`: khi `paused == true` (hoặc mất focus trên mobile), lập tức chụp snapshot hiện tại từ `RunState` $\rightarrow$ lưu `PendingSave` xuống `PlayerPrefs.Save()` $\rightarrow$ gọi `PUT /me/save`.
- Thêm cơ chế **debounce** (gom các thay đổi liên tiếp trong `2–3 giây` thành 1 lần gọi `PUT /me/save`) để tránh lag/spam mạng khi kéo thả nhiều ô trong Balo hoặc nhặt nhiều nguyên liệu.
- Thêm trường `saveVersion` (hoặc kiểm tra `updatedAt`) phía API `player_saves` và `ProfileApiModels.cs` để tránh bản lưu đến trễ ghi đè bản lưu mới hơn (tương thích ngược: giữ nguyên các trường JSON và endpoint cũ).
- *(Tùy chọn nếu nhóm đồng ý thay đổi quyết định ở mục 4.10)*: Thiết kế cơ chế **Refresh Token** lưu an toàn trên thiết bị để người chơi mở lại app không phải nhập lại mật khẩu.

### 3. Đóng gói & Chạy thử trên **Android** (APK / AAB)
- Cấu hình `ProfileApiConfig.asset` (URL LAN + pin root CA cho Development Build, hoặc domain công khai cho Release Build).
- Kiểm tra Build Settings (`Android`): Scripting Backend `IL2CPP`, Target Architecture `ARM64`, đúng 4 Scene trong `EditorBuildSettings.asset`, `SafeAreaFitter` không bị tai thỏ/nút điều hướng che.
- Xuất `.apk`, cài lên máy Android thật qua `adb install -r` và theo dõi `adb logcat -s Unity` (xác nhận không rò rỉ token/password/API key).
- Test các tình huống thực tế trên máy Android:
  1. Đăng ký / Đăng nhập bằng bàn phím ảo Android.
  2. Chơi `Lobby` $\rightarrow$ `Game`, nhặt vũ khí, nguyên liệu và xu.
  3. **Bấm phím Home / vuốt chuyển app sang nền**, sau đó đóng hẳn app và mở lại $\rightarrow$ kiểm tra tiến trình xu, vật phẩm, nguyên liệu có còn nguyên trong SQLite không.
  4. Bật chế độ máy bay (mất mạng) $\rightarrow$ tiếp tục nhặt/về menu $\rightarrow$ bật mạng lại $\rightarrow$ kiểm tra tự đồng bộ bù không mất đồ và không cộng đôi thống kê.

### 4. Đóng gói & Chạy thử trên **iOS** (Xcode $\rightarrow$ iPhone / TestFlight)
- Cài module **iOS Build Support** trên Unity Hub; Switch Platform sang `iOS` (`IL2CPP`, `ARM64`, `iOS 15.0+`).
- Xử lý `ARArena` theo phương án đã chốt (cài `com.unity.xr.arkit` + `CameraUsageDescription` hoặc tạm ẩn trên iOS).
- *(Khuyến nghị cho iOS)*: Bổ sung plugin Objective-C nhỏ (`Assets/Plugins/iOS/`) gọi `UIApplication.beginBackgroundTask` khi `OnApplicationPause(true)` để kịp hoàn tất HTTP `PUT /me/save` trước khi iOS đóng băng app.
- Xuất Xcode project $\rightarrow$ cấu hình Signing Team trong Xcode $\rightarrow$ chạy thử trên iPhone thật (hoặc TestFlight) qua HTTPS công khai (đáp ứng chuẩn **ATS** của Apple).
- Kiểm tra `SafeAreaFitter` trên màn hình iPhone có Dynamic Island / Tai thỏ và thanh Home Indicator ở cạnh dưới (đảm bảo Hotbar không bị che).

### 5. Kiểm thử tự động & Tài liệu
- Chạy `pytest tests -v` trong Docker (bổ sung test nếu thêm `saveVersion` hoặc refresh token).
- Chạy EditMode tests (`LightSouls.Account.Tests` trong `Assets/Tests/EditMode/Account/`), bổ sung test cho debounce & `saveVersion` nếu có.
- Cập nhật `Docs/AccountProfileIntegration.md`, `Docs/PlayerProfileCloudApi.md`, `Tools/PlayerProfileApi/README.md` và viết báo cáo nghiệm thu vào `Docs/Reports/2026-12-12_Khai_MobilePackaging_Report.md`.

---

## Tiêu chí hoàn thành

- Cài đặt và chơi được mượt mà trên máy Android thật (và iPhone nếu đã cấu hình Xcode/Signing) với cả 4 scene thật.
- Thoát app về Home (`OnApplicationPause`), mất mạng rồi có lại, hoặc chuyển Scene giữa `Game` / `Lobby` / `MainMenu` đều lưu và khôi phục đầy đủ **xu, vũ khí, trang bị và nguyên liệu** từ SQLite.
- Log runtime (`adb logcat` / Xcode console / `docker compose logs`) không chứa mật khẩu, Bearer token hay Adafruit IO Key.
- `EditorBuildSettings.asset`, `ProjectSettings.asset`, `.unity` và `.prefab` giữ định dạng `%YAML 1.1`, không lẫn thay đổi rác do Unity tự sinh.

---

## Bàn giao

- Code tối ưu Auto-Save mobile, cấu hình HTTPS/Docker/iOS plugin (nếu có), test `pytest` và EditMode.
- Tài liệu cập nhật + báo cáo nghiệm thu `Docs/Reports/2026-12-12_Khai_MobilePackaging_Report.md` kèm ảnh chụp chạy trên thiết bị thật (đã che thông tin nhạy cảm).
- Thông số cấu hình build (`baseUrl` mẫu, hướng dẫn bật LAN/Domain, ghi rõ máy Android/iOS đã test thực tế và những mục còn hạn chế).

---

## Ngoài phạm vi

Lưu tiến trình khi thiết bị hết pin tắt nguồn đột ngột trước khi kịp ghi local, đồng bộ đa thiết bị đồng thời theo thời gian thực (real-time multiplayer sync), phát hành chính thức lên Google Play Store / Apple App Store.
