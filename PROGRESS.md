# Tiến độ Dự án — RSTGameTranslation (Learning Layer)

## Giai đoạn hiện tại
**Giai đoạn 1.5 (Xác minh & Siết chặt trước Giai đoạn 2) — Hoàn tất mục (2) & (3); mục (1) đang chờ cài Windows 10 SDK UAP `10.0.19041.0` trên máy**.

## Việc đã xong
- **Giai đoạn 0**: Audit toàn bộ repo, luồng OCR/dịch/overlay, phím tắt, ngữ cảnh 11 nhà cung cấp dịch, chốt 4 quyết định thiết kế trong `docs/learning-layer-plan.md`.
- **Giai đoạn 1**: Dựng `learning/RST.Learning.Core` + `RST.Learning.Core.Tests`, DPAPI store, SQLite schema, `SafeOperationalLogger`, Privacy Mode cho `LogManager`, `LearningBridge` và `EngineStatusBadge`.
- **Xác minh & Siết chặt trước Giai đoạn 2**:
  - **(2) Chặn thực sự bằng `ApiBudgetGuard` trên đường gọi dịch thật**:
    - Thêm `TokenUsageExtractor` (phân loại provider cloud trả phí vs local/free; đọc token thật từ `usageMetadata` của Gemini và `usage` của OpenAI/Groq/Mistral/Custom API, fallback ước lượng theo ký tự).
    - Thêm decorator `BudgetGuardedTranslationService` bọc mọi provider cloud tại `TranslationServiceFactory.CreateService()` — gọi `TryAuthorizeCall()` **trước khi gửi HTTP**, chặn request + ghi log `budget_limit_reached` + hiện cảnh báo trên `EngineStatusBadge` nếu vượt hạn mức ngày, và gọi `RecordUsage()` ngay sau khi có kết quả.
  - **(3) Di chuyển an toàn API key plaintext (`app/config.txt`) → Windows DPAPI**:
    - Thêm `ApiKeyMigrationService`: quét toàn bộ 17 key API (đơn & danh sách xoay vòng `+++`), mã hoá vào DPAPI gắn với tài khoản Windows + endpoint chuẩn hoá, **xác minh giải mã khớp 100%** rồi mới thay bản plaintext trong `config.txt` bằng marker `<dpapi>` và lưu lại đĩa.
    - Cập nhật toàn bộ `Get*ApiKey` / `Set*ApiKey` / `GetApiKeysList` / `SaveApiKeysList` / `AddApiKey` / `GetCurrentApiKey` / `SetCurrentApiKey` trong `ConfigManager.cs` đọc/ghi qua DPAPI (không bao giờ ghi plaintext trở lại `config.txt`).
    - Cập nhật `ApiKeysWindow.xaml.cs` không hiện cả dạng che một phần (`xxxx...yyyy`), chỉ hiện `Key #N (DPAPI protected)`.
    - Kiểm tra `app/config.txt` hiện chưa tồn tại trong workspace (fork mới); khi chạy thực tế trên file `config.txt` cũ, quá trình di chuyển chạy tự động ở `ConfigManager.LoadConfig()`.
  - Mở rộng unit test lên **33/33 Passed** (thêm `TokenUsageExtractorTests` và `ApiKeyMigrationServiceTests`).

## Việc đang làm
- Commit và push bản cập nhật xác minh lên `origin/feature/learning-layer`, dừng lại báo cáo để người dùng kiểm tra môi trường Windows 10 SDK trước khi sang Giai đoạn 2.

## Việc tiếp theo
1. Cài **Windows 10 SDK `10.0.19041.0` (thành phần UAP / `OptionId.UWPCpp`)** trên máy và chạy lại `dotnet build RST.csproj -c Release` + mở thử `app\rst.exe` để chốt mục (1).
2. Sang **Giai đoạn 2 — Hồ sơ Xưng hô & Tên riêng Nhất quán + Dịch lại Tức thì** (`StoryContextRepository`, `ContextPromptCompiler`, cache invalidation theo `storyProfileVersion`, `StoryProfileWindow`).

## Vấn đề đang vướng
- **Mục (1) Build `RST.csproj` Release vẫn báo thiếu Windows 10 SDK trong registry**: Kiểm tra thực tế tại `C:\Program Files (x86)\Windows Kits\10` chỉ thấy duy nhất thư mục `UnionMetadata\Facade` (không có `10.0.19041.0\Windows.winmd`), và không có khóa registry `HKLM:\SOFTWARE\WOW6432Node\Microsoft\Microsoft SDKs\Windows\v10.0`. Do đó `cswinrt.exe` vẫn báo `Could not find the Windows SDK path in the registry` và chưa thể tạo `app\rst.exe` để chạy thử.

## Lệnh build/test gần nhất và kết quả
- **Lệnh 1 (Core + Unit Tests)**: `dotnet test learning\RST.Learning.Core.Tests\RST.Learning.Core.Tests.csproj -c Release --no-restore`
  - **Kết quả**: **PASSED** — `Total: 33, Passed: 33, Failed: 0, Skipped: 0` (463 ms).
- **Lệnh 2 (WPF App Release Build)**: `dotnet build RST.csproj -c Release --no-restore`
  - **Kết quả**: **FAILED (thiếu Windows 10 SDK UAP `10.0.19041.0`)** — `cswinrt.exe`: `Could not find the Windows SDK path in the registry`.
