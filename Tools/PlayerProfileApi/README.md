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
- `JWT_SECRET`: chuỗi bí mật ngẫu nhiên dài tối thiểu 32 ký tự để ký token đăng nhập.

## 3. Khởi chạy bằng Docker Compose

```bash
cd Tools/PlayerProfileApi
docker compose up --build
```

Sau khi container khởi động thành công:
- **HTTPS (khuyến nghị khi gọi qua mạng):** `https://localhost:8443` (chứng chỉ nội bộ tự ký bởi Caddy)
- **HTTP nội bộ / Swagger UI thử nhanh trên máy:** `http://localhost:8000/docs`
- **Health check:** `GET http://localhost:8000/health` hoặc `GET https://localhost:8443/health`

SQLite được lưu trên Docker volume `player_profile_data` (ánh xạ `/data/player_profiles.db`), nên khi tạo lại container (`docker compose up -d --force-recreate`), toàn bộ tài khoản và liên kết feed vẫn được giữ nguyên.

## 4. Chạy kiểm thử tự động

Có thể chạy test suite bằng container Docker vừa build:

```bash
docker compose run --rm --no-deps -v "$PWD/tests:/app/tests:ro" api pytest tests -v
```
