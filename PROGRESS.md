# Tiến độ Dự án — RSTGameTranslation (Learning Layer)

## Giai đoạn hiện tại
**Giai đoạn 4.14 (Tiêu đề 1 từ `PRESIDENT` + Sửa lỗi đuôi bong bóng 2 cột + Chuẩn hoá `sO`/`YOu` & tách `NOI` + Cài từ điển offline 1 chạm tự giải nén `.tar.xz`/`.gz`/`.zip`) — ĐÃ HOÀN TẤT**.

## Việc đã xong
- **Giai đoạn 0–4.13**: Audit, Core Foundation (DPAPI, SQLite v4, `ApiBudgetGuard`, `SafeOperationalLogger`, `LearningBridge`, `EngineStatusBadge`), Hồ sơ Xưng hô (truyền bundle + 4 cặp thoại gần nhất + ghi lịch sử phiên + nhắc mở hồ sơ trên popup), Tách từ EN/JA, Từ điển Offline SQLite, `LearningOverlayWindow`, `Fsrs5Scheduler`, `VocabManagerWindow`, `FlashcardReviewWindow`, đóng gói OneOCR tự động, chế độ Chọn vùng dịch, đơn giản hoá 1 luồng chạy nền khay hệ thống, dịch nhiều bong bóng trong 1 request, SFX trong khung đứng đúng thứ tự đọc + gom SFX lặp `WIPE WIPE`, lưu từ 1 chạm + Hoàn tác + khung tra ngay dưới thẻ.
- **Trigger chọn vùng bằng chuột & tuỳ chỉnh phím/chuột (commits `0e5ded1`, `a308106`)**:
  - `0e5ded1`: kích hoạt chọn vùng dịch bằng **nút giữa của chuột (Middle Click)** qua `MouseManager` (`WH_MOUSE_LL`), chặn auto-scroll trên trình duyệt.
  - `a308106`: khung **Kích hoạt Chọn vùng dịch (Chuột hoặc Tổ hợp phím)** trong **Settings → Phím tắt**, ghi bất kỳ tổ hợp phím hoặc nút chuột nào (`Chuột giữa` / `Mouse4` / `Mouse5` + `Ctrl`/`Alt`/`Shift`), đồng bộ nhãn tức thì.
- **Sửa hồi quy khung `PRESIDENT` (`SpeechBubbleGrouper.cs`)**:
  1. **Phân loại Tiêu đề chương 1 từ (`PRESIDENT`)**: chữ lớn nằm tách biệt phía trên toàn bộ bong bóng thoại (không phải SFX kết thúc bằng `!`/`~` hay SFX lặp) được gắn nhãn **`Tiêu đề`** (`BubbleKind.TitleOrSfx`, nhãn tím, đứng đầu, không đánh số), không bị gắn nhầm `SFX`.
  2. **Sửa lỗi đẩy dòng xuống đuôi bong bóng 2 cột**: trong `SplitIntoOrderedSubColumns`, mọi dòng nằm trong phạm vi Y của hai cột con được gán chặt vào cột Trái hoặc Phải theo `CenterX` so với `splitX`, tuyệt đối không đẩy dòng hơi rộng (`BETTER`, `LIKE I DIDN'T`) xuống cuối câu (`bottomBridge`). Ca mẫu ghép sạch: `"NO I DIDN'T HATE IT... IT'S NOT LIKE I DIDN'T LIKE IT OR ANYTHING... ...BUT PLEASE TAKE BETTER CARE OF YOUR CHASTITY!"`.
  3. **Chuẩn hoá hoa thường OCR & tách từ dính** (`NormalizeComicOcrText`): sửa lỗi hoa thường lẫn trong bong bóng IN HOA (`sO` → `SO`, `YOu` → `YOU`) và tách từ dính chữ `I` mỏng (`NOI` → `NO I`, `SOI` → `SO I`, `BUTI` → `BUT I`) có kiểm chứng từ điển, tránh dịch nhầm thành `"Noi không ghét đâu"`.
- **Cài Từ điển Offline 1 chạm trong app (`DictionaryImporter.cs`, `DictionaryManagerWindow.xaml(.cs)`, `RegionTranslationPopupWindow.xaml.cs`)**:
  - Hỗ trợ tải trực tiếp + tự giải nén tự động **`.tar.xz`** (qua `tar.exe` tích hợp sẵn của Windows), **`.gz`**, **`.zip`** và nạp vào SQLite cho cả 4 gói (**JMdict**, **KANJIDIC2**, **Open English WordNet**, **FreeDict Anh–Việt**) — người dùng không phải mở trình duyệt hay giải nén tay.
  - Thêm nút **`Tải & nạp tất cả (4 gói, ~32 MB)`** + thanh tiến trình từng gói + báo lỗi mạng rõ và cho thử lại trong `DictionaryManagerWindow`.
  - Thêm nút **`Cài từ điển offline`** ngay trong khung tra nghĩa trên popup khi chưa cài; cài xong tự làm mới và hiện nghĩa ngay không cần khởi động lại app.
- **Kiểm thử bắt buộc (`RST.Learning.Core.Tests`) — 72/72 Passed** (bổ sung `Regression_PresidentPanel_ClassifiesTitle_OrdersTwoColumnBubbleWithoutTail_AndFixesOcrCasingAndNoi` và `DictionaryImporter_AutoExtractsZipArchive_AndLookupWorksImmediatelyWithoutRestart`).

## Việc đang làm
- Hoàn tất build Release vào `app\`, commit và push lên `origin/feature/learning-layer`.

## Việc tiếp theo
- Mở `app\rst.exe`, bấm nút **`Cài từ điển offline`** ngay trong khung tra (hoặc `Tải & nạp tất cả`) và kiểm chứng lại khung `PRESIDENT`.

## Vấn đề đang vướng
- Không có ở phần mã nguồn và kiểm thử (72/72 passed).

## Lệnh build/test gần nhất và kết quả
- **Lệnh 1 (Core + Regression Tests)**: `dotnet test learning\RST.Learning.Core.Tests\RST.Learning.Core.Tests.csproj -c Release --no-restore`
  - **Kết quả**: **PASSED** — `Total: 72, Passed: 72, Failed: 0, Skipped: 0` (894 ms).
- **Lệnh 2 (Release Build trực tiếp vào `app\`)**: `dotnet build RST.csproj -c Release --no-restore`
  - **Kết quả**: **SUCCEEDED** — `0 Error(s)`, `EXE=True`, `ONEOCR_DLL=True`, `ONEOCR_MODEL=True`, `ORT=True`.
