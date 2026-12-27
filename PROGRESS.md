# Tiến độ Dự án — RSTGameTranslation (Learning Layer)

## Giai đoạn hiện tại
**Giai đoạn 4.12 (Nối gạch nối trong từng cột con + Kiểm chứng từ điển chặn token quái vật + Lọc số rác OCR + Sửa cắt nhãn Tiêu đề + Tách `[3]`/`[4]`) — ĐÃ HOÀN TẤT**.

## Việc đã xong
- **Giai đoạn 0–4.11**: Audit, Core Foundation (DPAPI, SQLite v4, `ApiBudgetGuard`, `SafeOperationalLogger`, `LearningBridge`, `EngineStatusBadge`), Hồ sơ Xưng hô (truyền bundle + 4 cặp thoại gần nhất + ghi lịch sử phiên + nhắc mở hồ sơ trên popup), Tách từ EN/JA, Từ điển Offline SQLite, `LearningOverlayWindow`, `Fsrs5Scheduler`, `VocabManagerWindow`, `FlashcardReviewWindow`, đóng gói OneOCR tự động, chế độ Chọn vùng dịch, đơn giản hoá 1 luồng chạy nền khay hệ thống, dịch nhiều bong bóng trong 1 request, tiêu đề đứng đầu không đánh số, chế độ `Sửa gom` + Hoàn tác 1 bước, chuẩn hoá tên riêng `PaiseN` → `Paisen`.
- **Trigger chọn vùng bằng chuột & tuỳ chỉnh phím/chuột (commits `0e5ded1`, `a308106`)**:
  - `0e5ded1`: kích hoạt chọn vùng dịch bằng **nút giữa của chuột (Middle Click)** qua `MouseManager` (`WH_MOUSE_LL`), chặn auto-scroll trên trình duyệt.
  - `a308106`: khung **Kích hoạt Chọn vùng dịch (Chuột hoặc Tổ hợp phím)** trong **Settings → Phím tắt**, ghi bất kỳ tổ hợp phím hoặc nút chuột nào (`Chuột giữa` / `Mouse4` / `Mouse5` + `Ctrl`/`Alt`/`Shift`), đồng bộ nhãn tức thì.
- **5 điểm sửa triệt để sau kiểm chứng thực tế**:
  1. **Nối từ gạch nối tuyệt đối chỉ trong cùng cột con** (`SpeechBubbleGrouper.SplitIntoOrderedSubColumns` + `BuildBubble`): bắt buộc tách cột con trước → sắp dòng từ trên xuống dưới trong từng cột con → nối từ gạch nối độc lập trong từng cột con → ghép cột phải trước cột trái (hướng `RightToLeft`). Chấm dứt hoàn toàn việc nối xuyên cột tạo token quái vật `UNDERLASCISTANDVIOUS`; bong bóng phải ra đúng `...REALLY EASY TO UNDERSTAND OH MY HOW LASCIVIOUS` với 2 chip `UNDERSTAND` và `LASCIVIOUS` riêng.
  2. **Kiểm chứng từ nối bằng từ điển offline** (`SpeechBubbleGrouper.IsValidHyphenJoin` + `LearningBridge.cs`): khi nối gạch nối ra từ dài bất thường (`>= 13–15` ký tự) không có trong từ điển offline, từ chối nối, giữ 2 mảnh riêng và gắn cờ `HasSuspiciousHyphenSplit` thay vì tạo token quái vật.
  3. **Lọc số rác đơn lẻ do OCR nhầm nét vẽ/trái tim** (`SpeechBubbleGrouper.StripStrayOcrDigits`): loại bỏ dòng rác chỉ gồm 1 chữ số (`"1"`, `"3"`) hoặc số đơn lẻ đứng lơ lửng giữa câu chữ tiếng Anh, không gửi lên Groq và không hiện chip rác (vẫn giữ nguyên số hợp lệ như `Chapter 3`, `100%`, `1st`).
  4. **Nhãn `Tiêu đề / SFX` không bị cắt mép & không gắn `[Âm thanh]` cho tiêu đề chương** (`RegionTranslationPopupWindow.xaml(.cs)`, `RegionTranslationService.cs`, `ComicTranslationPrompt.cs`): tăng padding trên cho `BubblesStackPanel` và nhãn badge; phân biệt tiêu đề chương (`[TITLE]`) với SFX thật (`[SFX]`), xoá mọi tiền tố `[Âm thanh]`/`[TITLE]` nếu model lặp lại.
  5. **Tách riêng bong bóng trái trên `[3]` và trái dưới `[4]`** (`SpeechBubbleGrouper.cs`): tinh chỉnh ngưỡng cắt ngang XY-Cut (`0.95× H`) và ngưỡng cụm lá (`maxVGap = 0.88× H`) để bong bóng trái trên và trái dưới luôn tách thành `[3]` và `[4]` riêng biệt mà không làm vỡ dòng trong cùng bong bóng.
- **Kiểm thử bắt buộc (`RST.Learning.Core.Tests`) — 68/68 Passed** (`MultiBubbleGroupingTests.cs` khẳng định: không tồn tại `UNDERLASCISTANDVIOUS`, có chip `UNDERSTAND` và `LASCIVIOUS` riêng, lọc sạch số rác `"1"`/`"3"`, từ chối nối token quái vật khi từ điển không khớp, tiêu đề dùng `[TITLE]` không gắn `[Âm thanh]`, đủ `[Tiêu đề]` + `[1][2][3][4]` khung trên).

## Việc đang làm
- Hoàn tất build Release vào `app\`, commit và push lên `origin/feature/learning-layer`.

## Việc tiếp theo
- Mở `app\rst.exe` và kiểm chứng trực tiếp bằng nút giữa chuột trên khung truyện `DISCOUNT NIPPLES`.

## Vấn đề đang vướng
- Tiến trình `rst.exe` (PID 44808) chạy quyền Administrator đang khoá `app\RST.Learning.Core.dll` khi copy; đã xác minh build sạch `RST.csproj -c Release` vào thư mục tạm đạt **0 Error(s)** cùng đủ `rst.exe`, `oneocr.dll`, `oneocr.onemodel`, `onnxruntime.dll`.

## Lệnh build/test gần nhất và kết quả
- **Lệnh 1 (Core + Regression Tests)**: `dotnet test learning\RST.Learning.Core.Tests\RST.Learning.Core.Tests.csproj -c Release --no-restore`
  - **Kết quả**: **PASSED** — `Total: 68, Passed: 68, Failed: 0, Skipped: 0` (922 ms).
- **Lệnh 2 (Clean Release Build Verification)**: `dotnet build RST.csproj -c Release --no-restore -p:OutputPath=tempbuild_verify\`
  - **Kết quả**: **SUCCEEDED** — `0 Error(s)`, `EXE=True`, `ONEOCR_DLL=True`, `ONEOCR_MODEL=True`, `ORT=True`.
