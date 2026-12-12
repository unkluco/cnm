# Hướng dẫn Đóng gói & Chạy Light Souls trên iOS (iPhone / Xcode + LAN Docker)

- **Nhánh:** `ios-mobile-packaging`
- **Tài liệu liên quan:** [AccountProfileIntegration.md](AccountProfileIntegration.md) · [PlayerProfileCloudApi.md](PlayerProfileCloudApi.md) · [Tools/PlayerProfileApi/README.md](../Tools/PlayerProfileApi/README.md)

---

## 1. Những gì đã chuẩn bị sẵn trong code

1. **Auto-Save & Chống mất dữ liệu trên iOS (`AccountService` + `IOSBackgroundTaskGuard`):**
   - `RunState` phát `InventoryChanged` và `CoinsChanged`; khi người chơi nhặt đồ, mua hàng, chế tạo hoặc đổi xu, `AccountService` lưu nháp cục bộ ngay và gom gửi lên `PUT /me/save` sau **2,5 giây** (`debounce`, chạy theo `Time.unscaledTime`).
   - Khi người chơi vuốt lên Home / khóa màn hình (`OnApplicationPause(true)` / `OnApplicationFocus(false)` trên mobile / `OnApplicationQuit()`), `AccountService` lập tức lưu `PlayerPrefs.Save()`, xin thời gian chạy nền từ iOS qua bridge Objective-C ([LightSoulsBackgroundSave.mm](../Assets/Plugins/iOS/LightSoulsBackgroundSave.mm)) và gửi `PUT /me/save` ngay trước khi iOS đóng băng app.
   - `player_saves` trên SQLite và `ProfileApiModels` hỗ trợ `saveVersion`: tăng dần mỗi lần lưu thành công và chặn ghi đè bản cũ (`409 SAVE_VERSION_CONFLICT`).
2. **Công cụ đóng gói iOS trong Unity Editor ([IOSPackagingUtility.cs](../Assets/Scripts/Account/Editor/IOSPackagingUtility.cs)):**
   - **`LightSouls > iOS > 1. Configure LAN HTTPS & Pin Caddy Root CA`**: tự dò IP LAN của máy Mac, lấy SHA-256 + ghép `caddy-local-root.crt` + `caddy-local-intermediate.crt` vào `ProfileApiConfig.asset`, đồng thời cập nhật `TLS_SITE=<IP-LAN>` trong `Tools/PlayerProfileApi/.env`.
   - **`LightSouls > iOS > 2. Reset ProfileApiConfig to Localhost (Before Commit)`**: trả `ProfileApiConfig.asset` về `https://localhost:8443` và xóa PEM cục bộ trước khi commit/PR.
   - **`LightSouls > iOS > 3. Prepare iOS PlayerSettings`**: đặt `IL2CPP`, `ARM64`, `iOS 15.0`, `NSCameraUsageDescription`, và giữ `insecureHttpOption = NotAllowed` (chuẩn ATS của Apple).
   - **`LightSouls > iOS > 4. Build iOS Xcode Project (Dev LAN)`**: xuất Xcode Project (`Builds/iOS/LightSouls-Xcode`) với cờ `Development` để `CaddyPinnedCertificateHandler` hoạt động trên iPhone.
   - **`IOSInfoPlistPostprocessor`**: tự động chèn `NSCameraUsageDescription` và `ITSAppUsesNonExemptEncryption = false` vào `Info.plist` sau khi xuất Xcode.

---

## 2. Yêu cầu cài đặt trên macOS (trước khi bấm Build iOS)

1. **Unity Hub:** Cài thêm module **iOS Build Support** cho phiên bản Unity `6000.5.7f1` (hiện máy mới có Android/Mac/WebGL, chưa có `iOSSupport`).
2. **Xcode:** Đã có Xcode 27.2 tại `/Applications/Xcode.app`; mở Xcode ít nhất 1 lần để chấp nhận license và cài iOS Platform SDK nếu được hỏi.
3. **Docker Desktop:** Container `light-souls-profile-api` và `light-souls-profile-caddy` đang chạy; máy Mac và iPhone dùng **cùng mạng Wi-Fi**.

---

## 3. Quy trình 6 bước chạy thử lên iPhone thật

1. Xuất đủ 2 file chứng chỉ Caddy (đã được `.gitignore`):
   ```bash
   cd Tools/PlayerProfileApi
   docker compose cp caddy:/data/caddy/pki/authorities/local/root.crt ./caddy-local-root.crt
   docker compose cp caddy:/data/caddy/pki/authorities/local/intermediate.crt ./caddy-local-intermediate.crt
   ```
2. Trong Unity Editor, chọn **`LightSouls > iOS > 1. Configure LAN HTTPS & Pin Caddy Root CA`**.
3. Khởi động lại Caddy để cấp chứng chỉ cho IP LAN mới (ví dụ `192.168.2.46`):
   ```bash
   docker compose -f Tools/PlayerProfileApi/compose.yaml up -d --force-recreate caddy
   ```
   Kiểm tra tường lửa macOS không chặn cổng `8443` (hoặc tạm thử `curl --cacert Tools/PlayerProfileApi/caddy-local-root.crt https://<IP-LAN>:8443/health`).
4. Trong Unity Editor, chọn **`LightSouls > iOS > 4. Build iOS Xcode Project (Dev LAN)`** $\rightarrow$ xuất ra `Builds/iOS/LightSouls-Xcode`.
5. Mở `Builds/iOS/LightSouls-Xcode/Unity-iPhone.xcodeproj` trong **Xcode**:
   - Chọn target **Unity-iPhone** $\rightarrow$ **Signing & Capabilities** $\rightarrow$ chọn **Team** (Apple ID miễn phí hoặc Apple Developer) và đặt **Bundle Identifier** duy nhất nếu cần.
   - Cắm iPhone qua USB, chọn thiết bị và bấm **Run (Cmd + R)**. (Lần đầu dùng Apple ID miễn phí cần vào **Cài đặt > Cài đặt chung > Quản lý VPN & Thiết bị** trên iPhone để **Tin cậy** chứng chỉ nhà phát triển).
6. Khi chuẩn bị commit/mở PR: chạy **`LightSouls > iOS > 2. Reset ProfileApiConfig to Localhost (Before Commit)`** để không đẩy IP LAN và nội dung PEM lên Git.

---

## 4. Lưu ý về `ARArena` và phát hành ngoài Wi-Fi (TestFlight)

- **Chế độ `ARArena` trên iOS:** `Packages/manifest.json` hiện chỉ cài `com.unity.xr.arcore` (cho Android). Nếu muốn chạy AR thật trên iPhone, cần nhóm trưởng cho phép cài thêm **`Apple ARKit XR Plugin` (`com.unity.xr.arkit`)** tương thích AR Foundation `6.7.1` và bật trong `XR Plug-in Management > iOS`. (Thông tin `NSCameraUsageDescription` đã được tự động thêm sẵn).
- **Khi phát hành qua 4G / TestFlight (Release build):** Đưa `Tools/PlayerProfileApi` lên VPS/Cloudflare Tunnel với tên miền HTTPS công khai (`Let's Encrypt`), điền `https://api.tenmien.com` vào `ProfileApiConfig.asset`, để trống `pinnedRootCa*` và bỏ cờ `Development` khi build.
