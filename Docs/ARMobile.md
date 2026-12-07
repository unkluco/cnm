# Light Souls — Tabletop AR & Mobile Deployment (`feature/ar-mobile`)

Tài liệu mô tả kiến trúc, cách vận hành trên thiết bị Android (đặc biệt **Redmi Note 14 Pro+**) và quy trình kiểm thử chế độ **Đấu trường AR (`ARArena`)**.

---

## 1. Kiến trúc tổng thể

- **Assembly tách biệt:** `Assets/Scripts/AR/LightSouls.AR.asmdef` và `Assets/Scripts/AR/Editor/LightSouls.AR.Editor.asmdef` — không làm ảnh hưởng luồng `MainMenu -> Lobby -> Game` hiện có.
- **Scene riêng:** `Assets/Scenes/ARArena.unity` (đã thêm vào `EditorBuildSettings` ở cuối danh sách sau `MainMenu`, `Game`, `Lobby`). Trong `MainMenu`, `MainMenuController` tự thêm nút **ĐẤU TRƯỜNG AR** bên dưới nút **Chơi** khi `ARArena` có trong Build Settings.
- **Kỹ thuật giữ nguyên NavMesh & Combat (`ARTabletopMath` + `ARTabletopAnchorRig`):**
  - Đấu trường (`Room_Exit`, `Room_Large_Arena`, `Room_Lava_Arena`) giữ nguyên kích thước gốc `1 unit = 1m` tại `(0,0,0)` để `NavMeshSurface`, `PlayerMovement`, hitbox vũ khí, đạn và 5 Đại Thủ Vệ Boss hoạt động chính xác 100%.
  - Thay vì thu nhỏ prefab phòng, hệ thống **phóng đại `XROrigin` (`8x–55x`)** theo kích thước mặt phẳng quét được (`ARPlane.size`) và hệ số chỉnh tay của người chơi (`−` / `+`).
  - `PlayerMovement.CameraRelativeMovement` được bật riêng trong chế độ AR để joystick và hướng lướt luôn khớp hướng màn hình khi người chơi đi vòng quanh bàn.

---

## 2. Hỗ trợ ARCore + Fallback cho Redmi Note 14 Pro+

Một số biến thể khu vực của **Redmi Note 14 Pro+** chưa được Google chứng nhận ARCore chính thức dù cài được *Google Play Services for AR*. Để không bao giờ bị chặn cài đặt hoặc treo màn hình đen:

1. **Cài đặt `Optional`:** `ARCoreSettings.requirement = Optional` trong XR Plug-in Management và `OpenGLES3` đứng đầu danh sách Graphics API Android.
2. **Tự động chuyển chế độ trong `ARTabletopAnchorRig`:**
   - Khi khởi chạy, xin quyền `CAMERA` lúc runtime rồi kiểm tra `ARSession.CheckAvailability()`.
   - Nếu máy hỗ trợ **ARCore**: quét mặt bàn qua `ARPlaneManager`, chạm đặt `ARAnchor` via `ARRaycastManager`, đồng bộ ánh sáng phòng thật (`ARCameraManager.frameReceived` Light Estimation).
   - Nếu thiết bị báo `ARSessionState.Unsupported` hoặc không sẵn sàng sau `4.5s`: tự động chuyển sang **`CameraGyroFallback`** — bật `WebCamTexture` camera sau làm nền thực tế và dùng `AttitudeSensor` (Input System) để xoay góc nhìn quanh đấu trường trên bàn.

---

## 3. Tích hợp Deep Learning (`ViTTinyRune.onnx`) & Bảng Thông số

- Chế độ AR tái sử dụng toàn bộ `Combat_TouchControls`, `HotbarUI`, `BackpackUI` và ô vẽ cổ ngữ AI `RuneCastingHud` (`ViTTinyRune.onnx` qua `Unity.InferenceEngine`).
- Bấm nút **Thông số** ở góc trên phải để bật/tắt bảng đo trực tiếp trên điện thoại:
  - **FPS** hiện tại
  - **Chế độ AR** (`ARCore` hoặc `CameraGyroFallback`), số mặt phẳng quét được & kích thước (`m × m`), `XROrigin Scale`
  - **DL Backend** (`Gpu` / `Cpu`), ký hiệu nhận diện gần nhất, điểm cosine và **độ trễ inference (ms)**

---

## 4. Cài đặt & Test trên Redmi Note 14 Pro+

1. Mở **Settings > About phone** trên Redmi Note 14 Pro+, chạm 7 lần vào **OS version / MIUI/HyperOS version** để bật **Developer Options**.
2. Vào **Additional settings > Developer options**: bật **USB debugging** và **Install via USB** (HyperOS yêu cầu bật thêm mục này nếu cài qua `adb`).
3. Cắm cáp USB và cài APK vừa build:
   ```powershell
   & "C:\Program Files\Unity\Hub\Editor\6000.5.7f1\Editor\Unity.exe" # (nếu chưa có adb trên PATH, dùng adb trong AndroidPlayer\SDK\platform-tools)
   & "C:\Program Files\Unity\Hub\Editor\6000.5.7f1\Editor\Data\PlaybackEngines\AndroidPlayer\SDK\platform-tools\adb.exe" install -r "C:\LightSouls\cnm\Builds\Android\LightSouls-AR.apk"
   ```
4. Xem log runtime trực tiếp:
   ```powershell
   & "C:\Program Files\Unity\Hub\Editor\6000.5.7f1\Editor\Data\PlaybackEngines\AndroidPlayer\SDK\platform-tools\adb.exe" logcat -s Unity
   ```
5. Nếu muốn dựng lại scene/cấu hình XR hoặc build lại APK trong Unity Editor:
   - Menu **Light Souls > AR > Build AR Arena & Configure Android**
   - Menu **Light Souls > AR > Build Android APK**
