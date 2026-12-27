# Tiến độ Dự án — RSTGameTranslation (Learning Layer)

## Giai đoạn hiện tại
**Giai đoạn 4.13 (Tách SFX trong khung đứng đúng thứ tự đọc + Gom SFX lặp `WIPE WIPE` + Lưu từ 1 chạm kèm Hoàn tác & Khung tra ngay dưới thẻ) — ĐÃ HOÀN TẤT**.

## Việc đã xong
- **Giai đoạn 0–4.12**: Audit, Core Foundation (DPAPI, SQLite v4, `ApiBudgetGuard`, `SafeOperationalLogger`, `LearningBridge`, `EngineStatusBadge`), Hồ sơ Xưng hô (truyền bundle + 4 cặp thoại gần nhất + ghi lịch sử phiên + nhắc mở hồ sơ trên popup), Tách từ EN/JA, Từ điển Offline SQLite, `LearningOverlayWindow`, `Fsrs5Scheduler`, `VocabManagerWindow`, `FlashcardReviewWindow`, đóng gói OneOCR tự động, chế độ Chọn vùng dịch, đơn giản hoá 1 luồng chạy nền khay hệ thống, dịch nhiều bong bóng trong 1 request, nối gạch nối theo từng cột con + kiểm chứng từ điển offline, lọc số rác OCR, chuẩn hoá `PaiseN` → `Paisen`, chế độ `Sửa gom`.
- **Trigger chọn vùng bằng chuột & tuỳ chỉnh phím/chuột (commits `0e5ded1`, `a308106`)**:
  - `0e5ded1`: kích hoạt chọn vùng dịch bằng **nút giữa của chuột (Middle Click)** qua `MouseManager` (`WH_MOUSE_LL`), chặn auto-scroll trên trình duyệt.
  - `a308106`: khung **Kích hoạt Chọn vùng dịch (Chuột hoặc Tổ hợp phím)** trong **Settings → Phím tắt**, ghi bất kỳ tổ hợp phím hoặc nút chuột nào (`Chuột giữa` / `Mouse4` / `Mouse5` + `Ctrl`/`Alt`/`Shift`), đồng bộ nhãn tức thì.
- **1. Xử lý SFX trong khung truyện đúng thứ tự đọc & đúng ngữ cảnh hành động** (`SpeechBubbleGrouper.cs`, `ComicTranslationPrompt.cs`, `RegionTranslationService.cs`, `RegionTranslationPopupWindow.xaml.cs`):
  - Phân tách rõ **Tiêu đề chương** (`BubbleKind.TitleOrSfx`, nhãn tím `Tiêu đề`, luôn đứng đầu popup, không đánh số) và **SFX trong khung** (`BubbleKind.Sfx`, nhãn xanh ngọc `SFX`, đứng đúng vị trí thứ tự đọc Phải → Trái giữa các bong bóng thoại, không đánh số).
  - Tự động gom các SFX giống nhau gần nhau (`WIPE` + `WIPE` → 1 mục `[SFX] WIPE WIPE`), giữ lặp khi dịch.
  - Bổ sung quy tắc prompt dịch SFX theo hành động/ngữ cảnh thoại lân cận kèm ví dụ bắt buộc `WIPE WIPE` → `Lau lau` (hoặc `Sột soạt`), tuyệt đối không dịch khô kiểu `Xét`. Thứ tự ca mẫu: `[1]` UWAHH/My first job... → `[SFX]` Lau lau → `[2]` NNGH/This rag...
- **2. Lưu flashcard 1 chạm ngay khi bấm chip từ + Khung tra ngay dưới thẻ bong bóng** (`OneTapVocabService.cs`, `RegionTranslationPopupWindow.xaml(.cs)`):
  - Bấm chip từ **Chưa biết** (xanh): lưu ngay vào kho từ + tạo thẻ Cloze kèm ngữ cảnh và ảnh cắt của đúng bong bóng, chip chuyển sang vàng **Đang học**, hiện thông báo `✓ Đã lưu: <từ> (+ thẻ Cloze)` kèm nút **`Hoàn tác`** trong 6 giây (bấm Hoàn tác xoá sạch từ + encounter + thẻ Cloze).
  - Khung tra nghĩa hiển thị **ngay bên dưới thẻ bong bóng chứa từ đó** (không phải kéo xuống cuối popup), có nghĩa offline, cách đọc, nút **`🔊 Phát âm`** (qua TTS đã cấu hình), và hai nút phụ **`Đã biết`** / **`Bỏ qua`**.
  - Bấm lại chip đã lưu hoặc từ Đã biết / Bỏ qua: chỉ mở khung tra, không tạo trùng, không tăng `EncounterCount`, không tự lưu lại.
- **Kiểm thử bắt buộc (`RST.Learning.Core.Tests`) — 70/70 Passed** (bổ sung `Regression_WipeWipePanel_GroupsRepeatedSfxInReadingOrder_AndPromptEnforcesActionMeaning` và `OneTapVocabSave_CreatesOneWordAndOneCard_ReclickDoesNotDuplicate_AndUndoDeletesCleanly`).

## Việc đang làm
- Hoàn tất build Release vào `app\`, commit và push lên `origin/feature/learning-layer`.

## Việc tiếp theo
- Mở `app\rst.exe`, bấm nút giữa chuột và trải nghiệm bấm 1 chạm lưu từ ngay trên chip + SFX `WIPE WIPE`.

## Vấn đề đang vướng
- Không có ở phần mã nguồn và kiểm thử (70/70 passed).

## Lệnh build/test gần nhất và kết quả
- **Lệnh 1 (Core + Regression Tests)**: `dotnet test learning\RST.Learning.Core.Tests\RST.Learning.Core.Tests.csproj -c Release --no-restore`
  - **Kết quả**: **PASSED** — `Total: 70, Passed: 70, Failed: 0, Skipped: 0` (920 ms).
- **Lệnh 2 (Release Build trực tiếp vào `app\`)**: `dotnet build RST.csproj -c Release --no-restore`
  - **Kết quả**: **SUCCEEDED** — `0 Error(s)`, `EXE=True`, `ONEOCR_DLL=True`, `ONEOCR_MODEL=True`, `ORT=True`.
