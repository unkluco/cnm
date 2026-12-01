# Khải — API hồ sơ người chơi trong Docker và Adafruit IO

- **Ngày giao việc** 01/12/2026
- **Hạn bàn giao** 22:00 ngày 02/12/2026 (giờ Việt Nam, UTC+7)
- **Nhánh thực hiện** `feature/player-profile-cloud`
- **PR bàn giao** `feature/player-profile-cloud` → `develop`

Toàn bộ code và commit của nhiệm vụ thực hiện trên **`feature/player-profile-cloud`**. Cập nhật từ `develop` trước khi mở PR để Kiệt duyệt và merge. Xem [quy ước Git của nhóm](../../Docs/Conventions.md).

## Mục tiêu

Xây API cho Light Souls để đăng ký, đăng nhập, lưu và tải hồ sơ thống kê của từng người chơi. API chạy trong Docker. Adafruit IO giữ bản thống kê mới nhất để demo được cả hai chiều ghi và đọc dữ liệu cloud.

`Unity ⇄ API hồ sơ chạy trong Docker ⇄ Adafruit IO`

Phần Khải bàn giao là API, cấu hình Docker và hợp đồng dữ liệu để nhóm nối màn hình Hồ sơ trong Unity. Dùng FastAPI và SQLite là một cách triển khai gọn cho demo nhóm.

## 1. Tài khoản và phân quyền

- API nhận `username`, `password` và `displayName` khi đăng ký. Sinh `playerId` ngẫu nhiên, ổn định cho từng tài khoản và kiểm tra tên đăng nhập trùng.
- Băm mật khẩu **tại API** bằng Argon2id với salt riêng cho mỗi mật khẩu, do thư viện đảm nhiệm. Lưu tên đăng nhập, mã người chơi và mật khẩu băm trong SQLite. Lưu SQLite trên Docker volume để tạo lại container vẫn đăng nhập được. [Hướng dẫn lưu mật khẩu của OWASP](https://cheatsheetseries.owasp.org/cheatsheets/Password_Storage_Cheat_Sheet.html)
- Đăng nhập đúng trả token có thời hạn. API xác định hồ sơ từ token trong `Authorization: Bearer …`. Mỗi người chỉ đọc và cập nhật hồ sơ của mình. Giới hạn lần thử đăng nhập và dùng thông báo chung khi thông tin đăng nhập sai.
- Dùng HTTPS khi API nhận đăng nhập qua mạng. Giữ log ở mức mã lỗi và thông tin phục vụ kiểm tra, với mật khẩu, hash, token và khóa Adafruit được loại khỏi log và ảnh demo.

## 2. Ghi và đọc hồ sơ trên Adafruit IO

- Tạo một feed riêng tư cho mỗi tài khoản demo, đặt khóa feed theo `playerId`. API tự quản lý liên kết giữa tài khoản và feed.
- Mỗi lần lưu gửi một bản thống kê JSON gọn chứa `schemaVersion`, `playerId`, `displayName`, `stats` và `updatedAt`. Chỉ số ban đầu gồm `runsCompleted` (lượt đã kết thúc), `dungeonsEntered` (hầm ngục đã vào), `combatRoomsCleared` (phòng chiến đấu đã dọn) và `bossesDefeated` (boss đã hạ).
- API nhận các số nguyên không âm dưới dạng **tổng tích lũy**. Gửi lại cùng dữ liệu cho ra cùng tổng. API lấy tên hiển thị và mã người chơi từ tài khoản đã xác thực và tự ghi thời điểm cập nhật.
- Khi tải hồ sơ, đọc giá trị mới nhất trực tiếp từ feed. Hồ sơ mới chưa có lần lưu bắt đầu với các chỉ số bằng 0. Chỉ báo lưu thành công sau khi Adafruit xác nhận. Nếu hết thời gian chờ hoặc gặp giới hạn lượt gọi, trả lỗi có thể thử lại. [API ghi và đọc feed của Adafruit IO](https://io.adafruit.com/api/docs/)
- Cấu hình tên tài khoản dịch vụ và khóa API Adafruit ở máy chạy container. Đặt cấu hình thật trong `.env` được Git bỏ qua hoặc kho bí mật. Cung cấp `.env.example` có giá trị mẫu và kiểm thử bằng 2–3 tài khoản game với feed thử nghiệm riêng tư.

## 3. Hợp đồng API để Unity gọi

| Endpoint | Hành vi |
| --- | --- |
| `GET /health` | Xác nhận dịch vụ đang chạy. |
| `POST /auth/register` | Tạo tài khoản từ `username`, `password`, `displayName` và trả `playerId`. |
| `POST /auth/login` | Kiểm tra đăng nhập, trả `accessToken` và thời điểm hết hạn. |
| `GET /me/profile` | Tải hồ sơ và thống kê mới nhất của tài khoản đã đăng nhập. |
| `PUT /me/stats` | Lưu bản thống kê của tài khoản đã đăng nhập lên Adafruit IO. |

Ghi rõ mẫu JSON gửi và nhận, kiểu dữ liệu, URL cấu hình cho Unity và mã lỗi thường gặp. Khi ghép Unity, số lần vào hầm ngục và phòng đã dọn có thể lấy từ [`RunState`](../../Assets/Scripts/Common/RunState.cs). Nhóm sẽ gọi lưu ở luồng kết thúc lượt.

## 4. Chạy và kiểm thử

- Có `Dockerfile`, `compose.yaml`, `.env.example` và Docker volume cho SQLite. Một thành viên khác có thể cấu hình tài khoản thử rồi chạy `docker compose up --build` theo hướng dẫn. [Docker volumes](https://docs.docker.com/engine/storage/volumes/)
- Thử đăng ký hai tài khoản có thống kê khác nhau, đăng nhập đúng và sai, dùng token hết hạn, tải/lưu bằng từng tài khoản và xác nhận hai feed độc lập. Dùng token A gửi kèm mã của B để xác nhận API vẫn chỉ cho phép thao tác trên hồ sơ A.
- Thử gửi lại cùng thống kê và xác nhận tổng vẫn giữ đúng. Thử mất kết nối Adafruit và kiểm tra thông báo lỗi. Tạo lại container với cùng volume rồi đăng nhập lại và tải được hồ sơ đã lưu trên cloud.
- Demo bằng Swagger UI hoặc lệnh mẫu. Cho thấy container đang chạy, thao tác lưu thành công, dữ liệu xuất hiện trong feed Adafruit IO và kết quả tải lại khớp với lần lưu.

## Bàn giao

- Mã API, cấu hình Docker, biến môi trường mẫu và hướng dẫn chạy từ đầu.
- Tài liệu endpoint và JSON mẫu để nhóm tích hợp vào Unity.
- Kết quả kiểm thử và ảnh hoặc clip demo đủ thấy container, luồng lưu/tải và hai hồ sơ độc lập. Dùng dữ liệu thử nghiệm trong minh chứng.
- PR về `develop` tóm tắt cách chạy, cách cấu hình Adafruit IO và các kết quả đã xác minh.
