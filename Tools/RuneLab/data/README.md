# Dữ liệu nét vẽ Light Souls

Nhóm 8 thu 260 lượt vẽ trong Rune Lab, gồm 20 mẫu cho mỗi ký hiệu trong bộ 12 ký hiệu và 20 mẫu ngoài bộ ký hiệu. Dữ liệu được dùng trong thử nghiệm ViT-Tiny với LoRA và Triplet Loss. Bản công khai giữ nguyên tọa độ, nhãn và thứ tự mẫu của bản chụp huấn luyện.

| Tệp | Nội dung |
| --- | --- |
| `samples.jsonl` | Mỗi dòng chứa mã mẫu `id`, nhãn kỳ vọng `expected` và dãy tọa độ `points`. Mỗi điểm là cặp `[x, y]` trong khoảng từ 0 đến 1. Gốc tọa độ nằm ở góc trên bên trái khung vẽ. Nhãn `invalid` dùng cho nét ngoài bộ ký hiệu. |
| `split.json` | Mã mẫu của 195 nét phát triển, 65 nét kiểm thử cuối và ba lượt chia tập huấn luyện và xác thực trong phần phát triển. |

Bản công khai đã lược bỏ mã người vẽ, thời điểm ghi và kết quả nhận diện của phiên thu mẫu. Tập phát triển và tập kiểm thử được chia theo nhãn, với 15 mẫu phát triển và 5 mẫu kiểm thử cho mỗi nhãn.

Để đọc bộ dữ liệu này bằng script hiện có, chạy từ `Tools/RuneLab` trong môi trường Python của Rune Lab.

```powershell
python train_lora.py --dataset data/samples.jsonl --seed 25112026 --output .local/training/rune-experiment
```
