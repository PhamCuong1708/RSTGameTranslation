# Tiến độ Dự án — RSTGameTranslation (Learning Layer)

## Giai đoạn hiện tại
**Giai đoạn 3: Tách từ EN/JA, Từ điển Offline & Learning Overlay — ĐÃ HOÀN TẤT** (Sẵn sàng chuyển sang Giai đoạn 4).

## Việc đã xong
- **Giai đoạn 0**: Audit toàn bộ repo, luồng OCR/dịch/overlay, phím tắt, ngữ cảnh 11 nhà cung cấp dịch, chốt 4 quyết định thiết kế trong `docs/learning-layer-plan.md`.
- **Giai đoạn 1 & 1.5**: Dựng `learning/RST.Learning.Core` + `RST.Learning.Core.Tests`, DPAPI store + di chuyển tự động API key từ `config.txt` sang DPAPI, SQLite schema, `ApiBudgetGuard` chặn thực sự tại `TranslationServiceFactory` (`BudgetGuardedTranslationService`), `SafeOperationalLogger`, Privacy Mode cho `LogManager`, `LearningBridge`, `EngineStatusBadge`, xác minh build Release & smoke-test `app\rst.exe`.
- **Giai đoạn 2**: Hồ sơ Xưng hô & Tên riêng Nhất quán (`StoryContextRepository`, 3 preset thể loại sửa được, gắn người nói + `"Không rõ / Dẫn truyện"`, `ContextPromptCompiler` giới hạn token, cảnh báo Nhóm B, cache invalidation theo `storyProfileVersion`, `StoryProfileWindow` + dịch lại tức thì không ghi đè bản cũ).
- **Giai đoạn 3**:
  - **Tokenizer EN/JA + Độ phủ từ vựng** (`learning/RST.Learning.Core/Tokenization/`):
    - Thêm `Lucene.Net.Analysis.Kuromoji` (Apache-2.0) cho `JapaneseKuromojiTokenizer`: tách từ Kanji/Kana, trả `Lemma` (dạng gốc), `Reading` (chuyển sang hiragana), `PartOfSpeech` và vị trí ký tự chính xác.
    - `EnglishRuleTokenizer`: tách từ theo quy tắc + lemmatize động từ/danh từ cơ bản & bất quy tắc (`running → run`, `was → be`, `studied → study`, `stories → story`).
    - `TokenizerRegistry.CalculateCoverage`: tính độ phủ từ vựng khung hình (loại trừ từ `Ignored` khỏi mẫu số).
  - **Từ điển Offline SQLite** (`learning/RST.Learning.Core/Dictionary/`):
    - Lưu cục bộ trong `%AppData%\RSTGameTranslation\learning\dicts\` (`jmdict_kanjidic.db`, `english_dict.db`), tra cứu **100% offline** không gọi mạng.
    - `DictionaryCatalog` khai báo rõ nguồn, dung lượng tải/đĩa ước tính và giấy phép/attribution cho cả 4 gói: **JMdict (CC BY-SA 4.0)**, **KANJIDIC2 (CC BY-SA 4.0)**, **Open English WordNet (CC BY 4.0)**, **FreeDict Anh–Việt (GPL-3.0 / CC BY-SA 3.0)**.
    - `DictionaryImporter` + `DictionaryManagerWindow`: chỉ tải/nhập 1 lần khi người dùng chủ động bấm và xác nhận dung lượng + giấy phép.
  - **Kho từ vựng chống trùng & Cắt ảnh khung hình** (`LearningDbContext` v3, `VocabRepository`, `MediaCropStore`):
    - Nâng cấp SQLite v2 → v3 với unique index `(language_code, lemma)` và bảng `vocab_encounters`.
    - Lưu từ kèm câu gốc, bản dịch, ảnh cắt vùng chữ (`%AppData%\...\media\`), `ActiveProfile`, thời gian; lưu trùng `(language_code, lemma)` sẽ tăng `encounter_count` và thêm ngữ cảnh mới, không tạo trùng.
  - **`LearningOverlayWindow` & phím tắt `Ctrl+Alt+H` / `Esc` cục bộ**:
    - Gắn phím tắt toàn cục `Ctrl+Alt+H` (`HOTKEY_LEARNING_MODE`) trong `ConfigManager` / `KeyboardShortcuts` / `MainWindow` (và mục khay hệ thống).
    - Tự tạm dừng Auto-OCR khi mở và tự khôi phục trạng thái cũ khi đóng (`Esc` cục bộ trong cửa sổ Học hoặc bấm lại `Ctrl+Alt+H`).
    - Hiển thị khung hình đóng băng, thanh độ phủ từ vựng, câu gốc tách token bấm được tô màu theo trạng thái (Chưa biết = xanh, Đang học = vàng, Đã biết/Bỏ qua = không tô).
    - Không tự gọi AI khi mở; nút *"Hỏi AI giải thích (tốn token)"* chỉ chạy khi người dùng chủ động bấm, đi qua `ApiBudgetGuard` và gắn nhãn `[Nguồn: AI - <Provider>]`.
  - **Kiểm thử bắt buộc (`RST.Learning.Core.Tests`) — 49/49 Passed** + Build Release 0 lỗi + Smoke-test `app\rst.exe` thành công.

## Việc đang làm
- Commit và push toàn bộ Giai đoạn 3 lên `origin/feature/learning-layer`.

## Việc tiếp theo
- **Giai đoạn 4 — Quản lý Từ vựng & Ôn Flashcard FSRS-5**:
  1. Triển khai `Fsrs5Scheduler` thuần C# theo đặc tả FSRS-5 kèm unit test vector chuẩn.
  2. Xây `VocabManagerWindow` (`Ctrl+Alt+V`: tìm kiếm, lọc theo truyện/ngôn ngữ/trạng thái, sửa ghi chú, phát âm lại qua TTS sẵn có, export CSV/Anki).
  3. Xây `FlashcardReviewWindow` (`Ctrl+Alt+R`: ôn tập có ảnh cắt + câu ngữ cảnh + dự báo khoảng cách ngày 4 nút Again/Hard/Good/Easy).

## Vấn đề đang vướng
- Không có.

## Lệnh build/test gần nhất và kết quả
- **Lệnh 1 (Core + Phase 3 Tests)**: `dotnet test learning\RST.Learning.Core.Tests\RST.Learning.Core.Tests.csproj -c Release --no-restore`
  - **Kết quả**: **PASSED** — `Total: 49, Passed: 49, Failed: 0, Skipped: 0` (530 ms).
- **Lệnh 2 (WPF App Release Build)**: `dotnet build RST.csproj -c Release --no-restore`
  - **Kết quả**: **SUCCEEDED** — `0 Error(s)`, `6 Warning(s)` (cảnh báo sẵn có của upstream).
- **Lệnh 3 (Smoke-test Runtime)**: chạy `app\rst.exe` từ thư mục `app\`
  - **Kết quả**: **PASSED** — `KUROMOJI_DLL=True`, `PROCESS_ALIVE=True`, `CRASH_LOG_EXISTS=False`, `LEARNING_DB_EXISTS=True`, `ops.log` ghi `learning_bridge_initialized`.
