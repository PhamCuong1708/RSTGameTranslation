# Tiến độ Dự án — RSTGameTranslation (Learning Layer)

## Giai đoạn hiện tại
**Giai đoạn 1: Nền tảng Core, Bảo mật, Quota & Minh bạch Engine — ĐÃ HOÀN TẤT** (Sẵn sàng chuyển sang Giai đoạn 2).

## Việc đã xong
- **Giai đoạn 0**: Audit toàn bộ repo, luồng OCR/dịch/overlay, phím tắt, ngữ cảnh 11 nhà cung cấp dịch, chốt 4 quyết định thiết kế trong `docs/learning-layer-plan.md`.
- **Giai đoạn 1**:
  - Dựng 2 project tách biệt: `learning/RST.Learning.Core` (`net9.0-windows`) và `learning/RST.Learning.Core.Tests` (`xUnit`), gắn vào `RST.sln` và tham chiếu từ `RST.csproj`.
  - Triển khai các dịch vụ lõi trong `learning/RST.Learning.Core/`:
    - `Storage/LearningPaths.cs`: quản lý thư mục cục bộ `%AppData%\RSTGameTranslation\learning\`.
    - `Logging/SafeOperationalLogger.cs`: log vận hành JSONL có xoay vòng 2 MB, chỉ ghi event + error code, tuyệt đối không ghi key/text/prompt/tiêu đề.
    - `Security/DpapiSecretStore.cs`: mã hoá API key bằng Windows DPAPI (`CurrentUser`) gắn entropy `SHA256(providerId + normalizedEndpointUrl)` — đổi endpoint tự vô hiệu hoá key, không bao giờ trả key cho UI.
    - `Storage/LearningDbContext.cs`: khởi tạo SQLite (WAL + foreign keys) với schema đầy đủ cho `story_profiles`, `characters`, `relationships`, `glossary_terms`, `vocab_items`, `cards`, `review_logs`, `ai_usage_daily`.
    - `CostControl/ApiBudgetGuard.cs`: theo dõi lượt gọi/token theo buổi và theo ngày trong SQLite, chặn vượt hạn mức cấu hình.
    - `Models/LearningSnapshot.cs` & `Models/EngineStatusInfo.cs` (`ProviderCapabilityCatalog` phân loại 7 provider Nhóm A / 4 provider Nhóm B).
  - Triển khai tích hợp tối thiểu với RST trong `src/Learning/`:
    - `Bridge/LearningBridge.cs`: giữ 1-slot khung hình gần nhất trong RAM và đóng gói `LearningSnapshot` bất biến kèm `BoundsDip` + `BoundsPixel` + `DpiScale`.
    - `UI/EngineStatusBadge.xaml(.cs)`: hiển thị OCR engine, Translation engine/model, bộ đếm AI ngày/buổi, cảnh báo Nhóm B không hỗ trợ nhất quán xưng hô, và cảnh báo khi có fallback.
    - Gắn hook tối thiểu tại `MainWindow.xaml.cs` (3 dòng), `Logic.cs` (khởi tạo/đóng gói snapshot/dispose), `LogManager.cs` (Privacy Mode mặc định BẬT chặn ghi `last_llm_*.txt`/`last_ocr_response.json`), và `GoogleTranslateService.cs` (1 dòng báo fallback Microsoft/Yandex qua `LearningBridge.ReportFallback`).
  - Viết 17 unit test xUnit kiểm thử DPAPI, SQLite schema, `ApiBudgetGuard`, `SafeOperationalLogger`, `ProviderCapabilityCatalog` — **17/17 Passed**.

## Việc đang làm
- Hoàn tất commit Giai đoạn 1 trên nhánh `feature/learning-layer`.

## Việc tiếp theo
- **Giai đoạn 2 — Hồ sơ Xưng hô & Tên riêng Nhất quán + Dịch lại Tức thì**:
  1. Xây `StoryContextRepository` (CRUD `story_profiles`, `characters`, `relationships` A→B, `glossary_terms` trong SQLite, tự đồng bộ với `ActiveProfile` của RST).
  2. Xây `ContextPromptCompiler` (biên dịch bảng xưng hô + tên riêng giới hạn token cho 7 nhà cung cấp Nhóm A + tuỳ chọn cặp thoại gốc–dịch gần nhất).
  3. Gắn `storyProfileVersion` vào `Logic.BuildTranslationCacheContext` để tự vô hiệu hoá cache khi sửa xưng hô.
  4. Xây UI `StoryProfileWindow` + luồng "Sửa xưng hô & Dịch lại" tức thì và unit test cho Giai đoạn 2.

## Vấn đề đang vướng
- **Biên dịch `RST.csproj` trên máy hiện tại cần Windows 10 SDK (UAP `10.0.19041.0`)**: Khi chạy `dotnet build RST.csproj -c Release`, `cswinrt.exe` báo `Could not find the Windows SDK path in the registry` (máy hiện chưa cài thành phần UAP của Windows 10 SDK như CI trong `.github/workflows/release.yml`). `RST.Learning.Core` và `RST.Learning.Core.Tests` vẫn build và chạy test bình thường 100% cục bộ.

## Lệnh build/test gần nhất và kết quả
- **Lệnh 1 (Core + Unit Tests)**: `dotnet test learning\RST.Learning.Core.Tests\RST.Learning.Core.Tests.csproj -c Release --no-restore --verbosity normal`
  - **Kết quả**: **PASSED** — `Total: 17, Passed: 17, Warnings: 0, Errors: 0` (3.28s, chạy qua `RollForward=Major` trên `.NET 10.0.11`).
- **Lệnh 2 (Baseline WPF App)**: `dotnet build RST.csproj -c Release --no-restore`
  - **Kết quả**: **BLOCKED (môi trường)** — `cswinrt.exe`: `Could not find the Windows SDK path in the registry` (thiếu Windows 10 SDK UAP `10.0.19041.0` trên máy).
