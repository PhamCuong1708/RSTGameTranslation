# Tiến độ Dự án — RSTGameTranslation (Learning Layer)

## Giai đoạn hiện tại
**Giai đoạn 4: Quản lý Từ vựng & Ôn Flashcard FSRS-5 — ĐÃ HOÀN TẤT** (Sẵn sàng chuyển sang Giai đoạn 5).

## Việc đã xong
- **Giai đoạn 0**: Audit toàn bộ repo, luồng OCR/dịch/overlay, phím tắt, ngữ cảnh 11 nhà cung cấp dịch, chốt 4 quyết định thiết kế trong `docs/learning-layer-plan.md`.
- **Giai đoạn 1 & 1.5**: Dựng `learning/RST.Learning.Core` + `RST.Learning.Core.Tests`, DPAPI store + di chuyển tự động API key sang DPAPI, SQLite schema, `ApiBudgetGuard` chặn thực sự tại `TranslationServiceFactory` (`BudgetGuardedTranslationService`), `SafeOperationalLogger`, Privacy Mode cho `LogManager`, `LearningBridge`, `EngineStatusBadge`, xác minh build Release & smoke-test `app\rst.exe`.
- **Giai đoạn 2**: Hồ sơ Xưng hô & Tên riêng Nhất quán (`StoryContextRepository`, 3 preset thể loại sửa được, gắn người nói + `"Không rõ / Dẫn truyện"`, `ContextPromptCompiler` giới hạn token, cảnh báo Nhóm B, cache invalidation theo `storyProfileVersion`, `StoryProfileWindow` + dịch lại tức thì không ghi đè bản cũ).
- **Giai đoạn 3**: Tokenizer EN/JA (`Lucene.Net.Analysis.Kuromoji` + `EnglishRuleTokenizer`), tính độ phủ từ vựng, từ điển offline SQLite (`JMdict`, `KANJIDIC2`, `Open English WordNet`, `FreeDict Anh–Việt`) + `DictionaryManagerWindow`, `VocabRepository` chống trùng `(language_code, lemma)`, `MediaCropStore`, `LearningOverlayWindow` (`Ctrl+Alt+H`, `Esc` cục bộ, tự tạm dừng/khôi phục Auto-OCR).
- **Giai đoạn 4**:
  - **Thuật toán `Fsrs5Scheduler`** (`learning/RST.Learning.Core/SRS/Fsrs5Scheduler.cs`):
    - Phiên bản: **FSRS-5** (theo đặc tả `open-spaced-repetition/fsrs4anki` v5.0 / `py-fsrs`), bộ 19 trọng số mặc định `w0..w18` (`0.40255, 1.18385, 3.173, 15.69105, 7.1949, 0.5345, 1.4604, 0.0046, 1.54575, 0.1192, 1.01925, 1.9395, 0.11, 0.29605, 2.2698, 0.2315, 2.9898, 0.51655, 0.6621`), `desired_retention = 0.90`.
    - Tính `stability`, `difficulty`, `due_utc` cho 4 mức **Again / Hard / Good / Easy** và dự báo khoảng cách ngày.
    - **Ngưỡng tự chuyển trạng thái `Đang học → Đã biết`**: khi thẻ ở trạng thái `Review`, `Stability >= 21 ngày`, `Reps >= 3` và được đánh giá `Good` hoặc `Easy` (nếu thẻ `Đã biết` bị đánh `Again` sẽ tự quay lại `Đang học`).
    - Nâng cấp SQLite v3 → v4 bổ sung `state_before`, `stability_before`, `difficulty_before`, `stability_after`, `difficulty_after` vào `review_logs` để sau này tối ưu tham số cá nhân.
  - **Thẻ Cloze & `FlashcardRepository`** (`ClozeCardBuilder.cs`, `FlashcardRepository.cs`):
    - Tự tạo **1 thẻ chính duy nhất** cho mỗi từ `Learning` (`UNIQUE(vocab_id)`), lưu từ trùng chỉ thêm ngữ cảnh mới vào `vocab_encounters` chứ không tạo thẻ trùng.
    - Mặt trước là câu ngữ cảnh gốc khoét trống (`[___]`) đúng vị trí từ (có xét word boundary cho tiếng Anh) kèm ảnh cắt vùng chữ; mặt sau là từ, cách đọc, nghĩa và bản dịch câu.
  - **`VocabManagerWindow` (`Ctrl+Alt+V`) & `VocabExporter`**:
    - Tìm kiếm, lọc theo Truyện/Game (`ActiveProfile`), Ngôn ngữ (`en/ja`), Trạng thái (`Chưa biết / Đang học / Đã biết / Bỏ qua`).
    - Sửa nghĩa/ngữ cảnh/ghi chú/trạng thái, phát âm lại từ hoặc câu qua TTS sẵn có của RST, xoá từ có hộp thoại xác nhận.
    - Xuất **CSV (RFC-4180 UTF-8)** và xuất **Anki (`.tsv` kèm `#separator:tab`, `#html:false`, `#tags column:7` và Cloze `{{c1::...}}`)** kèm hướng dẫn nhập vào Anki ngay trong app.
  - **`FlashcardReviewWindow` (`Ctrl+Alt+R`)**:
    - Hàng đợi thẻ đến hạn hôm nay, hiện Cloze + ảnh cắt, **`Space`** để lật thẻ, **`1–4`** cho `Again/Hard/Good/Easy` kèm dự báo khoảng cách ngày, **`Esc`** cục bộ để đóng, thống kê buổi ôn (số thẻ đã ôn, tỉ lệ đúng %, còn lại). **100% offline, không gọi AI trong lúc ôn.**
  - **Kiểm thử bắt buộc (`RST.Learning.Core.Tests`) — 55/55 Passed** + Build Release `RST.csproj` 0 lỗi.

## Việc đang làm
- Commit và push toàn bộ Giai đoạn 4 lên `origin/feature/learning-layer`.

## Việc tiếp theo
- **Giai đoạn 5 — Hoàn thiện, Kiểm thử Hồi quy & Sẵn sàng Mở rộng**:
  1. Kiểm thử hồi quy toàn bộ luồng overlay cũ (Win10/Win11, DPI scaling, Manga Mode, Multi-area) và kiểm tra thủ công các phím tắt `Ctrl+Alt+H / V / R`.
  2. Kiểm tra rò rỉ bộ nhớ ảnh bitmap và xác minh log tuyệt đối không chứa dữ liệu nhạy cảm.

## Vấn đề đang vướng
- Khi chạy smoke-test `app\rst.exe` tự động trong phiên này, hộp thoại UAC của Windows bị huỷ/timeout (`The operation was canceled by the user`) nên chưa lấy được `ops.log` mới từ lần chạy này; tuy nhiên `RST.csproj` biên dịch Release 0 lỗi và toàn bộ migration SQLite v4 đã được kiểm thử qua 55/55 unit test. Bạn có thể mở trực tiếp `app\rst.exe` và bấm Yes trên UAC để thử ngay 3 phím tắt `Ctrl+Alt+H / V / R`.

## Lệnh build/test gần nhất và kết quả
- **Lệnh 1 (Core + Phase 4 Tests)**: `dotnet test learning\RST.Learning.Core.Tests\RST.Learning.Core.Tests.csproj -c Release --no-restore`
  - **Kết quả**: **PASSED** — `Total: 55, Passed: 55, Failed: 0, Skipped: 0` (768 ms).
- **Lệnh 2 (WPF App Release Build)**: `dotnet build RST.csproj -c Release --no-restore`
  - **Kết quả**: **SUCCEEDED** — `0 Error(s)`, `6 Warning(s)` (cảnh báo sẵn có của upstream).
- **Lệnh 3 (Smoke-test Runtime)**: `Start-Process app\rst.exe`
  - **Kết quả**: **UAC CANCELED/TIMEOUT** — `The operation was canceled by the user` (cần bấm Yes trên hộp thoại UAC khi mở trực tiếp).
