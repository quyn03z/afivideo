# AFIVIDEO: Đặc tả nâng cấp V2

| | |
|---|---|
| Trạng thái | **CHỜ DUYỆT**. Chưa viết code |
| Ngày | 03/12/2026 |
| Thay cho | `AFIVIDEO.md` (V1) |
| Cách duyệt | Đọc mục 1, trả lời mục 2, rồi ghi "Đồng ý" hoặc sửa trực tiếp vào file |

---

## 1. V2 thay đổi gì so với V1

### 1.1 Sửa những điểm rủi ro

| # | V1 | V2 | Lý do |
|---|---|---|---|
| 1 | .NET 8 | **.NET 10 (LTS)** | .NET 8 hết hỗ trợ từ 10/11/2026. .NET 10 hỗ trợ đến 11/2028, máy bạn đã cài SDK 10 và project hiện tại đã là `net10.0-windows` |
| 2 | Claude quyết định thời gian trong EDL | **Claude chọn, C# tính thời gian** | Mô hình ngôn ngữ cộng số giây dễ sai. Thời lượng voice đo được là chuẩn, C# tính ra từng frame |
| 3 | "Kết nối VieNeu-TTS cục bộ" | **Tiến trình Python riêng, đóng gói sẵn**, gọi qua HTTP nội bộ | VieNeu là thư viện Python, không gọi thẳng từ C# được. Người dùng cuối không phải tự cài Python |
| 4 | Sub karaoke không nói lấy mốc thời gian từ đâu | Voice **theo từng câu**, canh chữ theo mức (mục 8.3) | Tài liệu VieNeu tôi đọc không thấy có mốc thời gian từng từ |
| 5 | Chỉnh tốc độ đọc không nói cách làm | `atempo` của FFmpeg sau khi sinh voice | Tài liệu VieNeu không thấy tham số tốc độ. Cách này đổi tốc độ không phải sinh lại voice |
| 6 | Không nói giấy phép FFmpeg | Chọn bản **LGPL** (mục 2, câu 2) | `libx264` chỉ có trong bản GPL, kèm nghĩa vụ khi phân phối |
| 7 | Không nói nơi lưu API key | **Windows DPAPI**, không ghi vào file dự án hay log | Dự án có thể bị chia sẻ kèm key |
| 8 | Chuyển cảnh không bù thời lượng | Cắt dư đầu/đuôi clip (handle) | `xfade` chồng hai clip nên video ngắn dần, lệch voice và sub |
| 9 | Dự án lưu 1 file JSON | JSON dự án + **SQLite** cho thư viện clip | Hàng trăm clip, nhiều khung mặt và tag làm JSON chậm, dễ hỏng |

### 1.2 Tính năng thêm mới

| Tính năng | Lợi ích |
|---|---|
| **Thư viện source dùng chung** nhiều dự án | Không quét, nhận diện mặt, gắn tag lại clip cũ |
| **Tạo nhiều biến thể** (hook, clip, nhạc, giọng khác nhau) | Một lần nhập ra nhiều video để thử nghiệm |
| **Chấm chất lượng clip** (mờ, rung, tối, trùng lặp) | Loại clip xấu trước khi AI chọn |
| **Xem trước nhanh 540p** và sửa từng phân đoạn | Không phải render đầy đủ để kiểm tra |
| **Kiểm tra tuân thủ** trước khi xuất | Giảm rủi ro vi phạm chính sách sàn |
| **Render có thể tiếp tục** sau khi tắt app | Không mất công khi crash hoặc mất điện |
| **Đo chi phí Claude** theo video, có trần ngân sách | Biết trước và chặn vượt mức |
| **Chế độ không AI** | Mất mạng hoặc hết ngân sách vẫn dựng được theo quy tắc |

---

## 2. Cần bạn quyết định

Nếu không có ý kiến khác, tôi làm theo cột **Đề xuất**.

| # | Câu hỏi | Đề xuất | Lựa chọn khác |
|---|---|---|---|
| 1 | "Không trùng tỉ lệ khung hình" nghĩa là gì? | Hai cảnh **liền nhau** không cùng cỡ cảnh/mức zoom (mục 8.2) | (b) Các video biến thể phải có khung hình khác nhau; (c) cả hai |
| 2 | Bản FFmpeg | **LGPL**: encode bằng phần cứng, dự phòng bằng Windows Media Foundation | GPL: có `libx264`, nén tốt hơn, phải tuân thủ GPL khi phân phối |
| 3 | API key Claude của người dùng khác | **Mỗi người tự nhập key** | Server trung gian của bạn giữ key: tiện cho người dùng nhưng tốn chi phí vận hành. Không nhúng key vào app vì sẽ bị lộ |
| 4 | Model gắn tag hàng loạt clip | **Opus 5.5** cho mọi việc (ưu tiên chất lượng) | Haiku 5.5 cho riêng việc gắn tag, rẻ hơn khoảng 40 lần (mục 9.4) |
| 5 | Cấu hình tối thiểu | Windows 10/11 64-bit, RAM 8 GB, CPU 4 nhân, trống 10 GB | Bạn quy định |
| 6 | Phạm vi phiên bản đầu | Chạy trọn quy trình cho **1 video** (giai đoạn 0–5) | Làm luôn biến thể và đóng gói |
| 7 | Có cần nhân bản giọng không? | **Chưa**, chỉ dùng giọng có sẵn | Có, kèm bước xác nhận được chủ giọng cho phép |

---

## 3. Phạm vi

**Người dùng:** người làm affiliate, không rành kỹ thuật, cần nhiều video dọc mỗi ngày.

**Đầu ra mặc định:** MP4 1080×1920, 30 fps, H.264 + AAC, dài 15–60 giây, âm lượng mục tiêu −14 LUFS.

**Ngoài phạm vi bản đầu:** tự đăng bài lên sàn, sinh video bằng AI, dùng chung nhiều máy, ứng dụng di động, tải video của người khác.

### Chỉ tiêu nghiệm thu

Các số dưới đây là **mục tiêu, chưa đo**. Giai đoạn 0 đo trên máy bạn (i5-1135G7, Iris Xe, RAM ~20 GB, không có GPU NVIDIA) rồi chốt lại.

| Chỉ tiêu | Mục tiêu |
|---|---|
| Nạp 100 clip 10 giây (metadata + ảnh xem trước) | ≤ 2 phút |
| Voice 30 giây | ≤ 30 giây |
| Render video 30 giây 1080×1920 | ≤ 90 giây |
| UI không phản hồi | không quá 100 ms |
| Lệch sub so với voice, theo câu | ≤ 80 ms |
| Lệch thời lượng video so với voice | ≤ 1 frame |
| Nhấn Hủy đến khi FFmpeg dừng hẳn | ≤ 2 giây |

---

## 4. Nguyên tắc kỹ thuật

1. **Bất đồng bộ:** mọi I/O và tác vụ nặng dùng `async`, `IProgress<T>`, `CancellationToken`. Giới hạn song song riêng: ffprobe 4, nhận diện mặt 2, TTS 1, render 1.
2. **Hủy là dừng thật:** tiến trình con nằm trong Windows Job Object, app tắt thì FFmpeg và Python cũng tắt.
3. **Không ghép chuỗi lệnh:** dùng `ProcessStartInfo.ArgumentList`, không qua shell. Filter graph và file ASS có bộ escape riêng, kiểm thử với đường dẫn tiếng Việt, dấu cách, dấu nháy.
4. **AI không chạm hệ thống:** AI chỉ trả ID và lựa chọn trong danh mục. C# kiểm tra lại toàn bộ.
5. **Coi dữ liệu vào là không tin cậy:** chữ trong ảnh, tên file, mô tả sản phẩm không phải là chỉ thị cho AI.
6. **Không sửa file gốc:** chỉ đọc video nguồn.
7. **Ghi an toàn:** ghi file tạm rồi thay thế, giữ 5 bản sao lưu, có `schemaVersion` để nâng cấp dự án cũ.
8. **Cache theo nội dung:** khóa = hash đầu vào + tham số + phiên bản thuật toán. Đầu vào không đổi thì không làm lại.
9. **Lỗi dễ hiểu:** báo bằng tiếng Việt, nói nguyên nhân và cách xử lý. Chi tiết nằm trong log đã ẩn key.

---

## 5. Kiến trúc

```text
AFIVIDEO/
├── AFIVIDEO.slnx
├── Directory.Build.props            # net10.0, nullable, cảnh báo = lỗi
├── Directory.Packages.props         # Ghim phiên bản NuGet tập trung
├── src/
│   ├── AFIVIDEO.Core/               # Model, quy tắc, interface; không phụ thuộc WPF/FFmpeg
│   │   ├── Models/
│   │   ├── Editing/                 # TimelineSolver, EdlValidator, FramingPlanner, FallbackDirector
│   │   ├── Skills/                  # IVideoSkill, VideoSkillCatalog
│   │   ├── Compliance/              # Quy tắc kiểm tra trước khi xuất
│   │   └── Interfaces/
│   ├── AFIVIDEO.Infrastructure/
│   │   ├── Storage/                 # JSON dự án, SQLite thư viện, DPAPI
│   │   ├── Processes/               # ProcessRunner, JobObject
│   │   ├── Media/                   # ffprobe, thumbnail, chất lượng, ASS, composer
│   │   ├── Voice/                   # VieNeu client + quản lý tiến trình
│   │   ├── Vision/                  # YuNet ONNX, SafeZone
│   │   ├── Ai/                      # Claude: kịch bản, tag, đạo diễn, chi phí
│   │   ├── Jobs/                    # Hàng đợi, tiếp tục sau crash
│   │   └── Bootstrap/               # Kiểm tra, tải, xác minh phụ thuộc
│   └── AFIVIDEO.Wpf/                # Views, ViewModels, theme
├── tts-worker/                      # Python: server.py, requirements khóa phiên bản
├── config/dependencies.json
├── tests/
│   ├── AFIVIDEO.Core.Tests/
│   ├── AFIVIDEO.Infrastructure.Tests/
│   └── assets/                      # Clip mẫu ngắn
└── docs/
```

Phụ thuộc một chiều: `Wpf → Infrastructure → Core`. Project `AFIVIDEO` hiện tại được chuyển thành `src/AFIVIDEO.Wpf`.

| Thành phần | Công nghệ | Giấy phép / ghi chú |
|---|---|---|
| UI | WPF, CommunityToolkit.Mvvm, Microsoft.Extensions.Hosting | MIT |
| Claude | NuGet `Anthropic` (SDK C# chính thức) | Không tự viết HTTP |
| Voice | VieNeu-TTS v3 Turbo, ONNX trên CPU | Apache-2.0 (mã nguồn và model). Bản v4 độc quyền, chỉ có qua API nên không dùng |
| Mặt người | YuNet + ONNX Runtime | YuNet: MIT |
| Video | FFmpeg/ffprobe | Theo câu 2 mục 2 |
| Dữ liệu | Microsoft.Data.Sqlite | MIT |
| Cài đặt, cập nhật | Velopack | Kiểm tra lại giấy phép ở giai đoạn 0 |

### Thư mục dữ liệu

```text
%LocalAppData%\AFIVIDEO\
├── projects\{id}\    project.json, backups\, refs\, voice\, edl\, renders\
├── library\          library.db, thumbs\, proxies\
├── deps\{tên}\{phiên bản}\
├── cache\  temp\  logs\
└── settings.json     # Không chứa key
```

Source mặc định **tham chiếu tại chỗ**, có tùy chọn sao chép vào dự án. Mất file thì hiện "Tìm lại file", khớp bằng kích thước và hash. Người dùng đổi được thư mục dữ liệu sang ổ khác.

---

## 6. Quy trình người dùng

```text
[1 Dự án] → [2 Source] → [3 Kịch bản & Voice] → [4 Dựng & Xuất]
```

**Bước 1, Dự án.** Tên, sản phẩm, giá, điểm nổi bật, đối tượng, CTA, từ cấm, ảnh tham khảo. Lưu thành **công thức** để dùng lại với sản phẩm khác. Tự lưu.

**Bước 2, Source.** Kéo thả file/thư mục. Tự quét metadata, ảnh xem trước, mặt, chất lượng, tag. Vai trò `Raw`/`ARoll`/`BRoll`: app đề xuất, người dùng chốt. Lọc, chọn nhiều, gán phím tắt. Cảnh báo clip trùng, mờ, tối.

**Bước 3, Kịch bản & Voice.** Tự viết hoặc AI tạo 3 phương án. Phân đoạn: Hook, Vấn đề, Giải pháp, Bằng chứng, CTA. Khóa đoạn ưng ý và tạo lại đoạn khác. Từ điển phát âm (`SPF50`, tên thương hiệu). Nghe từng câu và biết tổng thời lượng thật.

**Bước 4, Dựng & Xuất.** Xem timeline AI đề xuất kèm lý do chọn. Đổi clip, đổi chuyển cảnh, khóa phân đoạn. Xem trước 540p, kiểm tra tuân thủ, xuất một hoặc nhiều video qua hàng đợi.

---

## 7. Dữ liệu chính

| Model | Trường quan trọng |
|---|---|
| `Project` | schemaVersion, product, refImages, clipIds, script, renderConfig, variants |
| `MediaClip` | id, path, contentHash, role, duration, fps, size, rotation, hasAudio, isHdr, isVfr, quality, tags, faces |
| `FaceTrack` | trackId, mẫu (thời điểm, hộp chuẩn hóa 0–1, độ tin cậy) |
| `ScriptSegment` | id, loại, text, suggestedRoll, locked, sentences |
| `Sentence` | id, displayText, spokenText, audioPath, rawDuration, finalDuration, words |
| `RenderConfig` | voice, tốc độ, kích thước, fps, sub, nhạc, logo, quy tắc khung hình |
| `Edl` | xem 8.1 |
| `RenderJob` | trạng thái, bước hiện tại, tiến độ, lỗi, đường dẫn kết quả |

`displayText` (hiện trên sub) tách khỏi `spokenText` (đọc), ví dụ "199K" và "một trăm chín mươi chín nghìn".

---

## 8. Bộ máy dựng video

### 8.1 EDL

Claude trả về phần **sáng tạo**:

```json
{
  "shots": [
    {
      "sentenceIds": ["s1"],
      "clipId": "c012",
      "momentId": "m2",
      "skill": "HookPunchZoom",
      "framing": "close",
      "transitionOut": "cut",
      "subtitleZone": "lower",
      "overlayText": null,
      "reason": "Cận cảnh sản phẩm khớp câu hook"
    }
  ]
}
```

`momentId` là một đoạn tốt đã được app phân tích sẵn trong clip. Nhờ vậy AI không tự nghĩ ra mốc thời gian.

`TimelineSolver` (C#) tính phần **chính xác**: frame bắt đầu/kết thúc, vùng crop, tốc độ, phần dư chuyển cảnh, vị trí sub.

`EdlValidator` kiểm tra:
- mọi ID tồn tại, mỗi câu xuất hiện đúng một lần và đúng thứ tự;
- skill và chuyển cảnh thuộc danh mục;
- nguồn đủ dài, tính cả tốc độ và phần dư;
- không lạm dụng một clip, không vi phạm quy tắc khung hình.

Không hợp lệ: gửi lỗi cụ thể cho Claude sửa tối đa 2 lần, sau đó `FallbackDirector` dựng theo quy tắc và báo cho người dùng.

### 8.2 Khung hình không trùng

- Ba cỡ: `wide` (100–105%), `medium` (112–120%), `close` (128–140%). Các ngưỡng chỉnh được.
- Hai cảnh liền nhau khác cỡ. Cùng một clip dùng lại thì khác cả cỡ lẫn đoạn nguồn.
- Phóng tối đa theo độ phân giải nguồn để tránh vỡ hình.
- Xung đột ưu tiên: **không cắt mặt > không che sản phẩm (khi có dữ liệu) > khác cỡ cảnh > ý thích của AI**.

### 8.3 Voice và phụ đề

1. Chuẩn hóa tiếng Việt: số, tiền, đơn vị, viết tắt, từ điển phát âm.
2. Sinh WAV 48 kHz **từng câu**, cắt khoảng lặng hai đầu, chỉnh tốc độ 0,85–1,25.
3. Đo số mẫu âm thanh sau khi chỉnh, lấy làm thời lượng chuẩn.
4. Canh chữ:
   - **Mức A (bản đầu):** đúng theo câu, từng từ ước lượng theo độ dài âm tiết.
   - **Mức B (sau):** forced alignment để karaoke chính xác từng từ.
5. Xuất ASS, font tiếng Việt đi kèm có giấy phép phân phối, tối đa 2 dòng.

### 8.4 Né mặt và vùng an toàn

- Lấy mẫu 4 fps, nối thành track, làm mượt để crop không giật.
- Crop giữ trọn mặt cộng lề 15%. Không đủ chỗ thì giảm zoom, rồi mới dùng nền mờ.
- Sub thử lần lượt: dưới, giữa, trên. Chọn vùng ít chồng mặt nhất, giữ nguyên trong cả câu.
- Tránh vùng nút bấm/mô tả của TikTok, Reels, Shopee. Vùng này lưu ở file cấu hình vì giao diện sàn thay đổi.

### 8.5 Danh mục Skill

| Nhóm | Skill bản đầu |
|---|---|
| Chuyển động | `HookPunchZoom`, `SmoothKenBurns`, `StaticHold` |
| Tốc độ | `SpeedRamp` (0,75–1,5) |
| Chữ | `KaraokeSub`, `PriceTag`, `FeatureCallout`, `CtaBanner` |
| Bố cục | `BlurBackground`, `SplitScreen` |
| Chuyển cảnh | `cut`, `fade`, `slide`, `zoom` |

Mỗi skill khai báo tham số, giới hạn, thời lượng tối thiểu, và cách dựng filter. Có test riêng.

### 8.6 Luồng render

1. **Chuẩn hóa từng cảnh** ra file trung gian cùng định dạng, cache riêng: sửa một cảnh chỉ làm lại cảnh đó. Xử lý xoay, VFR, HDR→SDR.
2. **Ghép** với chuyển cảnh.
3. **Âm thanh:** voice + nhạc tự giảm khi có voice + tiếng gốc tùy chọn, chuẩn hóa âm lượng.
4. **Sub, overlay, encode.**
5. **Kiểm tra đầu ra** bằng ffprobe: thời lượng, kích thước, có tiếng, không khung đen dài.

Encoder: thử encode thật khi khởi động rồi chọn theo thứ tự NVENC → Intel QSV → AMD AMF → Media Foundation (hoặc `libx264` nếu chọn GPL). Máy bạn dự kiến dùng QSV.

---

## 9. Claude API

### 9.1 Các tác vụ

| Tác vụ | Đầu vào | Đầu ra |
|---|---|---|
| Phân tích sản phẩm + kịch bản | Thông tin, ảnh | JSON 3 phương án |
| Gắn tag clip | 3–4 khung hình ghép, **không gửi video** | Tag, mô tả, mức liên quan |
| Đạo diễn | Câu + thời lượng, clip đã lọc, skill | EDL JSON |
| Sửa EDL | EDL + danh sách lỗi | EDL đã sửa |

### 9.2 Cách gọi

- Model mặc định `claude-opus-5-5`, đổi được trong Cài đặt.
- **Structured outputs** (`output_config.format`). Giới hạn số học vẫn kiểm tra ở C#.
- Adaptive thinking. `effort` đặt rõ ràng: gắn tag `low`, kịch bản `medium`, đạo diễn `high`.
- Dùng streaming cho tác vụ dài. Không gửi `temperature` vì API đã bỏ.
- **Prompt caching:** quy tắc và danh mục skill đặt đầu, dữ liệu dự án đặt sau.
- Xử lý `stop_reason`: `refusal` báo rõ cho người dùng (bật fallback phía server), `max_tokens` thì chạy lại với giới hạn cao hơn.
- SDK tự thử lại lỗi tạm thời. Lỗi key hoặc hết tiền thì dừng và hướng dẫn.

### 9.3 Tìm clip phù hợp

1. Lọc bằng C#: vai trò, chất lượng, độ dài, đã dùng gần đây.
2. Xếp hạng theo tag, từ khóa, lấy khoảng 8 ứng viên mỗi câu.
3. Claude chọn cuối trong số ứng viên.

Số token gửi đi không tăng theo toàn bộ kích thước thư viện.

### 9.4 Chi phí ước tính

Giá mỗi triệu token (vào/ra): Opus 5.5 **$4/$20**, Haiku 5.5 **$0,10/$0,50**. Ước lượng token dưới đây chưa đo, chưa tính cache.

| Việc | Giả định token vào/ra | Opus 5.5 | Haiku 5.5 |
|---|---|---|---|
| Kịch bản (1 lần) | 6.000 / 3.000 | ~$0,08 | – |
| Đạo diễn (1 lần) | 12.000 / 5.000 | ~$0,15 | – |
| Gắn tag 100 clip (một lần duy nhất) | 200.000 / 50.000 | ~$1,80 | ~$0,045 |

Khoảng **$0,23 mỗi video**, chưa gồm gắn tag và các lần tạo lại. App ghi token thật, hiện ước tính trước khi chạy và có trần theo ngày.

### 9.5 Riêng tư

Trước lần gọi đầu, app nói rõ dữ liệu gửi đi: thông tin sản phẩm, ảnh tham khảo, khung hình trích từ clip (có thể có mặt người). Có tùy chọn làm mờ mặt trước khi gửi.

---

## 10. VieNeu-TTS

- Gói Python portable + thư viện `vieneu` khóa phiên bản và model đã kiểm hash. Không đụng Python trên máy (máy bạn đang có Python 3.15, chưa chắc tương thích).
- Server nội bộ chỉ nghe `127.0.0.1`, cổng ngẫu nhiên, token mỗi phiên.
- API: `GET /health`, `GET /voices`, `POST /synthesize`.
- Khởi động khi cần, tắt khi rảnh để trả RAM, tự khởi động lại tối đa 3 lần.
- CPU mặc định `fp32`. Theo tài liệu VieNeu: `fp32` nhanh khoảng 2 lần thời gian thực trên i5 thế hệ 12; `int8` nhanh hơn ~1,6 lần nhưng **cần CPU có VNNI**, CPU cũ có thể méo tiếng. App dò CPU trước khi cho bật.
- `ITtsService` tách biệt để thay nguồn voice khác khi cần.

---

## 11. Tuân thủ nội dung

Kiểm tra trước khi xuất. **Cảnh báo** mặc định không chặn, trừ từ cấm do người dùng đặt.

- Từ tuyệt đối hóa, cam kết chữa bệnh, giá/khuyến mãi không có trong dữ liệu nhập.
- AI chỉ dùng thông tin được cung cấp, không bịa công dụng, đánh giá hay trải nghiệm cá nhân.
- Nhắc gắn nhãn nội dung AI và nhãn quảng cáo/affiliate.
- Nhạc, font, source: người dùng xác nhận có quyền sử dụng.
- Biến thể phải khác nhau **về nội dung** (hook, góc nhìn, cảnh). App không cung cấp thủ thuật né hệ thống phát hiện trùng lặp.

Nguồn thứ ba cho biết TikTok Shop năm 2026 siết video AI hàng loạt và nội dung phát lại. Tôi **chưa đối chiếu văn bản chính thức**, cần kiểm tra Seller Center trước khi phát hành.

---

## 12. Bootstrap và phát hành

`dependencies.json` ghi: tên, phiên bản **cố định**, URL, dung lượng, SHA-256, cách kiểm tra, giấy phép.

- Kiểm tra → tải (tiếp tục được) → xác minh hash → giải nén tạm (chặn đường dẫn thoát thư mục) → chạy thử → kích hoạt.
- Kiểm tra dung lượng trống, hỗ trợ proxy, nhiều nguồn tải, **gói offline**.
- App self-contained `win-x64`, không cần cài .NET. Cài theo user, không cần quyền admin.
- Chữ ký số: khuyến nghị mua chứng chỉ để giảm cảnh báo SmartScreen.
- Cập nhật tự động, giữ bản cũ để quay lui. Hiển thị trang giấy phép bên thứ ba.

---

## 13. Kiểm thử

| Loại | Nội dung |
|---|---|
| Unit | TimelineSolver, EdlValidator, FramingPlanner, escape, chuẩn hóa tiếng Việt |
| Tích hợp | ffprobe/FFmpeg với clip mẫu: dọc, ngang, xoay, VFR, HDR, không tiếng, hỏng |
| Claude | Phản hồi ghi sẵn: hợp lệ, sai ID, từ chối, cắt cụt. Không tốn tiền khi chạy test |
| End-to-end | Từ dữ liệu mẫu ra MP4, kiểm tra thời lượng và luồng |
| Độ bền | Hủy giữa chừng, tắt app, hết ổ đĩa, mất mạng, 20 video liên tiếp |
| Phát hành | Máy Windows sạch, tên user có dấu tiếng Việt |

---

## 14. Lộ trình

Xong mỗi giai đoạn tôi dừng để bạn thử và duyệt.

| GĐ | Nội dung | Điều kiện hoàn thành |
|---|---|---|
| **0. Kiểm chứng** | Thử VieNeu, FFmpeg+QSV, YuNet, EDL bằng Claude trên máy bạn | Có số đo thật, chốt mục 3 |
| **1. Nền tảng** | Solution, DI, log, lưu dự án, ProcessRunner, khung UI, bootstrap cơ bản | Tạo/mở lại dự án, tải FFmpeg thành công |
| **2. Source** | Nạp, metadata, ảnh, mặt, chất lượng, thư viện | Nạp 100 clip, UI mượt, mở lại không quét lại |
| **3. Kịch bản & Voice** | Tự viết, AI, TTS, phát âm, tốc độ | Nghe được voice, biết thời lượng chuẩn |
| **4. Bộ dựng** | TimelineSolver, skill, sub, né mặt, render, FallbackDirector | Xuất MP4 đạt chuẩn **không cần AI** |
| **5. AI đạo diễn** | Tag, tìm clip, EDL, chi phí, sửa timeline | Trọn quy trình 1 video |
| **6. Sản lượng** | Biến thể, hàng đợi, tiếp tục render, tuân thủ | 20 video liên tiếp không lỗi |
| **7. Phát hành** | Gói cài, gói offline, cập nhật, tài liệu | Máy sạch cài và chạy được |

Bộ dựng (GĐ 4) làm trước AI (GĐ 5) để lỗi video và lỗi AI không lẫn vào nhau.

---

## 15. Rủi ro chính

| Rủi ro | Cách xử lý |
|---|---|
| TTS chậm trên CPU yếu | Cache theo câu, `int8` nếu CPU hỗ trợ, đo ở GĐ 0 |
| Gói phụ thuộc lớn | Tải theo nhu cầu, tiếp tục tải, gói offline |
| Driver GPU lỗi | Encode thử, tự chuyển encoder dự phòng |
| Karaoke lệch từng từ | Mức A trước, Mức B sau, có tùy chọn sub theo cụm |
| Chính sách sàn thay đổi | Quy tắc nằm ở file cấu hình, cập nhật riêng |
| Model hoặc giá Claude thay đổi | Cấu hình được model và bảng giá |
| Thư viện không đủ clip phù hợp | Báo câu thiếu cảnh, gợi ý cảnh cần quay thêm |

---

## 16. Phê duyệt

- [ ] Đồng ý toàn bộ, theo các đề xuất ở mục 2
- [ ] Đồng ý, có thay đổi: ....................................................
- [ ] Chưa đồng ý: ....................................................

Sau khi duyệt, tôi bắt đầu **giai đoạn 0**.

---

### Nguồn tham khảo

- [.NET Support Policy](https://dotnet.microsoft.com/platform/support/policy/dotnet-core), [.NET 8/9 hết hỗ trợ](https://devblogs.microsoft.com/dotnet/dotnet-8-9-end-of-support/)
- [VieNeu-TTS](https://github.com/pnnbao97/VieNeu-TTS)
- [FFmpeg Builds (GPL/LGPL)](https://github.com/BtbN/FFmpeg-Builds)
- [YuNet](https://github.com/opencv/opencv_zoo/tree/main/models/face_detection_yunet)
- Chính sách TikTok Shop (nguồn thứ ba): [GHN](https://ghn.vn/blogs/tip-ban-hang/chinh-sach-tiktok-shop), [Brands Vietnam](https://www.brandsvietnam.com/congdong/topic/tiktok-shop-affiliate-mua-cuoi-nam-2026-koc-can-chuan-bi-gi-khi-luat-choi-da-doi)
