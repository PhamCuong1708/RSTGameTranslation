# Tiến độ Dự án — RSTGameTranslation (Learning Layer)

## Giai đoạn hiện tại
**Giai đoạn 2: Hồ sơ Xưng hô & Tên riêng Nhất quán + Dịch lại Tức thì — ĐÃ HOÀN TẤT** (Sẵn sàng chuyển sang Giai đoạn 3).

## Việc đã xong
- **Giai đoạn 0**: Audit toàn bộ repo, luồng OCR/dịch/overlay, phím tắt, ngữ cảnh 11 nhà cung cấp dịch, chốt 4 quyết định thiết kế trong `docs/learning-layer-plan.md`.
- **Giai đoạn 1 & 1.5**: Dựng `learning/RST.Learning.Core` + `RST.Learning.Core.Tests`, DPAPI store + di chuyển tự động API key từ `config.txt` sang DPAPI, SQLite schema, `ApiBudgetGuard` chặn thực sự tại `TranslationServiceFactory` (`BudgetGuardedTranslationService`), `SafeOperationalLogger`, Privacy Mode cho `LogManager`, `LearningBridge`, `EngineStatusBadge`, xác minh build Release & smoke-test `app\rst.exe`.
- **Giai đoạn 2**:
  - **Nâng cấp schema SQLite v1 → v2** (`LearningDbContext.cs`): bổ sung `genre_preset`, `honorific_rules` cho `story_profiles`; `original_name`, `age_group` cho `characters`; thêm bảng `dialogue_blocks` (gắn người nói/người nghe, `NULL` = `"Không rõ / Dẫn truyện"`) và `translation_versions` (lưu lịch sử phiên bản dịch không ghi đè).
  - **`StoryContextRepository.cs` + `StoryContextModels.cs` + `GenrePresets.cs`**:
    - CRUD đầy đủ `story_profiles` (đồng bộ 1-1 với `ActiveProfile` của RST), `characters`, `relationships` có hướng A→B, `glossary_terms`.
    - 3 preset thể loại sửa được: **Học đường (`tớ/cậu`)**, **Hiện đại lịch sự (`tôi/anh/chị`)**, **Kiếm hiệp (`ta/ngươi`, `huynh/đệ`)**.
    - Mọi thao tác sửa hồ sơ tự động tăng `story_profiles.version` nguyên tử trong SQLite.
  - **`ContextPromptCompiler.cs` + `TranslationCacheKeyBuilder.cs` + `RetranslationWorkflow.cs`**:
    - Biên dịch hồ sơ rút gọn + bảng quan hệ A→B + tên riêng/thuật ngữ + quy tắc hậu tố Nhật (`-san/-chan/-senpai`) + các cặp thoại gốc–dịch gần nhất dưới giới hạn token cứng cho **7 provider Nhóm A (LLM)**, yêu cầu nghiêm ngặt không tự đổi xưng hô/tên riêng.
    - **4 provider Nhóm B** (`Google Translate`, `Microsoft`, `Yandex`, `Firefox Translations`) trả cảnh báo rõ không hỗ trợ nhất quán xưng hô.
    - Gắn `storyProfileId` + `storyProfileVersion` vào `Logic.BuildTranslationCacheContext` → sửa hồ sơ là cache cũ tự vô hiệu ngay lập tức.
  - **UI `StoryProfileWindow.xaml(.cs)` + mở từ khay hệ thống (`MainWindow`)**:
    - Quản lý Hồ sơ & Preset, Nhân vật, Quan hệ A→B, Tên riêng/Thuật ngữ, và tab **Sửa Xưng hô & Dịch lại** (gắn người nói cho từng khối gồm `"Không rõ / Dẫn truyện"`, xem lịch sử các phiên bản dịch cũ không ghi đè, hiện ước tính số khối/lượt gọi/token trước khi chạy, dịch lại khung hình hiện tại hoặc cả buổi qua `ApiBudgetGuard`).
  - **Kiểm thử bắt buộc (`RST.Learning.Core.Tests`) — 42/42 Passed**:
    - Hội thoại 12 khối tiếng Nhật giữ nhất quán 1 cặp xưng hô + tên riêng; sửa `cậu` → `anh` rồi dịch lại cập nhật toàn bộ khối, giữ nguyên bản cũ trong `translation_versions`, cache key đổi nên không trả bản dịch cũ (`PronounConsistencyEndToEndTests`).
    - Unit test repository, presets, gắn người nói `null`, compiler giới hạn token, cảnh báo Nhóm B, cache invalidation (`StoryContextRepositoryTests`, `ContextPromptCompilerTests`).

## Việc đang làm
- Commit và push toàn bộ Giai đoạn 2 lên `origin/feature/learning-layer`.

## Việc tiếp theo
- **Giai đoạn 3 — Tách từ (EN/JA), Từ điển Offline (JMdict/KANJIDIC2/WordNet + Anh–Việt) & Learning Overlay (`Ctrl+Alt+H`, `Esc` cục bộ)**:
  1. Tích hợp `JapaneseKuromojiTokenizer` (`Lucene.Net.Analysis.Kuromoji`) + `EnglishRuleTokenizer`.
  2. Xây dịch vụ tra cứu & nạp từ điển offline SQLite trong `%AppData%\RSTGameTranslation\learning\dicts\`.
  3. Xây `LearningOverlayWindow` tương tác trên `LearningSnapshot` (tự tạm dừng Auto-OCR, click từ tra offline, cắt ảnh khung hình, nút hỏi AI giải thích chủ động qua `ApiBudgetGuard`, nút lưu từ vựng).

## Vấn đề đang vướng
- Không có.

## Lệnh build/test gần nhất và kết quả
- **Lệnh 1 (Core + Phase 2 Tests)**: `dotnet test learning\RST.Learning.Core.Tests\RST.Learning.Core.Tests.csproj -c Release --no-restore`
  - **Kết quả**: **PASSED** — `Total: 42, Passed: 42, Failed: 0, Skipped: 0` (610 ms).
- **Lệnh 2 (WPF App Release Build)**: `dotnet build RST.csproj -c Release --no-restore`
  - **Kết quả**: **SUCCEEDED** — `0 Error(s)`, `6 Warning(s)` (cảnh báo sẵn có của upstream), xuất `app\rst.exe` + `app\rst.dll`.
