# Tài liệu API & Hợp đồng Dữ liệu: Hồ sơ Người chơi (Docker + Adafruit IO)

- **Phụ trách:** Khải (`Khai810`)
- **Nhánh:** `feature/player-profile-cloud`
- **Mã nguồn dịch vụ:** [`Tools/PlayerProfileApi/`](../Tools/PlayerProfileApi/)
- **Kiến trúc:** `Unity ⇄ API hồ sơ (FastAPI + SQLite + Caddy HTTPS trong Docker) ⇄ Adafruit IO`

---

## 1. Kiến trúc & Bảo mật

1. **Xác thực & Lưu tài khoản (SQLite trên Docker Volume):**
   - Mỗi tài khoản khi đăng ký được sinh một `playerId` ngẫu nhiên, duy nhất và ổn định (dạng `player-<16_hex>`), đồng thời dùng làm khóa feed riêng tư trên Adafruit IO.
   - Mật khẩu được băm tại API bằng **Argon2id** (`argon2-cffi`) với salt ngẫu nhiên riêng cho mỗi mật khẩu; không lưu mật khẩu thô.
   - Dữ liệu tài khoản lưu trong SQLite gắn với Docker volume `player_profile_data` (`/data/player_profiles.db`), đảm bảo tạo lại container vẫn đăng nhập lại được bình thường.
   - Đăng nhập cấp token JWT ký `HS256` có thời hạn (`ACCESS_TOKEN_TTL_SECONDS`, mặc định 3600 giây).
   - Giới hạn tần suất đăng nhập sai (`LOGIN_RATE_LIMIT_MAX_ATTEMPTS`, mặc định 5 lần trong 60 giây); khi sai tên đăng nhập hoặc sai mật khẩu chỉ trả thông báo chung `"Invalid username or password."`.
   - Bộ lọc log tự động che `Bearer token`, `aio_...`, `password` và `JWT_SECRET`.
2. **Lưu & Đọc thống kê trên Adafruit IO:**
   - Mỗi người chơi có một **feed riêng tư** (`visibility = "private"`) trên Adafruit IO với khóa feed khớp `playerId`.
   - Khi ghi (`PUT /me/stats`), API đọc bản mới nhất từ feed, lấy giá trị tích lũy không giảm (`max(cũ, mới)`) cho từng chỉ số để gửi lại cùng dữ liệu luôn cho ra cùng tổng (idempotent), tự gắn `playerId`, `displayName` từ tài khoản đã xác thực và tự ghi `updatedAt` (UTC ISO-8601), sau đó ghi lên Adafruit IO và chỉ trả thành công sau khi Adafruit IO xác nhận.
   - Khi đọc (`GET /me/profile`), API đọc bản mới nhất trực tiếp từ feed; tài khoản mới chưa có dữ liệu trả về 4 chỉ số bằng `0` và `updatedAt: null`.
   - Nếu Adafruit IO hết thời gian chờ hoặc quá giới hạn lượt gọi (`429`), API trả lỗi có cờ `retryable: true` để Unity thử lại sau.

---

## 2. Cấu hình & Chạy bằng Docker

### 2.1. Tạo biến môi trường `.env`
Từ thư mục [`Tools/PlayerProfileApi/`](../Tools/PlayerProfileApi/):

```bash
cp .env.example .env
```

Điền tối thiểu 3 biến thật trong `.env` (file `.env` đã được `.gitignore` loại trừ):

| Biến | Ý nghĩa | Ghi chú |
| --- | --- | --- |
| `ADAFRUIT_IO_USERNAME` | Tên tài khoản dịch vụ Adafruit IO | Bắt buộc để ghi/đọc cloud |
| `ADAFRUIT_IO_KEY` | Active Key Adafruit IO (`aio_...`) | Tuyệt đối không commit |
| `JWT_SECRET` | Khóa bí mật ký Bearer token | Chuỗi ngẫu nhiên $\ge 32$ ký tự |
| `ACCESS_TOKEN_TTL_SECONDS` | Thời hạn token (giây) | Mặc định `3600` |
| `HTTPS_PORT` | Cổng HTTPS qua Caddy | Mặc định `8443` |
| `API_PORT` | Cổng HTTP trên `127.0.0.1` | Mặc định `8000` |
| `TLS_SITE` | Tên host cho cert nội bộ Caddy | Mặc định `localhost` (đổi thành IP LAN nếu test từ điện thoại thật) |

### 2.2. Khởi chạy

```bash
cd Tools/PlayerProfileApi
docker compose up --build
```

- **Base URL cho Unity qua mạng (HTTPS)** là `https://<host>:8443`. Đặt `TLS_SITE` thành đúng tên máy hoặc IP trong URL và cài CA nội bộ của Caddy lên thiết bị kiểm thử. Trên máy chủ có thể dùng `https://localhost:8443` khi `TLS_SITE=localhost`.
- **Base URL thử nhanh nội bộ / Swagger UI** là `http://127.0.0.1:8000`. Swagger UI ở `/docs`.

---

## 3. Hợp đồng API & Mẫu JSON cho Unity

Mọi endpoint cần xác thực đều gửi kèm header:

```http
Authorization: Bearer <accessToken>
Content-Type: application/json
```

### 3.1. `GET /health`
Kiểm tra dịch vụ đang chạy và trạng thái cấu hình Adafruit IO.

**Response `200 OK`:**
```json
{
  "status": "ok",
  "service": "light-souls-player-profile-api",
  "version": "1.0.0",
  "adafruitConfigured": true,
  "timestamp": "2026-12-01T18:00:00+00:00"
}
```

### 3.2. `POST /auth/register`
Tạo tài khoản mới, băm mật khẩu Argon2id, sinh `playerId` ổn định và khởi tạo feed riêng tư trên Adafruit IO.

**Request:**
```json
{
  "username": "khai_hero",
  "password": "StrongPassword123!",
  "displayName": "Khải"
}
```
- `username` (`string`, 3–32 ký tự, `^[a-zA-Z0-9_.-]+$`, kiểm tra trùng không phân biệt hoa thường)
- `password` (`string`, 8–128 ký tự)
- `displayName` (`string`, 1–40 ký tự)

**Response `201 Created`:**
```json
{
  "playerId": "player-3a7f9c12e04b81d5",
  "username": "khai_hero",
  "displayName": "Khải",
  "feedKey": "player-3a7f9c12e04b81d5"
}
```

### 3.3. `POST /auth/login`
Xác thực tài khoản và cấp token Bearer có thời hạn.

**Request:**
```json
{
  "username": "khai_hero",
  "password": "StrongPassword123!"
}
```

**Response `200 OK`:**
```json
{
  "accessToken": "eyJhbGciOiJIUzI1NiIs...",
  "tokenType": "Bearer",
  "expiresAt": "2026-12-01T19:00:00+00:00",
  "expiresInSeconds": 3600,
  "player": {
    "playerId": "player-3a7f9c12e04b81d5",
    "username": "khai_hero",
    "displayName": "Khải"
  }
}
```

### 3.4. `GET /me/profile`
Tải hồ sơ và bản thống kê mới nhất của tài khoản đang đăng nhập (xác định từ Bearer token).

**Response `200 OK`:**
```json
{
  "schemaVersion": 1,
  "playerId": "player-3a7f9c12e04b81d5",
  "displayName": "Khải",
  "stats": {
    "runsCompleted": 3,
    "dungeonsEntered": 5,
    "combatRoomsCleared": 18,
    "bossesDefeated": 2
  },
  "updatedAt": "2026-12-01T18:15:30+00:00"
}
```
*(Nếu tài khoản mới chưa từng lưu, 4 trường trong `stats` trả về `0` và `updatedAt` là `null`.)*

### 3.5. `PUT /me/stats`
Lưu thống kê tích lũy của tài khoản đang đăng nhập lên Adafruit IO. Các trường đều là số nguyên không âm (`int >= 0`). Nếu client gửi nhầm hoặc giả mạo thêm `playerId` khác trong body, API vẫn bỏ qua và chỉ cập nhật đúng hồ sơ gắn với Bearer token.

**Request:**
```json
{
  "runsCompleted": 3,
  "dungeonsEntered": 5,
  "combatRoomsCleared": 18,
  "bossesDefeated": 2
}
```

**Response `200 OK`:** Trả về đúng cấu trúc `PlayerProfileResponse` như `GET /me/profile` sau khi Adafruit IO đã xác nhận lưu thành công.

### 3.6. `GET /me/save` (SQLite)
Tải trạng thái tiền xu, các món đồ (`hotbar`, `backpack`, `equip`) và túi nguyên liệu chế tạo (`material/...`) mới nhất đã lưu trong SQLite (`player_saves`) của tài khoản đang đăng nhập.

**Response `200 OK`:**
```json
{
  "schemaVersion": 1,
  "playerId": "player-3a7f9c12e04b81d5",
  "coins": 350,
  "inventorySlots": [
    { "slotKey": "hotbar/0", "itemId": "weapon.iron_sword", "count": 1 },
    { "slotKey": "equip/armor", "itemId": "armor.leather_vest", "count": 1 },
    { "slotKey": "material/material.iron_shard", "itemId": "material.iron_shard", "count": 7 }
  ],
  "hasSave": true,
  "saveVersion": 1,
  "updatedAt": "2026-12-11T10:35:00+00:00"
}
```
*(Tài khoản mới chưa từng lưu trả về `"hasSave": false`, `"saveVersion": 0`, `"coins": 0`, `"inventorySlots": []`.)*

### 3.7. `PUT /me/save` (SQLite)
Lưu tiền xu, toàn bộ vật phẩm và nguyên liệu chế tạo hiện tại vào bảng `player_saves` trong SQLite theo `player_id` từ Bearer token (không tốn quota Adafruit IO). Trường `saveVersion` (tùy chọn) dùng để chống ghi đè ngược khi có request cũ đến trễ; nếu máy chủ đang giữ phiên bản mới hơn sẽ trả `409 SAVE_VERSION_CONFLICT`.

**Request:**
```json
{
  "coins": 350,
  "inventorySlots": [
    { "slotKey": "hotbar/0", "itemId": "weapon.iron_sword", "count": 1 },
    { "slotKey": "equip/armor", "itemId": "armor.leather_vest", "count": 1 },
    { "slotKey": "material/material.iron_shard", "itemId": "material.iron_shard", "count": 7 }
  ],
  "saveVersion": 1
}
```

**Response `200 OK`:** Trả về cấu trúc `PlayerSaveResponse` với `saveVersion` đã tăng lên `+1`.

---

## 4. Tích hợp với `RunState` trong Unity

Luồng tích hợp chạy qua `LightSouls.Account.AccountService` lắng nghe sự kiện `RunState.RunEnded(RunSummary)`:
- Số hầm ngục đã vào lấy từ `RunState.DungeonsEntered` (ghi bởi `RunState.RecordDungeonEntry()`).
- Số phòng chiến đấu đã dọn lấy từ `RunState.CombatRoomsCleared` (ghi bởi `RunState.RecordCombatClear()`).
- Số boss đã hạ lấy từ `RunState.BossesDefeated` (ghi bởi `RunState.RecordBossDefeat()` trong `GameBootstrap.HandleWaveDefeated`).
- Khi thua (`GameBootstrap.FinishGameDefeat`) hoặc thoát về menu chính giữa lượt (`SceneLoader.LoadMainMenu`), hệ thống gọi `RunState.EndRun(RunEndReason)`. `RunState.EndRun` chụp `RunSummary`, bỏ qua nếu `DungeonsEntered == 0`, và chỉ phát `RunEnded` đúng một lần mỗi lượt.
- `RunStatsLedger` tính tổng mục tiêu (`baseline + số liệu của lượt`, `runsCompleted + 1`) và `AccountService` gửi `PUT /me/stats` một lần khi hết lượt.
- Không ghi cứng URL hay token trong code C#; cấu hình `baseUrl` qua `ProfileApiConfigSO` (`Assets/ScriptableObjects/Account/Resources/ProfileApiConfig.asset`).

---

## 5. Mã lỗi thường gặp

Mọi lỗi đều trả về JSON thống nhất để Unity parse được qua `ErrorResponse`:

```json
{
  "detail": "Thông báo lỗi",
  "error": {
    "code": "ERROR_CODE",
    "message": "Thông báo lỗi",
    "retryable": false
  }
}
```

| HTTP Status | `error.code` | `retryable` | Ý nghĩa |
| --- | --- | --- | --- |
| `401` | `INVALID_CREDENTIALS` | `false` | Sai tên đăng nhập hoặc mật khẩu (thông báo chung). |
| `401` | `MISSING_BEARER_TOKEN` / `INVALID_TOKEN` / `TOKEN_EXPIRED` | `false` | Thiếu token, token sai hoặc token đã hết hạn (cần đăng nhập lại). |
| `409` | `USERNAME_TAKEN` | `false` | Tên đăng nhập đã tồn tại khi gọi `/auth/register`. |
| `409` | `SAVE_VERSION_CONFLICT` | `false` | Bản lưu gửi lên có `saveVersion` cũ hơn bản đang lưu trên SQLite; client cần tải lại `GET /me/save`. |
| `422` | `HTTP_422` | `false` | Dữ liệu không hợp lệ (số âm, sai kiểu số nguyên, thiếu trường, mật khẩu < 8 ký tự). |
| `429` | `TOO_MANY_LOGIN_ATTEMPTS` | `true` | Đăng nhập sai quá số lần quy định; xem header `Retry-After`. |
| `429` | `ADAFRUIT_RATE_LIMITED` | `true` | Vượt giới hạn lượt gọi Adafruit IO; Unity nên thử lại sau ít giây. |
| `502` | `ADAFRUIT_AUTH_FAILED` | `false` | Key Adafruit IO của server bị từ chối. |
| `503` | `ADAFRUIT_NOT_CONFIGURED` | `false` | Server chưa điền `ADAFRUIT_IO_USERNAME` / `ADAFRUIT_IO_KEY`. |
| `503` | `ADAFRUIT_UNAVAILABLE` | `true` | Mất kết nối mạng tới Adafruit IO; dữ liệu chưa được lưu, cho phép thử lại. |
| `504` | `ADAFRUIT_TIMEOUT` | `true` | Hết thời gian chờ khi gọi Adafruit IO; cho phép thử lại. |

---

## 6. Kết quả kiểm thử & Minh chứng Demo

*(Mọi thông tin nhạy cảm như mật khẩu, chuỗi hash Argon2id, Bearer token và Adafruit IO Key đều đã được che khỏi log và minh chứng.)*

### 6.1. Kiểm thử tự động (`pytest tests -v`)
Chạy trong container Docker (`docker compose run --rm --no-deps -v "$PWD/tests:/app/tests:ro" api pytest tests -v`): **9/9 test pass**.

- `test_health_endpoint`: Xác nhận `/health` hoạt động và nhận diện cấu hình Adafruit IO.
- `test_register_argon2id_unique_salts_and_duplicate_check`: Kiểm tra hash `$argon2id$` với salt riêng cho từng tài khoản kể cả khi trùng mật khẩu; từ chối username trùng (`409 USERNAME_TAKEN`); tạo feed `private`.
- `test_login_generic_error_and_rate_limit`: Sai tên đăng nhập và sai mật khẩu đều trả cùng thông báo chung `"Invalid username or password."`; vượt ngưỡng thử sai trả `429 TOO_MANY_LOGIN_ATTEMPTS` kèm `Retry-After`.
- `test_expired_and_invalid_tokens`: Token hết hạn (`401 TOKEN_EXPIRED`), token sai và thiếu token đều bị từ chối.
- `test_independent_feeds_and_cross_account_isolation`: 2 tài khoản lưu 2 feed riêng tư độc lập; gửi token A kèm `playerId` của B vẫn chỉ thao tác trên hồ sơ A.
- `test_cumulative_stats_idempotency_and_validation`: Gửi lại cùng dữ liệu cho ra cùng tổng; gửi số nhỏ hơn không làm tụt tổng; số âm bị từ chối `422`.
- `test_adafruit_outage_returns_retryable_errors`: Giả lập timeout (`504`), mất kết nối (`503`) và giới hạn lượt gọi (`429`) từ Adafruit IO đều trả lỗi `retryable: true`.
- `test_sqlite_persistence_across_container_recreation`: Khởi tạo lại dịch vụ với cùng file SQLite vẫn đăng nhập và tải đúng dữ liệu từ cloud.
- `test_log_redaction_strips_sensitive_values`: Bộ lọc log che thành công Bearer token, `aio_...` và mật khẩu.

### 6.2. Kết quả kiểm thử thực tế với Docker Compose + HTTPS + Adafruit IO

- **Container đang chạy (`docker compose ps`):**
  - `light-souls-profile-api`: `Up (healthy)` trên cổng `8000`
  - `light-souls-profile-caddy`: `Up` phục vụ HTTPS trên cổng `8443`
- **Xác minh thực tế qua HTTPS (`https://localhost:8443`) và Adafruit IO:**
  - Tạo 2 tài khoản thử nghiệm (`demo_knight_147098` $\rightarrow$ `player-c8547df5c5374062`, `demo_ranger_147098` $\rightarrow$ `player-1f6ac12173ee43ec`).
  - Xác nhận 2 feed riêng tư (`visibility=private`) xuất hiện trên Adafruit IO với khóa feed khớp `playerId`.
  - Lưu dữ liệu cho tài khoản A (`runsCompleted: 3, dungeonsEntered: 5, combatRoomsCleared: 14, bossesDefeated: 2`) kèm `playerId` giả của B $\rightarrow$ chỉ hồ sơ A được cập nhật, B vẫn giữ `0`. Gửi lại cùng payload A thêm 1 lần $\rightarrow$ tổng giữ nguyên không đổi.
  - Lưu dữ liệu riêng cho tài khoản B (`runsCompleted: 1, dungeonsEntered: 2, combatRoomsCleared: 6, bossesDefeated: 0`).
  - Xác nhận đọc trực tiếp từ Adafruit IO và qua `GET /me/profile` trả về khớp hoàn toàn trên cả 2 feed độc lập.
  - Tạo lại container (`docker compose up -d --force-recreate api`) giữ nguyên volume `player_profile_data` $\rightarrow$ đăng nhập lại thành công cả 2 tài khoản và tải lại đúng thống kê từ Adafruit IO.
  - Kiểm tra log container xác nhận không chứa mật khẩu, hash, JWT token hay Adafruit IO Key.

### 6.3. Lệnh mẫu Demo bằng `curl`

```bash
# 1. Kiểm tra health qua HTTPS (dùng -k với chứng chỉ nội bộ tự ký khi test local)
curl -sk https://localhost:8443/health

# 2. Đăng ký tài khoản thử
curl -sk -X POST https://localhost:8443/auth/register \
  -H "Content-Type: application/json" \
  -d '{"username":"demo_user_1","password":"DemoPassword123!","displayName":"Demo Knight"}'

# 3. Đăng nhập lấy accessToken
curl -sk -X POST https://localhost:8443/auth/login \
  -H "Content-Type: application/json" \
  -d '{"username":"demo_user_1","password":"DemoPassword123!"}'

# 4. Lưu thống kê lên Adafruit IO
curl -sk -X PUT https://localhost:8443/me/stats \
  -H "Authorization: Bearer <ACCESS_TOKEN>" \
  -H "Content-Type: application/json" \
  -d '{"runsCompleted":3,"dungeonsEntered":5,"combatRoomsCleared":14,"bossesDefeated":2}'

# 5. Tải lại hồ sơ từ Adafruit IO
curl -sk https://localhost:8443/me/profile \
  -H "Authorization: Bearer <ACCESS_TOKEN>"
```

