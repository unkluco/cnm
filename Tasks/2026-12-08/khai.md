# Khải — Tích hợp tài khoản và hồ sơ người chơi vào game (2026-12-08)

- **Ngày giao việc** 08/12/2026
- **Hạn bàn giao** 22:00 ngày 11/12/2026 (giờ Việt Nam, UTC+7)
- **Nhánh thực hiện** `feature/account-profile` (tách từ `develop` mới nhất)
- **PR bàn giao** `feature/account-profile` → `develop`

Toàn bộ code và commit của nhiệm vụ thực hiện trên **`feature/account-profile`**. Cập nhật từ `develop` trước khi mở PR để Kiệt duyệt và merge. Đọc trước: [`Docs/Conventions.md`](../../Docs/Conventions.md) (mục 1, 3, 4.4, 4.6, 4.9, 6, 7), [`Docs/PlayerProfileCloudApi.md`](../../Docs/PlayerProfileCloudApi.md) và [`Tools/PlayerProfileApi/README.md`](../../Tools/PlayerProfileApi/README.md).

## Mục tiêu

Người chơi đăng ký, đăng nhập, xem hồ sơ ngay trong game. Khi một lượt chơi kết thúc, thống kê của lượt đó được cộng dồn và lưu lên cloud. Sau đó chạy trọn luồng thật và có minh chứng:

`Unity ⇄ API hồ sơ (Docker: FastAPI + Caddy HTTPS) ⇄ Adafruit IO`

## Hiện trạng

**Đã xong** (đợt 2026-12-01, đã merge): API đăng ký, đăng nhập, `GET /me/profile`, `PUT /me/stats` chạy trong Docker. Bạn đã kiểm chứng bằng `curl` và Swagger rằng API ghi và đọc được feed Adafruit IO thật với hai tài khoản độc lập. `RunState` đã đếm `DungeonsEntered` và `CombatRoomsCleared`.

**Còn thiếu** (việc của đợt này):
- Unity chưa có màn đăng ký, đăng nhập, hồ sơ và chưa gọi API nào.
- `RunState` chưa đếm `BossesDefeated` và chưa có khái niệm "lượt chơi kết thúc" để gửi thống kê.
- Chưa ai chạy trọn luồng **Unity → Docker → Adafruit IO → tải lại hồ sơ trong game**. Đây là phần quan trọng nhất của đợt này.

## Ngoại lệ về quyền sửa file (chỉ cho đợt này)

Nhiệm vụ cần chạm vào vài file thuộc nhóm trưởng (mục 3, 5 và 6 của quy ước). Nhóm trưởng cho phép bạn sửa **đúng các file sau và chỉ phần ghi bên cạnh**; mọi file khác ngoài phạm vi vẫn theo quy ước. Tách các thay đổi này thành commit riêng, ghi rõ trong PR để Kiệt soát kỹ.

| File | Được sửa |
| :--- | :--- |
| `Assets/Scripts/Common/RunState.cs` | thêm `BossesDefeated`, `RecordBossDefeat()`, `RunEndReason`, `RunSummary`, `EndRun()`, `RunEnded`; không đổi tên hay xóa thành viên đang có |
| `Assets/Scripts/Game/GameBootstrap.cs` | hai chỗ gọi: ghi nhận boss và kết thúc lượt khi thua |
| `Assets/Scripts/Game/LightSouls.Game.asmdef` | thêm tham chiếu `LightSouls.Account` |
| `Assets/Scripts/UI/SceneLoader.cs` | `LoadMainMenu` gọi `RunState.EndRun(Abandoned)` |
| `Assets/Scenes/MainMenu.unity` | chỉ thêm prefab tài khoản và nút **Tài khoản**; mở Scene xong kiểm tra file vẫn là văn bản (`%YAML`) và `git diff` không có thay đổi lạ |
| `ProjectSettings/ProjectSettings.asset` | chỉ đặt Internet Access thành Require (xem bước 6); kiểm tra `git diff` không có thay đổi nào khác do Unity ghi lại |
| `Docs/Conventions.md` | thêm các mục ở bước 10 |

## Quyết định thiết kế (đã chốt; muốn đổi thì nhắn Kiệt trước)

1. **Không bắt buộc đăng nhập.** Chơi không tài khoản vẫn vào được `Lobby` và `Game` như hiện nay; chỉ khi đã đăng nhập mới lưu thống kê.
2. **Lượt chơi kết thúc** khi: (a) người chơi thua, hoặc (b) bấm **Về menu chính** giữa lượt. Chỉ tính khi đã vào ít nhất một ngục (`DungeonsEntered > 0`), nên đi `MainMenu → Lobby → MainMenu` không làm tăng `runsCompleted`. Tắt app đột ngột giữa lượt thì mất thống kê của lượt đó; ghi rõ vào tài liệu.
3. **Đấu trường AR không tính thống kê** trong đợt này.
4. **Mật khẩu không bao giờ được lưu.** Token chỉ giữ trong bộ nhớ; mở lại game phải đăng nhập lại. Chỉ cho phép ghi nhớ `username` bằng `PlayerPrefs`.
5. **API nhận tổng tích lũy tuyệt đối và lấy `max(cũ, mới)`**, nên client tính **tổng mục tiêu** (`baseline + số liệu của lượt`) rồi gửi. Không gửi số gia. Nhờ vậy gửi lại sau khi mất kết nối không bị cộng đôi.
6. **Chỉ lưu một lần khi hết lượt**, không lưu theo từng phòng, để tránh chạm giới hạn lượt gọi của Adafruit IO (gói miễn phí khoảng 30 điểm dữ liệu mỗi phút).

## Việc cần làm

### 1. Chuẩn bị

- Đóng Unity, `git fetch origin --prune`, tạo hoặc chuyển sang `feature/account-profile`, mở Unity `6000.5.7f1`, console không có lỗi.
- Chạy API trên máy bạn theo README (`cp .env.example .env`, điền khóa thử, `docker compose up --build`) để có server thật trước khi viết code. `GET /health` phải báo `adafruitConfigured: true`.
- Dọn các feed thử cũ (`demo_knight_…`, `demo_ranger_…`) để không nhầm với dữ liệu mới.

### 2. `Common`: đếm boss và sự kiện hết lượt

- `RunState.BossesDefeated` và `RunState.RecordBossDefeat()`. `Reset()` đặt về 0.
- Kiểu `RunEndReason` (`Defeat`, `Abandoned`) và struct `RunSummary` (`DungeonsEntered`, `CombatRoomsCleared`, `BossesDefeated`, `Reason`).
- `RunState.EndRun(RunEndReason)` và sự kiện `RunState.RunEnded(RunSummary)`:
  - Chụp số liệu **tại thời điểm gọi**, vì `Reset()` đưa bộ đếm về 0 ngay khi người chơi bấm Chơi lại.
  - Chỉ phát **một lần mỗi lượt** (gọi lần hai bị bỏ qua). Không phát khi `DungeonsEntered == 0`. `Reset()` mở lại cho lượt sau.
  - Gán `RunEnded = null` trong `ResetOnPlay()`, giống `CoinsChanged`, để tắt domain reload vẫn sạch.

### 3. Assembly mới `LightSouls.Account` (`Assets/Scripts/Account/`)

Tham chiếu `LightSouls.Common`, `UnityEngine.UI`, `Unity.TextMeshPro`; **không** tham chiếu `UI`, `Combat`, `MapGeneration`, `Lobby`. Không thêm package; dùng `JsonUtility` và `UnityWebRequest`.

- **`ProfileApiConfigSO`** (`Assets/ScriptableObjects/Account/`): `baseUrl` (mặc định `https://localhost:8443`), thời gian chờ mỗi yêu cầu. Không ghi cứng URL trong code.
- **`ProfileApiClient`**: `Register`, `Login`, `GetProfile`, `UpdateStats` đúng hợp đồng ở mục 3 của `PlayerProfileCloudApi.md`.
  - Kết quả gồm dữ liệu, `error.code`, `retryable` và `Retry-After` khi có.
  - Gửi `Authorization: Bearer …`. Không bao giờ ghi mật khẩu, token hay khóa vào `Debug.Log`.
  - Chọn cách tin chứng chỉ Caddy tự ký (xem bước 6) và ghi lại lựa chọn.
- **`AccountSession`** (tĩnh): `IsLoggedIn`, `PlayerId`, `Username`, `DisplayName`, token và `ExpiresAt` trong bộ nhớ, sự kiện `Changed`. Token hết hạn thì coi như chưa đăng nhập.
- **`RunStatsLedger`** (lớp C# thuần, không dính Unity để dễ thử):
  - Giữ `baseline` (tổng lấy từ `GET /me/profile` lúc đăng nhập hoặc lần lưu thành công gần nhất) và **tổng mục tiêu chờ gửi**.
  - Khi hết lượt: tổng mục tiêu = (tổng mục tiêu đang chờ, nếu có, nếu không thì `baseline`) + số liệu của lượt (`runsCompleted` +1).
  - Gửi thành công thì xóa phần chờ và cập nhật `baseline` bằng hồ sơ API trả về. Phần chờ lưu `PlayerPrefs` theo `playerId` (chỉ 4 số nguyên) để mất mạng hoặc tắt game vẫn còn.
- **`AccountService`**: object `DontDestroyOnLoad` tự dựng khi game khởi động (`[RuntimeInitializeOnLoadMethod]`, đăng ký sau `ResetOnPlay`), nghe `RunState.RunEnded`.
  - Chưa đăng nhập thì bỏ qua. Đã đăng nhập thì lưu; lỗi `retryable` thì tự thử lại vài lần có giãn cách; lỗi khác hoặc token hết hạn thì giữ phần chờ và gửi tiếp sau khi đăng nhập lại.
  - Chạy qua đổi Scene, kể cả khi `Time.timeScale = 0` (màn Thua): dùng thời gian thực, không dùng `WaitForSeconds`.
- Tách `IProfileApi` (giao diện của client) để thử logic bằng bản giả, không cần server.

### 4. Giao diện (prefab trong `Assets/Prefabs/Account/`, tiền tố `UI_`)

- **Đăng ký:** `username`, `password`, nhập lại mật khẩu, `displayName`. Kiểm tra phía client giống API: `username` 3–32 ký tự `[A-Za-z0-9_.-]`, `password` 8–128, `displayName` 1–40.
- **Đăng nhập:** `username`, `password`; ô mật khẩu dùng kiểu Password. Đăng nhập xong tự tải hồ sơ để lấy `baseline` và gửi phần chờ nếu có.
- **Hồ sơ:** tên hiển thị, `username`, 4 chỉ số, thời điểm cập nhật (`null` hiện là "Chưa có dữ liệu"), nút **Tải lại** (luôn gọi `GET /me/profile`, không đọc bản lưu tạm), nút **Đăng xuất**.
- **Thông báo lỗi tiếng Việt** theo `error.code` (bảng mục 5 của `PlayerProfileCloudApi.md`): sai thông tin, tên trùng, quá số lần thử (kèm thời gian chờ), mất kết nối, hết thời gian, token hết hạn. Lỗi `retryable` có nút **Thử lại**.
- **Huy hiệu trạng thái lưu** nhỏ, hiện sau khi hết lượt: "Đang lưu thống kê…", "Đã lưu", "Chưa lưu được, sẽ thử lại". Canvas sort order 22 (trên màn Thua).
- **Menu chính:** nút **Tài khoản** (`AccountEntryButton` trong assembly Account, không sửa `MainMenuController`) và dòng "Xin chào, <tên>" hoặc "Chưa đăng nhập".
- Theo mục 1 và 4.9 của quy ước: nút cao tối thiểu 96 px, nội dung sát cạnh nằm trong `SafeAreaFitter`, nút Back đóng bảng qua `BackButtonStack.Push/Remove`, bảng đè lên màn chơi dùng Canvas sort order 8. Thử bàn phím ảo trong Device Simulator.
- Thử giao diện trước trong Scene thử riêng `AccountTest` (`Assets/Scenes/AccountTest/`), rồi mới đặt vào `MainMenu`.

### 5. Nối vào luồng chơi

- `GameBootstrap.HandleWaveDefeated`: khi `defeatedBoss.HasValue` gọi `RunState.RecordBossDefeat()`.
- `GameBootstrap.FinishGameDefeat`: gọi `RunState.EndRun(RunEndReason.Defeat)` trước khi hiện `ShowDefeat()`.
- `SceneLoader.LoadMainMenu`: gọi `RunState.EndRun(RunEndReason.Abandoned)`. Lệnh này không làm gì nếu lượt đã kết thúc (thua rồi mới về menu) hoặc chưa vào ngục (kể cả khi thoát từ đấu trường AR).
- Đặt prefab và nút **Tài khoản** vào `MainMenu` theo bảng ngoại lệ.

### 6. Android và HTTPS

- `insecureHttpOption` đang là `0` (không cho HTTP thường). **Giữ nguyên** và dùng HTTPS qua Caddy; không bật Always Allowed.
- `ForceInternetPermission` đang là `0`. Đặt Internet Access thành **Require** để bản build Android chắc chắn có quyền mạng.
- Hiện chỉ cổng HTTPS của Caddy (`8443`) mở ra ngoài máy; cổng HTTP `8000` chỉ nghe trên `127.0.0.1`. Caddy dùng chứng chỉ nội bộ nên Unity (Editor và điện thoại) phải tin được nó. Chọn một cách và ghi vào tài liệu:
  - **Cài root CA của Caddy** lên máy thử. Điện thoại Android có thể không tin CA người dùng tự cài cho app, nên cần thử trên máy thật.
  - **`CertificateHandler` riêng ghim đúng root CA** của Caddy, chỉ biên dịch trong Editor và Development Build. Tuyệt đối không viết bộ xử lý "chấp nhận mọi chứng chỉ".
- Điện thoại không gọi được `localhost`: đặt `baseUrl` thành `https://<IP LAN máy chạy Docker>:8443` và `TLS_SITE` trong `.env` khớp IP đó, tạo lại container, mở tường lửa cho cổng `HTTPS_PORT`.

### 7. Tài liệu môi trường cho API

Thêm mục **"Thử từ Unity và điện thoại"** vào `Tools/PlayerProfileApi/README.md` để người khác chạy được từ đầu:
- Cách xuất root CA của Caddy, ví dụ `docker compose cp caddy:/data/caddy/pki/authorities/local/root.crt ./caddy-local-root.crt`. Kiểm tra đường dẫn thật trong container rồi ghi đúng. File này không commit: thêm vào `.gitignore` của thư mục.
- Cách cài root CA trên Windows và macOS (Keychain Access trên Mac) để Unity Editor gọi được `https://localhost:8443`.
- Cách chạy với IP LAN (`TLS_SITE=<IP LAN>`), kiểm tra bằng `curl --cacert caddy-local-root.crt https://<IP LAN>:8443/health` từ máy khác trong cùng mạng.
- Cách lấy vân tay SHA-256 của root CA nếu dùng cách ghim chứng chỉ.
- Cách xem điểm dữ liệu mới nhất của feed `player-<16_hex>` trên Adafruit IO để đối chiếu với `GET /me/profile`, và cách xóa feed thử sau khi demo.
- Nếu trong lúc ghép thấy hợp đồng API thiếu gì (ví dụ cần mã lượt chơi để chống cộng đôi), sửa API trên chính nhánh này: **không đổi tên hay xóa** endpoint, trường JSON và `error.code` đang có, chỉ thêm; cập nhật `Docs/PlayerProfileCloudApi.md`, thêm test và chạy lại `pytest`.

### 8. Chạy trọn luồng Unity → Docker → Adafruit IO → tải lại hồ sơ

Đây là minh chứng chính của đợt này. Làm trên **server thật và feed Adafruit IO thật** (dữ liệu thử nghiệm), không dùng bản giả.

1. API đang chạy (`docker compose ps` thấy `light-souls-profile-api` và `light-souls-profile-caddy`), `GET /health` báo `adafruitConfigured: true`.
2. Trong game (Editor trước, sau đó máy Android nếu thử được): **đăng ký tài khoản A → đăng nhập → Chơi → vào ngục → dọn vài phòng → thua**. Huy hiệu chuyển sang "Đã lưu".
3. Mở feed của A trên Adafruit IO: có điểm dữ liệu mới, 4 chỉ số khớp số liệu của lượt cộng với `baseline`.
4. **Tải lại hồ sơ:** thoát game hẳn, chạy `docker compose up -d --force-recreate api` (giữ volume), mở lại game, đăng nhập A, mở Hồ sơ. Số liệu phải khớp feed. Xóa `PlayerPrefs` trước bước này để chắc chắn số đến từ cloud, không phải bản lưu tạm.
5. Chơi thêm một lượt có hạ boss rồi về menu chính giữa lượt: kiểm tra `bossesDefeated` tăng và tổng cộng dồn đúng. Muốn rút gọn đường tới boss thì dùng code thử đặt trong `Testing/`, không đưa vào Scene `Game`.
6. Đăng ký tài khoản B, chơi một lượt khác: hai feed độc lập, hồ sơ A không đổi.
7. **Lỗi:**
   - Dừng container API, thua một lượt: hiện "Chưa lưu được", phần chờ còn trong máy. Bật lại API, đăng nhập lại: lưu thành công và **tổng không bị cộng đôi**.
   - Mô phỏng mất phản hồi sau khi API đã ghi (dừng ngay sau khi nhận): gửi lại vẫn ra cùng tổng.
   - Sai mật khẩu, trùng `username`, token hết hạn (đặt `ACCESS_TOKEN_TTL_SECONDS` ngắn khi thử) và vượt số lần đăng nhập sai: mỗi trường hợp hiện đúng thông báo.
8. Mở Console và log container: không có mật khẩu, hash, token hay khóa Adafruit.

### 9. Kiểm thử tự động

- EditMode (`Assets/Tests/EditMode/`, asmdef riêng, test framework đã có trong `manifest.json`): `RunStatsLedger` (gửi lại không cộng đôi, nhiều lượt chờ cộng đúng, phần chờ tách theo `playerId`) và `RunState.EndRun` (một lần mỗi lượt, bỏ qua khi chưa vào ngục, `Reset()` mở lại).
- Chạy `pytest` của API nếu sửa gì phía API.

### 10. Tài liệu và quy ước

- Cập nhật [`Docs/Conventions.md`](../../Docs/Conventions.md) trong cùng PR: thêm `Account` vào bảng mục 3 và quy tắc tham chiếu (chỉ tham chiếu `Common`; `Game` được tham chiếu nó), các thành viên mới của `RunState` ở mục 4.6, mục 4.10 "Tài khoản và thống kê" (khi nào lưu, quyết định 1–6 ở trên), dòng Canvas sort order 22.
- Viết `Docs/AccountProfileIntegration.md`: luồng dữ liệu, cách cấu hình `baseUrl`, cách chạy thử, giới hạn đã biết.
- Sửa mục 4 của `Docs/PlayerProfileCloudApi.md` cho khớp `RunState.BossesDefeated` và `RunState.EndRun`.

## Tiêu chí hoàn thành

- Đăng ký, đăng nhập, xem hồ sơ, đăng xuất hoạt động trong game; chơi không tài khoản vẫn bình thường.
- Hết lượt (thua hoặc về menu chính giữa lượt) thì thống kê được lưu lên Adafruit IO đúng một lần, tổng đúng.
- Sau khi tạo lại container và mở lại game, Hồ sơ hiện đúng số liệu đọc từ cloud.
- Lỗi mạng không làm mất hay cộng đôi thống kê.
- Người khác làm theo README chạy được API từ đầu.
- Console không có lỗi; không có file ngoài phạm vi và bảng ngoại lệ; Scene và prefab không bị lưu nhị phân.

## Bàn giao

- Code, prefab, Scene `MainMenu` và `AccountTest`, test EditMode.
- Tài liệu ở bước 7 và 10.
- Báo cáo thử trong PR: bảng số liệu từng lượt của A và B (số trước, số của lượt, số kỳ vọng, số trên feed, số hiện trong game), ảnh feed Adafruit IO (đã che khóa), ảnh hoặc clip thấy container đang chạy và luồng đăng ký → chơi → lưu → tải lại. Dùng dữ liệu thử nghiệm; không đưa khóa Adafruit, token hay file chứng chỉ vào PR hoặc ảnh.
- Ghi rõ phần nào còn tạm thời hoặc chưa làm, và đã thử trên máy Android thật hay chưa.

## Ngoài phạm vi

Đổi mật khẩu, quên mật khẩu, đăng nhập bằng dịch vụ ngoài, tính thống kê cho đấu trường AR, bảng xếp hạng, đồng bộ xu và túi đồ lên cloud, ghi nhớ đăng nhập sau khi tắt game.
