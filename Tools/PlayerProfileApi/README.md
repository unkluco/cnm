# Light Souls — Player Profile Cloud API

Dịch vụ backend nhỏ gọn chạy trong Docker (FastAPI + SQLite + Caddy HTTPS + Adafruit IO) phục vụ đăng ký, đăng nhập và đồng bộ hồ sơ thống kê người chơi cho game **Light Souls**.

Xem tài liệu hợp đồng API & hướng dẫn tích hợp Unity chi tiết tại [PlayerProfileCloudApi.md](../../Docs/PlayerProfileCloudApi.md).

## 1. Cấu trúc thư mục

```text
Tools/PlayerProfileApi/
├── .env.example        # Biến môi trường mẫu (copy thành .env trước khi chạy)
├── .gitignore          # Bỏ qua .env, dữ liệu SQLite cục bộ, cache Python
├── Caddyfile           # Reverse proxy tự sinh chứng chỉ HTTPS cục bộ (cổng 8443)
├── Dockerfile          # Image Python 3.12 chạy FastAPI + Uvicorn (non-root)
├── compose.yaml        # Docker Compose (api + caddy + volume SQLite /data)
├── requirements.txt    # Danh sách thư viện Python
├── app/                # Mã nguồn FastAPI, Argon2id, JWT, SQLite, Adafruit IO client
└── tests/              # Kiểm thử tự động pytest
```

## 2. Cấu hình biến môi trường (`.env`)

Từ thư mục `Tools/PlayerProfileApi`:

```bash
cp .env.example .env
```

Mở `.env` và điền thông tin thật (không commit `.env` lên Git):
- `ADAFRUIT_IO_USERNAME`: tên tài khoản dịch vụ Adafruit IO.
- `ADAFRUIT_IO_KEY`: Active Key của Adafruit IO (`aio_...`).
- `JWT_SECRET` là khóa ký token đăng nhập. Dùng `python -c "import secrets; print(secrets.token_urlsafe(48))"` để tạo một giá trị riêng cho máy chủ.

## 3. Khởi chạy bằng Docker Compose

```bash
cd Tools/PlayerProfileApi
docker compose up --build
```

Sau khi container khởi động thành công:
- **HTTPS (khuyến nghị khi gọi qua mạng):** `https://localhost:8443` (chứng chỉ nội bộ tự ký bởi Caddy)
- **HTTP nội bộ / Swagger UI thử nhanh trên máy:** `http://127.0.0.1:8000/docs`
- **Health check:** `GET http://127.0.0.1:8000/health` hoặc `GET https://localhost:8443/health`

Khi test từ điện thoại, đặt `TLS_SITE` thành tên máy hoặc IP của máy chủ mà điện thoại sẽ gọi. Thiết bị cần tin cậy CA nội bộ của Caddy để xác thực HTTPS.

SQLite được lưu trên Docker volume `player_profile_data` (ánh xạ `/data/player_profiles.db`), nên khi tạo lại container (`docker compose up -d --force-recreate`), toàn bộ tài khoản và liên kết feed vẫn được giữ nguyên.

## 4. Chạy kiểm thử tự động

Có thể chạy test suite bằng container Docker vừa build:

```bash
docker compose run --rm --no-deps -v "$PWD/tests:/app/tests:ro" api pytest tests -v
```

## 5. Thử từ Unity và điện thoại

Do Caddy tạo chứng chỉ HTTPS nội bộ tự ký (`tls internal`), Unity Editor hoặc máy khác trong mạng LAN cần tin cậy root CA của Caddy (tuyệt đối không commit file `.crt` lên Git; `.gitignore` đã chặn `*.crt`).

### 5.1. Xuất root CA và intermediate CA của Caddy
Trong thư mục `Tools/PlayerProfileApi` khi container `caddy` đang chạy (volume `player_profile_caddy_data` ánh xạ `/data` trong container):

```bash
docker compose cp caddy:/data/caddy/pki/authorities/local/root.crt ./caddy-local-root.crt
docker compose cp caddy:/data/caddy/pki/authorities/local/intermediate.crt ./caddy-local-intermediate.crt
```

### 5.2. Cài root CA lên máy chạy Unity Editor
- **macOS:** Mở **Keychain Access** $\rightarrow$ chọn **System** (hoặc **login**) $\rightarrow$ kéo thả `caddy-local-root.crt` vào $\rightarrow$ mở chứng chỉ vừa thêm $\rightarrow$ mục **Trust** chọn **Always Trust**.
- **Windows:** Nháy đúp `caddy-local-root.crt` $\rightarrow$ **Install Certificate…** $\rightarrow$ **Local Machine** $\rightarrow$ **Place all certificates in the following store** $\rightarrow$ **Trusted Root Certification Authorities**.

### 5.3. Lấy vân tay SHA-256 (nếu dùng ghim chứng chỉ `CaddyPinnedCertificateHandler`)
```bash
openssl x509 -in caddy-local-root.crt -noout -fingerprint -sha256
```
Bỏ dấu `:` để lấy chuỗi 64 ký tự hex dán vào `pinnedRootCaSha256`, và dán **cả hai** chứng chỉ `caddy-local-root.crt` (trước) + `caddy-local-intermediate.crt` (sau) vào `pinnedRootCaPem` trong `Assets/ScriptableObjects/Account/Resources/ProfileApiConfig.asset` (chỉ áp dụng trong Editor & Development Build; trên iOS/Android thiết bị thật bắt buộc phải có cả intermediate CA để kiểm tra chuỗi ký). Hoặc trong Unity Editor chạy menu **`LightSouls > iOS > 1. Configure LAN HTTPS & Pin Caddy Root CA`** để tự điền.

### 5.4. Chạy với IP LAN để điện thoại cùng Wi-Fi gọi vào
1. Mở `Tools/PlayerProfileApi/.env`, đặt `TLS_SITE=<IP-LAN-của-máy>` (ví dụ `TLS_SITE=192.168.1.25`).
2. Tạo lại container Caddy để cấp chứng chỉ cho IP LAN đó:
   ```bash
   docker compose up -d --force-recreate caddy
   ```
3. Mở cổng tường lửa cho `HTTPS_PORT` (mặc định `8443`).
4. Từ máy khác trong cùng mạng LAN, kiểm tra kết nối bằng root CA vừa xuất:
   ```bash
   curl --cacert caddy-local-root.crt https://<IP-LAN>:8443/health
   ```
5. Trong Unity (`ProfileApiConfig.asset`), đổi `baseUrl` thành `https://<IP-LAN>:8443`.

### 5.5. Đối chiếu và dọn feed thử trên Adafruit IO
- Mỗi tài khoản có một feed riêng tư tên/khóa dạng `player-<16_hex>` (trùng `playerId`).
- Vào **Adafruit IO $\rightarrow$ Feeds $\rightarrow$ chọn feed `player-<16_hex>`** để xem điểm dữ liệu mới nhất (chuỗi JSON gồm `schemaVersion`, `playerId`, `displayName`, `stats`, `updatedAt`) và đối chiếu với màn Hồ sơ (`GET /me/profile`) trong game.
- Sau khi demo xong, có thể vào phần cài đặt của từng feed thử trên Adafruit IO để xóa feed cũ (hoặc gọi API `DELETE /api/v2/{username}/feeds/{feed_key}`).

