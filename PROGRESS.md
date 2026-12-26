# Tiến độ Dự án — RSTGameTranslation (Learning Layer)

## Giai đoạn hiện tại
**Giai đoạn 1 + Xác minh Baseline Release — HOÀN TẤT 100%** (Sẵn sàng chuyển sang Giai đoạn 2).

## Việc đã xong
- **Giai đoạn 0**: Audit toàn bộ repo, luồng OCR/dịch/overlay, phím tắt, ngữ cảnh 11 nhà cung cấp dịch, chốt 4 quyết định thiết kế trong `docs/learning-layer-plan.md`.
- **Giai đoạn 1**: Dựng `learning/RST.Learning.Core` + `RST.Learning.Core.Tests`, DPAPI store, SQLite schema, `SafeOperationalLogger`, Privacy Mode cho `LogManager`, `LearningBridge` và `EngineStatusBadge`.
- **Xác minh & Siết chặt trước Giai đoạn 2**:
  - **(1) Build `RST.csproj` bản Release & Smoke-test `app\rst.exe` — THÀNH CÔNG**:
    - Sau khi cài Windows 10 SDK `10.0.19041.0` và chạy `dotnet restore RST.csproj` (để nạp đầy đủ `e_sqlite3.dll` + bộ `SQLitePCLRaw` vào `app\`), `dotnet build RST.csproj -c Release --no-restore` biên dịch thành công (**0 Error**, chỉ còn 3 cảnh báo sẵn có từ code upstream `Direct3D11Helper.cs` và `app.manifest`).
    - Chạy thử `app\rst.exe`: ứng dụng khởi động ổn định (`PROCESS_ALIVE=True`), không có `crash_log.txt`, khởi tạo thành công `%AppData%\RSTGameTranslation\learning\learning.db` và ghi đúng sự kiện vận hành `learning_bridge_initialized` vào `%AppData%\RSTGameTranslation\learning\logs\ops.log`.
  - **(2) `ApiBudgetGuard` chặn lượt gọi dịch thật**:
    - Gắn decorator `BudgetGuardedTranslationService` tại `TranslationServiceFactory.CreateService()` cho mọi provider cloud trả phí (`Gemini`, `ChatGPT`, `Groq`, `Mistral`, `Custom API`, `Google Translate Cloud`), chặn trước khi gửi HTTP nếu chạm hạn mức ngày và cập nhật token thật/ước lượng qua `TokenUsageExtractor`.
  - **(3) Di chuyển an toàn API key plaintext → Windows DPAPI**:
    - `ApiKeyMigrationService` tự động mã hoá key cũ từ `config.txt` sang DPAPI gắn tài khoản Windows + endpoint, xác minh giải mã khớp 100% rồi mới thay plaintext bằng `<dpapi>`.
    - Toàn bộ getter/setter API key trong `ConfigManager.cs` đọc/ghi qua DPAPI; `ApiKeysWindow.xaml.cs` không hiện cả dạng che một phần.
  - Bộ unit test `RST.Learning.Core.Tests`: **33/33 Passed**.

## Việc đang làm
- Cập nhật `PROGRESS.md`, commit và push lên `origin/feature/learning-layer`.

## Việc tiếp theo
- **Giai đoạn 2 — Hồ sơ Xưng hô & Tên riêng Nhất quán + Dịch lại Tức thì**:
  1. Xây `StoryContextRepository` (CRUD `story_profiles`, `characters`, `relationships` A→B, `glossary_terms` trong SQLite, tự đồng bộ theo `ActiveProfile` của RST).
  2. Xây `ContextPromptCompiler` (biên dịch bảng xưng hô + tên riêng giới hạn token cho 7 provider Nhóm A + cặp thoại gốc–dịch gần nhất).
  3. Gắn `storyProfileVersion` vào `Logic.BuildTranslationCacheContext` để tự vô hiệu hoá cache khi sửa xưng hô.
  4. Xây UI `StoryProfileWindow` + luồng "Sửa xưng hô & Dịch lại" tức thì và unit test cho Giai đoạn 2.

## Vấn đề đang vướng
- Không còn vướng mắc chặn tiến độ. *(Lưu ý nhỏ: `app\rst.exe` chạy ở chế độ elevated theo `app.manifest` của RST gốc, nên khi smoke-test bằng script không-admin không gọi `Stop-Process` ép tắt được — chỉ cần đóng cửa sổ bình thường).*

## Lệnh build/test gần nhất và kết quả
- **Lệnh 1 (Core + Unit Tests)**: `dotnet test learning\RST.Learning.Core.Tests\RST.Learning.Core.Tests.csproj -c Release --no-restore`
  - **Kết quả**: **PASSED** — `Total: 33, Passed: 33, Failed: 0, Skipped: 0` (463 ms).
- **Lệnh 2 (WPF App Release Build)**: `dotnet build RST.csproj -c Release --no-restore`
  - **Kết quả**: **SUCCEEDED** — `0 Error(s)`, `6 Warning(s)` (cảnh báo sẵn có của upstream), xuất `app\rst.exe` + `app\rst.dll` + `app\e_sqlite3.dll`.
- **Lệnh 3 (Smoke-test Runtime)**: chạy `app\rst.exe` từ thư mục `app\`
  - **Kết quả**: **PASSED** — `PROCESS_ALIVE=True`, `CRASH_LOG_EXISTS=False`, `LEARNING_DB_EXISTS=True`, `ops.log` ghi `learning_bridge_initialized`.
