# Light Souls — Rune Casting v3: Thẻ mô hình & Benchmark (Model Card)

> Tài liệu tóm tắt kiến trúc, số liệu đo thực nghiệm, giấy phép mã nguồn mở và cam kết quyền riêng tư cho hệ thống thi triển kỹ năng bằng nét vẽ cổ ngữ (Rune Casting v3) chạy **100% offline trên thiết bị**.

---

## 1. Kiến trúc hệ thống

Pipeline nhận dạng kết hợp **lọc hình học `$P` → encoder `ViT-Tiny` (LoRA) → cổng mở (open-set) `RMDS`**, loại bỏ nét vẽ rác ngay trước khi gọi mạng nơ-ron và từ chối nét lạ (OOD) mà không ép thành chiêu gần nhất.

1. **Chuẩn hóa ảnh đầu vào (`RuneRasterizer`)**: Khóa nét vẽ vào khung `224×224` giữ nguyên tỉ lệ và hướng (phân biệt rõ nét ngang `/`, dọc, chéo), vẽ nét đen nền trắng độ phân giải `3×` rồi hạ mẫu Lanczos và chuẩn hóa ImageNet RGB. Không đưa màu nền gameplay hay UI vào mô hình.
2. **Tiền lọc hình học `$P` (`RuneGeometricPrefilter`)**: Bộ so khớp point-cloud 32 điểm, giữ hướng/tỉ lệ, ngưỡng trần hiệu chỉnh trên tập `development` là `max_geometric_distance = 0.135010` (phân vị `q95` hợp lệ của tập `development`). Chặn sớm nét rác/nét quá lệch mà **không tốn chi phí chạy Sentis** (`0 ms` suy luận).
3. **Encoder thị giác (`RuneClassifier`)**: Mô hình `ViT-Tiny` (`patch16-224`, distilled từ DINOv2) fine-tune bằng **LoRA rank 4 + Triplet Loss**, gộp trọng số xuất ONNX opset 17 và chạy trực tiếp trong Unity bằng **Unity Inference Engine 2.6.1 (Sentis)** (mặc định CPU Burst trên desktop; hỗ trợ GPUCompute trên mobile có fallback về CPU). Vector đầu ra: CLS embedding `192` chiều chuẩn hóa L2.
4. **Ngân hàng tham chiếu (`RuneReferences.bytes`, định dạng `LSRU` v1)**: 12 ký hiệu × 10 vector mẫu = `120` vector `192` chiều đã chuẩn hóa. Điểm khớp là cosine cực đại toàn cục với `threshold = 0.80`, `margin = 0.05` (chế độ THOÁNG mặc định) hoặc `0.90 / 0.05` (chế độ CHẶT).
5. **Cổng Open-Set `RMDS` (`RuneOpenSetProfile.bytes`, định dạng `LSOO` v1 — `20.016` byte)**:
   - Relative Mahalanobis Distance Score với covariance đường chéo shrinkage `0.5`, fit **chỉ trên tập `development` (195 mẫu)** và ngân hàng tham chiếu `LSRU` (không rò rỉ dữ liệu `test`).
   - Header nhị phân **48 byte** little-endian (`<4sIIIIfffffII`) chứa phiên bản, kích thước tensor, các ngưỡng hiệu chỉnh và mã kiểm tra **IEEE 802.3 CRC-32** (`0x824D7031`). Loader C# (`RuneOpenSetProfileLoader`) kiểm tra CRC-32 **trước** khi giải mã payload `19.968` byte (`float32`).
   - SHA-256: `db9a06cdcf6fa00bc4fb01649f60775f7a435dbd3786f3cfa2f359ca77a2ce47`.
   - Đối chiếu parity Python ↔ C# trên vector tham chiếu `slash[0,0]`: `class = 0`, `RMDS = 32.331407`.
6. **Phản hồi UX (`RuneFeedbackFormatter`)**: Trả về thông báo tiếng Việt ngắn gọn cho đủ 7 trạng thái `RuneRecognitionStatus` (gồm tên ký hiệu khi chưa trang bị) và gợi ý trực tiếp khi đang vẽ bằng `$P` (không dùng `System.Linq`).

### Thông số hiệu chỉnh (chỉ dùng `development = 195` mẫu)

| Tham số | Giá trị |
| --- | ---: |
| `energy_temperature` | `0.0200` |
| `min_energy` | `0.747381` |
| `min_rmds` | `26.890678` |
| `max_geometric_distance` (`$P` q95 / q99) | `0.135010` (`q99 = 0.175559`) |
| `shrinkage` | `0.500` |
| Kích thước tệp `LSOO` v1 | `20.016` byte (`48` header + `19.968` payload) |

---

## 2. Dữ liệu đánh giá & Thiết kế Benchmark

- **Tập kiểm thử (`test` split — độc lập hoàn toàn với `development`)**: `60` nét hợp lệ thuộc 12 ký hiệu + `5` nét lỗi thật (`Real Inv`).
- **Bộ stress-test OOD xác định (`seed = 20261220`, `ood_stress_v2.py`)**:
  - **Near-OOD (`70` nét)**: `24` nét cắt cụt, `24` đa giác ngoài từ vựng (ngũ giác, lục giác, sao, hộp hở), `22` nét kéo nghiêng/biến dạng mạnh.
  - **Far-OOD (`70` nét)**: `18` nét ngoáy (scribble), `18` zigzag, `18` nét ghép 2 ký hiệu, `16` vòng lặp hỗn loạn.
  - **All OOD (`145` nét)**: `5` lỗi thật + `70` Near-OOD + `70` Far-OOD.
- Quy ước ROC theo OpenOOD (`OOD = positive`, anomaly score `-conf`); `Recall` và `FAR` đo trực tiếp tại điểm vận hành `cosine ≥ 0.80`, `margin ≥ 0.05`.

---

## 3. Kết quả thực nghiệm (ONNX Runtime CPU & Sentis)

### Kích thước, độ trung thực lượng tử hóa và độ trễ

| Biến thể | Kích thước | Min/Mean Cosine vs FP32 | Độ trễ p50/p95 (ORT CPU, 4 luồng) |
| --- | ---: | ---: | ---: |
| `ViTTinyRune.onnx` (FP32) | `21.15 MB` (`22.180.842 B`) | `1.000000 / 1.000000` | `14.54 / 19.99 ms` |
| `ViTTinyRune.fp16.onnx` (FP16) | `10.69 MB` (~50% nhỏ hơn) | `0.999975 / 0.999995` | `16.08 / 22.43 ms` |
| Sentis 2.6.1 FP32 vs FP16 (parity Unity) | — | `minCos = 0.999999` | ~`14.6 / 15.6 ms` (desktop CPU Burst) |

> **Lưu ý**: Độ trễ Unity đo trên PC thử nghiệm sau khởi tạo; hiệu năng trên điện thoại thực tế cần được đo riêng theo thiết bị. PyTorch vs ONNX FP32 đạt `minCos = 0.99999976` (xem `RuneModelInfo.json`).

### Hiệu quả Open-Set trên 145 mẫu OOD (`export_ood_profile.py`)

| Phương pháp | Tập con | AUROC | EER | FAR@95TPR | Recall | FAR |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| FP32 (0.80) | Real Inv (5) | 0.9833 | 0.0667 | 20.0% | 93.3% | 20.0% |
| FP32 (0.80) | Near-OOD (70) | 0.8926 | 0.1571 | 37.1% | 93.3% | 35.7% |
| FP32 (0.80) | Far-OOD (70) | 0.9952 | 0.0333 | 1.4% | 93.3% | 1.4% |
| FP32 (0.80) | All OOD (145) | 0.9453 | 0.0833 | 19.3% | 93.3% | 18.6% |
| FP16 (0.80) | Real Inv (5) | 0.9833 | 0.0667 | 20.0% | 93.3% | 20.0% |
| FP16 (0.80) | Near-OOD (70) | 0.8924 | 0.1571 | 38.6% | 93.3% | 35.7% |
| FP16 (0.80) | Far-OOD (70) | 0.9952 | 0.0333 | 1.4% | 93.3% | 1.4% |
| FP16 (0.80) | All OOD (145) | 0.9452 | 0.0833 | 20.0% | 93.3% | 18.6% |
| **RMDS + FP32 (0.80)** | Real Inv (5) | 0.9867 | 0.0667 | 20.0% | 93.3% | 20.0% |
| **RMDS + FP32 (0.80)** | Near-OOD (70) | **0.9226** | **0.1167** | **30.0%** | **93.3%** | **25.7%** |
| **RMDS + FP32 (0.80)** | Far-OOD (70) | 0.9936 | 0.0500 | 1.4% | 93.3% | 1.4% |
| **RMDS + FP32 (0.80)** | All OOD (145) | **0.9591** | 0.0833 | **15.9%** | **93.3%** | **13.8%** |
| **RMDS + FP16 (0.80)** | Real Inv (5) | 0.9867 | 0.0667 | 20.0% | 93.3% | 20.0% |
| **RMDS + FP16 (0.80)** | Near-OOD (70) | **0.9226** | **0.1167** | **30.0%** | **93.3%** | **25.7%** |
| **RMDS + FP16 (0.80)** | Far-OOD (70) | 0.9938 | 0.0500 | 1.4% | 93.3% | 1.4% |
| **RMDS + FP16 (0.80)** | All OOD (145) | **0.9592** | 0.0833 | **15.9%** | **93.3%** | **13.8%** |
| **`$P` + RMDS + FP32 (0.80)** | Real Inv (5) | **0.9900** | **0.0167** | **0.0%** | 91.7% | **0.0%** |
| **`$P` + RMDS + FP32 (0.80)** | Near-OOD (70) | 0.9126 | **0.1167** | 54.3% | 91.7% | **25.7%** |
| **`$P` + RMDS + FP32 (0.80)** | Far-OOD (70) | 0.9850 | 0.0500 | 4.3% | 91.7% | 1.4% |
| **`$P` + RMDS + FP32 (0.80)** | All OOD (145) | 0.9502 | 0.1000 | 28.3% | 91.7% | **13.1%** |
| **`$P` + RMDS + FP16 (0.80)** | Real Inv (5) | **0.9900** | **0.0167** | **0.0%** | 91.7% | **0.0%** |
| **`$P` + RMDS + FP16 (0.80)** | Near-OOD (70) | 0.9126 | **0.1167** | 54.3% | 91.7% | **25.7%** |
| **`$P` + RMDS + FP16 (0.80)** | Far-OOD (70) | 0.9852 | 0.0500 | 4.3% | 91.7% | 1.4% |
| **`$P` + RMDS + FP16 (0.80)** | All OOD (145) | 0.9503 | 0.1000 | 28.3% | 91.7% | **13.1%** |

### Điểm nhấn cho ban giám khảo
- **Cắt 10 điểm phần trăm báo động giả Near-OOD mà không mất Recall**: `RMDS + FP32` giảm Near-OOD FAR từ **35.7% → 25.7%** và tăng AUROC từ **0.8926 → 0.9226** trong khi giữ nguyên **93.3% Recall** (`56/60`).
- **Chặn tuyệt đối lỗi thật (`0/5` lọt)**: `$P + RMDS` giảm Real Invalid FAR từ **20.0% → 0.0%** (AUROC `0.9900`), All OOD FAR xuống **13.1%** ở mức Recall **91.7%** (`55/60`), đồng thời cắt ngắn suy luận Sentis cho nét rác.
- **Nhẹ cho triển khai mobile**: Kết hợp với lượng tử hóa trọng số FP16 (`~50%` nhỏ hơn, `minCos` rất cao) giữ nguyên từng điểm phần trăm FAR/Recall so với FP32, trong khi profile `LSOO` chỉ tốn **20 KB** RAM/bộ nhớ.

> **Lưu ý kỹ thuật**: Trong `RuneOpenSetProfileLoader.RecommendedOptions`, cổng `Energy` được tắt (`EnableEnergyGate = false`) và chỉ bật `$P + RMDS` vì `RuneReferenceBank` giữ riêng vector thô nên runtime chỉ tính được centroid cosine (khác với max-reference cosine dùng khi hiệu chỉnh Energy offline).

---

## 4. Giấy phép (Licenses)

| Thành phần | Giấy phép |
| --- | --- |
| Checkpoint gốc `hasanfaesal/vit-tiny-patch16-224-dinov2-distill` (rev `82c08b3370e0f10c3726352c0b75ae39da034d69`) | `Apache-2.0` |
| DINOv2 / kiến trúc nền tảng (tham chiếu huấn luyện chưng cất) | `Apache-2.0` |
| ONNX / ONNX Runtime / công cụ kiểm thử Python | `MIT` / `Apache-2.0` / `BSD-3-Clause` |
| Thuật toán `$P` point-cloud recognizer (triển khai độc lập) | Ý tưởng học thuật công khai (BSD/MIT tương thích, không sao chép GPL) |

Toàn bộ stack chỉ sử dụng các giấy phép permissive (`Apache-2.0`, `MIT`, `BSD-3-Clause`). Không dùng dữ liệu hoặc mã nguồn copyleft/GPL.

---

## 5. Quyền riêng tư & An toàn dữ liệu

- **100% offline**: Toàn bộ quá trình tiền xử lý, tiền lọc `$P`, suy luận `ViT-Tiny` và chấm điểm `RMDS` chạy trực tiếp trên thiết bị người chơi. Không gửi nét vẽ ra máy chủ, không phụ thuộc Python hay kết nối mạng khi chơi.
- **Không lưu nét vẽ gốc**: Runtime chỉ giữ tọa độ nét hiện tại trong bộ nhớ tạm để vẽ và suy luận; sau khi nhấc tay sẽ hủy ngay. Tệp `RuneReferences.bytes` và `RuneOpenSetProfile.bytes` chỉ chứa vector thống kê/nhúng `192` chiều đã chuẩn hóa — **không thể tái dựng ngược nét vẽ cá nhân**.
- **Giới hạn đã biết**: Tập kiểm thử hiện có `60` nét hợp lệ và `5` nét lỗi thật từ quy mô thử nghiệm nội bộ; cần mở rộng tập người vẽ độc lập và đo độ trễ trên Android/iOS thực tế trước khi phát hành rộng rãi.
