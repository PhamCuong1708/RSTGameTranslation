# Tiến độ Dự án — RSTGameTranslation (Learning Layer)

## Giai đoạn hiện tại
**Giai đoạn 4.9 (Mặc định thứ tự đọc manga Phải → Trái + Sắp dòng 2 cột trong cùng bong bóng + Nối từ gạch nối 1 chip ở tầng token) — ĐÃ HOÀN TẤT**.

## Việc đã xong
- **Giai đoạn 0–4.8**: Audit, Core Foundation (DPAPI, SQLite v4, `ApiBudgetGuard`, `SafeOperationalLogger`, `LearningBridge`, `EngineStatusBadge`), Hồ sơ Xưng hô, Tách từ EN/JA, Từ điển Offline SQLite, `LearningOverlayWindow`, `Fsrs5Scheduler`, `VocabManagerWindow`, `FlashcardReviewWindow`, đóng gói OneOCR tự động, chế độ Chọn vùng dịch (`Ctrl+Alt+S`), đơn giản hoá 1 luồng chạy nền ở khay hệ thống, dịch nhiều bong bóng trong 1 request, tách Tiêu đề/SFX và XY-Cut tách cột.
- **3 nâng cấp sau kiểm chứng thực tế**:
  1. **Mặc định hướng đọc manga Phải → Trái (`RightToLeft`)** (`SpeechBubbleGrouper.cs`, `ConfigManager.cs`, `SettingsWindow.xaml`): đặt mặc định chế độ truyện tranh là `RightToLeft` kể cả khi ngôn ngữ nguồn là tiếng Anh (manga dịch sang tiếng Anh vẫn đọc phải → trái, trên → dưới; hết hàng trên mới xuống hàng dưới). Vẫn giữ tuỳ chọn đổi sang `Trái → Phải (Webtoon / Truyện phương Tây)` trong Settings → Ngôn ngữ. Thứ tự gửi Groq `[1] [2] [3]...` và thứ tự hiển thị popup khớp 1-1.
  2. **Nối từ gạch nối triệt để ở cả tầng câu dịch lẫn tầng hiển thị chip/lemma** (`SpeechBubbleGrouper.cs`, `EnglishRuleTokenizer.cs`): xử lý mọi biến thể gạch nối OCR (`-`, `--`, `- -`, ` -`, `–`, `—`, soft hyphen) cả liên dòng và nội dòng; `DISTR-`+`ACTED` → 1 chip `DISTRACTED` (lemma `distract`), `UNDER-`+`STAND` → 1 chip `UNDERSTAND` (lemma `understand`), `LASCI-`+`VIOUS` → 1 chip `LASCIVIOUS` (lemma `lascivious`).
  3. **Sắp dòng theo cột con trong bong bóng có 2 cột chữ nhỏ** (`SpeechBubbleGrouper.OrderLinesInsideBubble`): khi một bong bóng chứa 2 cột chữ song song (như bong bóng phải `"Iyaa~ A MAN'S HEART IS REALLY EASY TO UNDER-STAND"` + `"OH MY HOW LASCI-VIOUS"`), đọc hết cột phải từ trên xuống dưới rồi mới sang cột trái khi ở chế độ `RightToLeft`, không trộn xen kẽ theo toạ độ Y.
- **Kiểm thử bắt buộc (`RST.Learning.Core.Tests`) — 67/67 Passed** (`MultiBubbleGroupingTests.cs` kiểm tra đúng bố cục `DISCOUNT NIPPLES`: thứ tự Phải → Trái mặc định kể cả tiếng Anh, bong bóng 2 cột đọc đúng cột phải trước cột trái, ba từ gạch nối hiện đúng 1 chip duy nhất kèm lemma ở tầng `EnglishRuleTokenizer`).

## Việc đang làm
- Hoàn tất build Release, commit và push lên `origin/feature/learning-layer`.

## Việc tiếp theo
- Mở `app\rst.exe` (nếu bản cũ đang mở với quyền Admin, hãy thoát ở khay hệ thống trước rồi build lại `app\rst.exe`) và kiểm chứng trực tiếp bằng `Ctrl+Alt+S` trên khung truyện nhiều bong bóng.

## Vấn đề đang vướng
- Không có ở phần mã nguồn và kiểm thử (67/67 passed).

## Lệnh build/test gần nhất và kết quả
- **Lệnh 1 (Core + Regression Tests)**: `dotnet test learning\RST.Learning.Core.Tests\RST.Learning.Core.Tests.csproj -c Release --no-restore`
  - **Kết quả**: **PASSED** — `Total: 67, Passed: 67, Failed: 0, Skipped: 0` (869 ms).
- **Lệnh 2 (Release Build trực tiếp vào `app\`)**: `dotnet build RST.csproj -c Release --no-restore`
  - **Kết quả**: **SUCCEEDED** — `0 Error(s)`, `EXE=True`, `ONEOCR_DLL=True`, `ONEOCR_MODEL=True`, `ORT=True`.
