# Tích hợp Tài khoản & Hồ sơ Người chơi (`LightSouls.Account`)

- **Phụ trách:** Khải (`Khai810`)
- **Nhánh:** `feature/account-profile` $\rightarrow$ `develop`
- **Tài liệu liên quan:** [PlayerProfileCloudApi.md](PlayerProfileCloudApi.md) · [Conventions.md](Conventions.md) · [Tools/PlayerProfileApi/README.md](../Tools/PlayerProfileApi/README.md)

---

## 1. Kiến trúc & Thành phần

```text
Unity (LightSouls.Account) ⇄ Caddy HTTPS (:8443) ⇄ FastAPI + SQLite (:8000) ⇄ Adafruit IO (Private Feeds)
                                                           │
                                                           └─ bảng player_saves (xu, vật phẩm, nguyên liệu)
```

### 1.1. Quy tắc phụ thuộc Assembly
- `LightSouls.Account` (`Assets/Scripts/Account/LightSouls.Account.asmdef`): chỉ tham chiếu `LightSouls.Common`, `UnityEngine.UI`, `Unity.TextMeshPro`. **Không** tham chiếu `Combat`, `MapGeneration`, `Lobby`, `UI`.
- `LightSouls.Account.Editor` (`Assets/Scripts/Account/Editor/LightSouls.Account.Editor.asmdef`): editor-only, tạo config, prefab và Scene `AccountTest`.
- `LightSouls.Game` (`Assets/Scripts/Game/LightSouls.Game.asmdef`): tham chiếu `LightSouls.Account` (hoặc gọi gián tiếp qua `RunState`).
- `LightSouls.UI` (`Assets/Scripts/UI/`): **không** tham chiếu `LightSouls.Account`; giao tiếp hoàn toàn qua các sự kiện tĩnh của `LightSouls.Common.RunState`.

### 1.2. Danh sách Script, Prefab và Asset chính

| Nhóm | Thành phần | Vai trò |
| :--- | :--- | :--- |
| **Cấu hình** | `ProfileApiConfigSO` ([ProfileApiConfig.asset](../Assets/ScriptableObjects/Account/Resources/ProfileApiConfig.asset)) | Lưu `baseUrl` (mặc định `https://localhost:8443`), `requestTimeoutSeconds` (`10`), `pinnedRootCaSha256`, `pinnedRootCaPem`. |
| **Phiên đăng nhập** | `AccountSession` | Giữ `PlayerId`, `Username`, `DisplayName`, `AccessToken`, `ExpiresAtUtc` trong bộ nhớ. `IsLoggedIn` tự trả `false` khi token hết hạn. Chỉ lưu `username` gần nhất qua `PlayerPrefs`. |
| **Mạng & HTTPS** | `ProfileApiClient` (`IProfileApi`), `CaddyPinnedCertificateHandler` | Gọi `RegisterAsync`, `LoginAsync`, `GetProfileAsync`, `UpdateStatsAsync`, `GetSaveAsync`, `UpdateSaveAsync`. Tự ghim root CA Caddy (thuần C# ASN.1 DER + ECDSA P-256 trong `#if UNITY_EDITOR \|\| DEVELOPMENT_BUILD`) để tránh lỗi Mono macOS OID `1.2.840.10045.2.1`. |
| **Sổ cái thống kê** | `RunStatsLedger` | Lớp C# thuần giữ `baseline` và tổng mục tiêu chờ gửi theo `playerId` trong `PlayerPrefs` (`baseline + số liệu lượt`). |
| **Điều phối nền** | `AccountService` | Tự tạo (`[RuntimeInitializeOnLoadMethod]`) + `DontDestroyOnLoad`; nghe `RunState.RunEnded`, `RunState.SaveRequested`, `RunState.NewRunStarted`; thử lại tối đa 3 lần bằng `Task.Delay` (chạy được cả khi `Time.timeScale == 0`). |
| **Giao diện (UI)** | `AccountEntryButton`, `AccountPanelUI`, `AccountSyncBadgeUI`, `AccountValidator` | `UI_AccountEntryButton.prefab`, `UI_AccountPanel.prefab` (sort order 8, `SafeAreaFitter`, `BackButtonStack`), `Resources/UI_AccountSyncBadge.prefab` (sort order 22). |
| **Kiểm thử** | `AccountProfileTests.cs` (`LightSouls.Account.Tests`), `Assets/Scenes/AccountTest.unity` | Unit test EditMode và Scene thử riêng cho UI tài khoản. |

---

## 2. Luồng dữ liệu chi tiết

### 2.1. Đăng ký, Đăng nhập & Tải dữ liệu ban đầu (`AccountPanelUI` $\rightarrow$ `AccountService`)
1. `AccountValidator` kiểm tra đầu vào phía client trước khi gửi (`username` 3–32 ký tự `[A-Za-z0-9_.-]`, `password` 8–128 ký tự, `displayName` 1–40 ký tự).
2. Đăng ký gọi `POST /auth/register`. Đăng nhập gọi `POST /auth/login`.
3. Đăng nhập thành công:
   - `AccountSession.SetSession(...)` lưu token trong bộ nhớ và ghi nhớ `username` trong `PlayerPrefs`.
   - `AccountService.LoginAsync` gọi `GET /me/profile` để cập nhật `baseline` trong `RunStatsLedger`. Nếu trước đó còn thống kê chờ gửi trong `PlayerPrefs` cho đúng `playerId` đó, hệ thống gửi bù ngay (`PUT /me/stats`).
   - Đồng thời gọi `GET /me/save` để nạp bản lưu xu/đồ/nguyên liệu từ SQLite (`player_saves`). Nếu còn bản lưu chờ gửi theo `playerId` thì đồng bộ bù trước (`PUT /me/save`), ngược lại gọi `RunState.RestoreSavedRun(...)` nếu `hasSave == true`.

### 2.2. Ghi nhận kết thúc lượt & Thống kê Cloud (`RunState.EndRun` $\rightarrow$ `PUT /me/stats`)
1. `GameBootstrap.HandleWaveDefeated` gọi `RunState.RecordBossDefeat()` khi hạ boss.
2. `GameBootstrap.FinishGameDefeat` gọi `RunState.EndRun(RunEndReason.Defeat)` trước khi hiện màn Thua.
3. `SceneLoader.LoadMainMenu` gọi `RunState.EndRun(RunEndReason.Abandoned)`.
4. `RunState.EndRun` chụp `RunSummary`, bỏ qua nếu `DungeonsEntered == 0` hoặc đã phát trong lượt hiện tại (đảm bảo phát **đúng một lần mỗi lượt**). `RunState.Reset()` mở lại cờ cho lượt sau.
5. `AccountService.HandleRunEnded`:
   - Bỏ qua nếu chưa đăng nhập (`!AccountSession.IsLoggedIn`).
   - Cộng dồn qua `RunStatsLedger.RecordRunEnded(summary)` (tổng mục tiêu = `(chờ gửi nếu có ?? baseline) + số liệu lượt`, tăng `runsCompleted` +1).
   - Lưu phần chờ theo `playerId` vào `PlayerPrefs` và gọi `PUT /me/stats`.
   - Server tính `max(cũ, mới)` nên gửi lại sau lỗi mạng không bị cộng đôi.
   - Khi lỗi `retryable` (`429`, `503`, `504`, mất kết nối), `AccountService` tự thử lại dùng `Task.Delay` (thời gian thực). Nếu hết phiên (`401`), giữ phần chờ trong `PlayerPrefs` để gửi bù ở lần đăng nhập kế tiếp.
   - `AccountSyncBadgeUI` (Canvas sort order 22) tự hiển thị trạng thái: `"Đang lưu thống kê…"`, `"Đã lưu"`, hoặc `"Chưa lưu được, sẽ thử lại"`.

### 2.3. Lưu & Khôi phục Xu, Vật phẩm và Nguyên liệu (`RunState` $\leftrightarrow$ SQLite `/me/save`)
> Tính năng bổ sung theo yêu cầu thực tế khi ghép game (lưu trong bảng `player_saves` của SQLite trên Docker API, không ghi lên Adafruit IO để bảo toàn quota).

1. Khi người chơi chọn **Về menu chính** (`SceneLoader.LoadMainMenu`), về **Sảnh** (`SceneLoader.LoadLobby`) hoặc thua lượt (`GameBootstrap.FinishGameDefeat`), `RunState.RequestCloudSave()` chụp `Coins` và toàn bộ `RunState.InventorySlots` (gồm `hotbar/*`, `backpack/*`, `equip/*` và `material/*`) rồi phát `RunState.SaveRequested(RunSaveSnapshot)`.
2. `AccountService.HandleSaveRequested`:
   - Cập nhật ngay `LatestSave` trong RAM (để nếu người chơi bấm **Chơi** lại liền ngay sau đó vẫn có dữ liệu mới nhất).
   - Ghi bản chờ theo `playerId` vào `PlayerPrefs` và gọi `PUT /me/save` (huy hiệu hiện `"Đang lưu đồ & xu…"` / `"Đã lưu"`).
3. Khi bấm **Chơi** hoặc **Chơi lại** (`SceneLoader.StartNewRun`):
   - `RunState.Reset()` xóa dữ liệu tạm của ván cũ, sau đó gọi `RunState.NotifyNewRunStarting()`.
   - `AccountService.HandleNewRunStarted()` gọi `RunState.RestoreSavedRun(coins, records)` nếu `LatestSave.hasSave == true`.
   - Khi vào `Lobby`, `PlayerInventory.LoadFromRunState()` tra cứu từng `ItemId` qua [ItemDatabase.asset](../Assets/ScriptableObjects/Combat/Items/ItemDatabase.asset) và nạp lại đầy đủ xu, trang bị, vũ khí, vật phẩm tiêu hao và nguyên liệu.
   - **Lưu ý quan trọng:** Mọi vật phẩm và nguyên liệu cần lưu/khôi phục đều phải có mặt trong `ItemDatabase.asset` (109 item). Không chạy lại các builder thử nghiệm cũ ghi đè `ItemDatabase.asset` (như `InventoryPrototypeBuilder`).

---

## 3. Cấu hình `baseUrl` & Tin cậy chứng chỉ HTTPS

1. Mở `Assets/ScriptableObjects/Account/Resources/ProfileApiConfig.asset` trong Inspector:
   - `baseUrl`: mặc định `https://localhost:8443` khi chạy Docker trên cùng máy với Unity Editor. Khi thử trên điện thoại Android cùng Wi-Fi, đổi thành `https://<IP-LAN-của-máy-chạy-Docker>:8443` (và đặt `TLS_SITE=<IP-LAN>` trong `Tools/PlayerProfileApi/.env`).
   - `requestTimeoutSeconds`: mặc định `10` giây.
2. **Tin cậy chứng chỉ Caddy nội bộ (chọn 1 trong 2 cách, không chấp nhận mọi chứng chỉ):**
   - **Cách 1 (khuyến nghị trên macOS/Windows Editor):** Xuất `caddy-local-root.crt` từ container Caddy theo [`Tools/PlayerProfileApi/README.md`](../Tools/PlayerProfileApi/README.md) và cài tin cậy vào Keychain Access / Trusted Root Certification Authorities của hệ điều hành. Để trống `pinnedRootCaSha256`.
   - **Cách 2 (ghim chứng chỉ trong Editor & Development Build):** Điền `pinnedRootCaSha256` (64 ký tự hex SHA-256) và `pinnedRootCaPem` của `caddy-local-root.crt` vào `ProfileApiConfig.asset`. Lớp `CaddyPinnedCertificateHandler` (`#if UNITY_EDITOR || DEVELOPMENT_BUILD`) tự giải mã chuỗi X509 `leaf -> intermediate -> pinned root` bằng ECDSA P-256 thuần C#, không bị lỗi OID `1.2.840.10045.2.1` trên Mono macOS.
3. Trong `ProjectSettings/ProjectSettings.asset`: `insecureHttpOption` giữ nguyên `0` (chặn HTTP thường), `ForceInternetPermission` đặt thành `1` (`Require`).

---

## 4. Cách chạy thử & Kiểm thử

1. **Khởi chạy API Docker:** Làm theo [`Tools/PlayerProfileApi/README.md`](../Tools/PlayerProfileApi/README.md) và kiểm tra `GET https://localhost:8443/health` trả `"adafruitConfigured": true`.
2. **Test API tự động (`pytest`):**
   ```bash
   docker compose -f Tools/PlayerProfileApi/compose.yaml run --rm --no-deps \
     -v "$PWD/Tools/PlayerProfileApi/tests:/app/tests:ro" api pytest tests -v
   ```
3. **Test EditMode trong Unity:** Mở `Window > General > Test Runner > EditMode` và chạy toàn bộ test trong assembly `LightSouls.Account.Tests` ([AccountProfileTests.cs](../Assets/Tests/EditMode/Account/AccountProfileTests.cs)).
4. **Thử UI độc lập:** Mở Scene `Assets/Scenes/AccountTest.unity`, vào Play Mode (hoặc Device Simulator trên máy Android có tai thỏ xoay ngang) để thử đăng ký, đăng nhập, xem hồ sơ, kiểm tra thông báo lỗi tiếng Việt và nút Back (`BackButtonStack`).
5. **Thử luồng đầy đủ trong Game:** Mở `Assets/Scenes/MainMenu.unity` $\rightarrow$ bấm **TÀI KHOẢN** $\rightarrow$ đăng ký / đăng nhập $\rightarrow$ **Chơi** (`Lobby` $\rightarrow$ `Game`) $\rightarrow$ dọn phòng / nhặt đồ & nguyên liệu / hạ boss $\rightarrow$ thua hoặc bấm **Về menu chính** $\rightarrow$ kiểm tra huy hiệu `"Đã lưu"`, đối chiếu feed Adafruit IO và đăng nhập lại để xác nhận hồ sơ, xu, vật phẩm, nguyên liệu được khôi phục chính xác.

---

## 5. Giới hạn đã biết & Ngoài phạm vi

- **Giới hạn đã biết:**
  - Nếu người chơi tắt app đột ngột (force-kill / crash) giữa chừng khi chưa thua, chưa về sảnh và chưa bấm **Về menu chính**, thống kê và bản lưu xu/đồ của lượt đang dở đó chưa được gửi lên server.
  - Chỉ ghi nhớ `username` bằng `PlayerPrefs`; mở lại game cần đăng nhập lại vì `accessToken` chỉ giữ trong bộ nhớ (`AccountSession`).
  - Đấu trường AR (`ARArena`) không tính thống kê cloud trong đợt này (`DungeonsEntered == 0`).
  - Cần cài root CA của Caddy lên thiết bị Android hoặc dùng bản Development Build có điền `pinnedRootCaSha256` / `pinnedRootCaPem` nếu thử trên máy Android vật lý qua LAN.
- **Ngoài phạm vi đợt này:** Đổi mật khẩu, quên mật khẩu, đăng nhập mạng xã hội/bên thứ ba, bảng xếp hạng (leaderboard), tự động đăng nhập lại không cần mật khẩu sau khi tắt game.
