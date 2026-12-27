# Tiến độ Dự án — RSTGameTranslation (Learning Layer)

## Giai đoạn hiện tại
**Giai đoạn 4.11 (Tiêu đề/SFX đứng đầu không đánh số + Sắp 2 cột theo khe trắng dọc + Nối `/--` + Chế độ Sửa gom gọn + Chuẩn hoá tên riêng `Paisen` + Hiện Hồ sơ Xưng hô) — ĐÃ HOÀN TẤT**.

## Việc đã xong
- **Giai đoạn 0–4.10**: Audit, Core Foundation (DPAPI, SQLite v4, `ApiBudgetGuard`, `SafeOperationalLogger`, `LearningBridge`, `EngineStatusBadge`), Hồ sơ Xưng hô, Tách từ EN/JA, Từ điển Offline SQLite, `LearningOverlayWindow`, `Fsrs5Scheduler`, `VocabManagerWindow`, `FlashcardReviewWindow`, đóng gói OneOCR tự động, chế độ Chọn vùng dịch, đơn giản hoá 1 luồng chạy nền ở khay hệ thống, dịch nhiều bong bóng trong 1 request, khôi phục gom bong bóng liền mạch không vỡ.
- **Trigger chọn vùng bằng chuột & tuỳ chỉnh phím/chuột (commits `0e5ded1`, `a308106`)**:
  - `0e5ded1`: kích hoạt chọn vùng dịch bằng **nút giữa của chuột (Middle Click)** qua `MouseManager` (`WH_MOUSE_LL`), chặn `WM_MBUTTONDOWN`/`WM_MBUTTONUP` để trình duyệt không bật auto-scroll hay đóng tab nhầm.
  - `a308106`: khung **Kích hoạt Chọn vùng dịch (Chuột hoặc Tổ hợp phím)** trong **Settings → Phím tắt**, hỗ trợ ghi bất kỳ tổ hợp bàn phím hoặc `Chuột giữa` / `Mouse4` / `Mouse5` (+ `Ctrl`/`Alt`/`Shift`), đồng bộ nhãn tức thì, không xung đột cuộn bánh xe hay bấm link.
- **4 điểm hoàn thiện sau kiểm chứng thực tế**:
  1. **Tiêu đề / SFX đứng ĐẦU TIÊN, không đánh số vào thoại** (`SpeechBubbleGrouper.cs`, `RegionTranslationPopupWindow.xaml.cs`): khi vùng chọn có tiêu đề, dịch và hiển thị đầu tiên với nhãn tím **`Tiêu đề / SFX`** (`Index = 0`), không ẩn đi và không đánh số vào thứ tự thoại `[1]..[4]` (`[Tiêu đề] DISCOUNT NIPPLES`, rồi `[1]` phải, `[2]` giữa, `[3]` trái trên, `[4]` trái dưới).
  2. **Sắp dòng 2 cột trong cùng bong bóng theo khe trắng dọc (projection profile) + nối `/--`** (`SpeechBubbleGrouper.cs`, `EnglishRuleTokenizer.cs`): phát hiện khe trắng dọc bên trong bong bóng (kể cả khi có dòng bắc cầu ở trên/dưới), đọc hết cột phải từ trên xuống dưới rồi mới sang cột trái khi `RightToLeft`, tuyệt đối không trộn xen kẽ theo Y; nối cả gạch nối OCR dạng `/--` (`LASCI /--` + `VIOUS` → 1 chip `LASCIVIOUS`).
  3. **Đơn giản hoá Gộp / Tách trên popup** (`RegionTranslationPopupWindow.xaml(.cs)`): bỏ toàn bộ nút Gộp/Tách trên từng thẻ khi đọc bình thường; chỉ giữ 1 nút **`Sửa gom`** ở cuối popup để mở chế độ sửa (1 dòng hướng dẫn: bấm 2 thẻ để gộp, bấm `✂ Tách tại đây` giữa các dòng để tách, có nút **`Hoàn tác`** 1 bước) và 1 nút **`Dịch lại theo cách gom mới (1 request)`** duy nhất ở cuối popup.
  4. **Chuẩn hoá tên riêng (`PaiseN` → `Paisen`) + Hồ sơ Xưng hô minh bạch** (`ProperNounCasingNormalizer.cs`, `ComicTranslationPrompt.cs`, `RegionTranslationService.cs`, `LearningBridge.cs`, `RegionTranslationPopupWindow.xaml(.cs)`):
     - Thêm quy tắc prompt và hậu kiểm `ProperNounCasingNormalizer` tự chuẩn hoá tên riêng viết hoa lệch giữa từ (`PaiseN` → `Paisen`) và ưu tiên đúng chính tả trong Hồ sơ Xưng hô / bảng thuật ngữ.
     - Đã kiểm chứng đường chọn vùng truyền đủ `StoryContextBundle` + tối đa 4 cặp thoại gần nhất vào Groq, đồng thời ghi lại các câu thoại vùng chọn đã dịch vào lịch sử phiên; popup hiển thị tên Hồ sơ đang dùng và nhắc ngắn mở **Hồ sơ Xưng hô** khi hồ sơ chưa khai nhân vật/quan hệ nào.
- **Kiểm thử bắt buộc (`RST.Learning.Core.Tests`) — 68/68 Passed** (`MultiBubbleGroupingTests.cs` kiểm tra tiêu đề đứng đầu không đánh số, thứ tự `[1]..[4]` Phải → Trái, bong bóng phải 2 cột đúng thứ tự, 3 chip `DISTRACTED` / `UNDERSTAND` / `LASCIVIOUS` gồm cả `/--`, và chuẩn hoá `PaiseN` → `Paisen`).

## Việc đang làm
- Hoàn tất build Release vào `app\`, commit và push lên `origin/feature/learning-layer`.

## Việc tiếp theo
- Mở `app\rst.exe` và kiểm chứng trực tiếp bằng nút giữa chuột trên khung truyện `DISCOUNT NIPPLES`.

## Vấn đề đang vướng
- Không có ở phần mã nguồn và kiểm thử (68/68 passed).

## Lệnh build/test gần nhất và kết quả
- **Lệnh 1 (Core + Regression Tests)**: `dotnet test learning\RST.Learning.Core.Tests\RST.Learning.Core.Tests.csproj -c Release --no-restore`
  - **Kết quả**: **PASSED** — `Total: 68, Passed: 68, Failed: 0, Skipped: 0` (977 ms).
- **Lệnh 2 (Release Build trực tiếp vào `app\`)**: `dotnet build RST.csproj -c Release --no-restore`
  - **Kết quả**: **SUCCEEDED** — `0 Error(s)`, `EXE=True`, `ONEOCR_DLL=True`, `ONEOCR_MODEL=True`, `ORT=True`.
