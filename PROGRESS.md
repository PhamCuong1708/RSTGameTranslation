# Tiến độ Dự án — RSTGameTranslation (Learning Layer)

## Giai đoạn hiện tại
**Giai đoạn 4.7 (Nhận diện & tách nhiều bong bóng thoại trong vùng chọn + Gộp/Tách tay + Dịch 1 request) — ĐÃ HOÀN TẤT**.

## Việc đã xong
- **Giai đoạn 0–4.6**: Audit, Core Foundation (DPAPI, SQLite v4, `ApiBudgetGuard`, `SafeOperationalLogger`, `LearningBridge`, `EngineStatusBadge`), Hồ sơ Xưng hô, Tách từ EN/JA, Từ điển Offline SQLite, `LearningOverlayWindow`, `Fsrs5Scheduler`, `VocabManagerWindow` (`Ctrl+Alt+V`), `FlashcardReviewWindow` (`Ctrl+Alt+R`), đóng gói OneOCR tự động, fallback OneOCR → Windows OCR minh bạch, chống 429 không modal, chế độ Chọn vùng dịch (`Ctrl+Alt+S`), đơn giản hoá 1 luồng chạy nền ở khay hệ thống và prompt dịch thoại truyện tranh tự nhiên.
- **Nhận diện & tách nhiều bong bóng thoại (`SpeechBubbleGrouper`)**:
  - **Gom dòng theo toạ độ hộp chữ** (`learning/RST.Learning.Core/RegionTranslate/SpeechBubbleGrouper.cs`): trích xuất hộp chữ từng dòng từ cả OneOCR và Windows OCR (`LearningBridge.cs`), gom các dòng gần nhau & thẳng cột thành từng bong bóng riêng, tách khi có khoảng trống ngang/dọc lớn hoặc lệch cột rõ.
  - **Nối từ bị gạch nối cuối dòng**: tự động nối các từ ngắt dòng như `DISTR-` + `ACTED` → `DISTRACTED`, `LASCI-` + `VIOUS` → `LASCIVIOUS` trước khi dịch và tách token.
  - **Thứ tự đọc truyện tranh**: trên xuống dưới, trong cùng hàng thì **Phải → Trái** cho manga Nhật và **Trái → Phải** cho truyện Anh/webtoon; thêm tuỳ chọn **"Hướng đọc truyện"** (`Auto` / `LeftToRight` / `RightToLeft`) trong `ConfigManager.cs` và `SettingsWindow.xaml(.cs)` (`Tab_Language`), mặc định `Auto` suy theo ngôn ngữ nguồn.
  - **Dịch nhiều bong bóng trong đúng 1 request** (`ComicTranslationPrompt.cs`, `RegionTranslationService.cs`): đánh số `[1] [2] [3]` trong 1 payload duy nhất, yêu cầu tách bản dịch theo từng số, giữ xưng hô nhất quán theo hồ sơ, không gộp thoại, không lời dẫn. Nếu parse theo số thất bại thì fallback hiển thị gộp kèm cảnh báo, **0 request gọi thêm**. Cache theo nội dung + cách gom bong bóng + hướng đọc + phiên bản hồ sơ.
  - **Popup hiển thị theo từng bong bóng + Sửa tay Gộp/Tách** (`RegionTranslationPopupWindow.xaml(.cs)`): mỗi bong bóng có thẻ riêng đánh số `[1]`, `[2]`, `[3]` kèm bản dịch và câu gốc tách token bấm được của riêng bong bóng đó. Lưu từ lấy đúng câu ngữ cảnh + bản dịch + **ảnh cắt riêng của đúng bong bóng chứa từ**. Có nút **Gộp ↓** (gộp 2 bong bóng kề nhau) và **Tách ✂** (chọn dòng tách); chỉnh gom tốn **0 request** và chỉ dịch lại khi người dùng chủ động bấm **"Dịch lại (1 request)"**.
- **Kiểm thử bắt buộc (`RST.Learning.Core.Tests`) — 66/66 Passed** (thêm `MultiBubbleGroupingTests.cs` kiểm tra 3 bong bóng cạnh nhau, nối từ `DISTR-`+`ACTED` / `LASCI-`+`VIOUS`, thứ tự đọc Anh LTR và Nhật RTL, 1 request tách từng số, cache theo cách gom, parse fallback 0 request thêm, lưu từ đúng ngữ cảnh bong bóng, gộp/tách tay và bong bóng đơn lẻ).

## Việc đang làm
- Commit và push bản tách nhiều bong bóng thoại lên `origin/feature/learning-layer`.

## Việc tiếp theo
- Thoát tiến trình `rst.exe` cũ (đang chạy với quyền Administrator trên khay hệ thống, PID 13524), sau đó chạy `dotnet build RST.csproj -c Release` để cập nhật `app\rst.exe` mới nhất và thử kéo chọn vùng chứa 2–3 bong bóng thoại bằng `Ctrl+Alt+S`.

## Vấn đề đang vướng
- Khi build trực tiếp vào `app\`, tiến trình `rst.exe` (PID 13524) đang chạy với quyền Administrator nên shell thường không tắt được, gây lỗi `MSB3027` khoá file `app\RST.Learning.Core.dll`. Đã xác minh build sạch `RST.csproj -c Release` vào thư mục tạm đạt **0 Error(s)** và copy đủ `rst.exe`, `oneocr.dll`, `oneocr.onemodel`, `onnxruntime.dll`.

## Lệnh build/test gần nhất và kết quả
- **Lệnh 1 (Core + Multi-Bubble Tests)**: `dotnet test learning\RST.Learning.Core.Tests\RST.Learning.Core.Tests.csproj -c Release --no-restore`
  - **Kết quả**: **PASSED** — `Total: 66, Passed: 66, Failed: 0, Skipped: 0` (894 ms).
- **Lệnh 2 (Clean Release Build Verification)**: `dotnet build RST.csproj -c Release --no-restore -p:OutputPath=tempbuild_verify\`
  - **Kết quả**: **SUCCEEDED** — `0 Error(s)`, `EXE=True`, `ONEOCR_DLL=True`, `ONEOCR_MODEL=True`, `ORT=True`.
