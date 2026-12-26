# Tiến độ Dự án — RSTGameTranslation (Learning Layer)

## Giai đoạn hiện tại
**Giai đoạn 0: Hoàn tất Audit & Chốt thiết kế** (Sẵn sàng chuyển sang Giai đoạn 1 khi người dùng xác nhận).

## Việc đã xong
- Kiểm tra cấu trúc repo (`RST.sln`, `RST.csproj`, `src/`, `app/`, `MakeReleaseZip.bat`, `.github/workflows/release.yml`) và môi trường `.NET SDK 10.0.201` (project target `net9.0-windows10.0.19041.0`).
- Audit đầy đủ luồng dữ liệu: Capture (`MainWindow`, `GraphicsCaptureService`) → OCR (`OneOCRManager`, `WindowsOCRManager`, `SpeechBubbleDetector`) → Gom khối (`CharacterBlockDetectionManager`, `Logic.MergeOverlappingTextBlocks`) → Dịch (`Logic.TranslateTextObjectsAsync`, `TranslationCache`, 11 `ITranslationService`) → Overlay (`MonitorWindow` click-through, `TextObject`).
- Audit toàn bộ 18 phím tắt mặc định trong `ConfigManager._hotKeyEntries` và `KeyboardShortcuts.cs` → phát hiện xung đột và chốt bộ phím tắt không trùng: `Ctrl+Alt+H`, `Ctrl+Alt+V`, `Ctrl+Alt+R`, `Esc` cục bộ.
- Audit cơ chế ngữ cảnh hiện có (`Game Profile`, `game_info`, `ChatBoxWindow.GetRecentOriginalTexts`, prompt của 11 nhà cung cấp dịch) và phân loại Nhóm A (7 LLM) vs Nhóm B (4 MT thuần).
- Chốt đầy đủ 4 quyết định kiến trúc (phím tắt, DPAPI + Privacy Mode cho `LogManager`, bổ sung từ điển Anh–Việt offline, tự tạm dừng/khôi phục Auto-OCR khi vào/thoát chế độ Học) trong `docs/learning-layer-plan.md`.
- Tạo nhánh `feature/learning-layer` và commit tài liệu kế hoạch + tiến độ.

## Việc đang làm
- Chờ xác nhận bắt đầu triển khai **Giai đoạn 1**.

## Việc tiếp theo
- Chạy `dotnet restore` + `dotnet build RST.csproj -c Release` để xác nhận baseline build xanh.
- Triển khai **Giai đoạn 1**: dựng `learning/RST.Learning.Core` + `learning/RST.Learning.Core.Tests`, cài đặt `DpapiSecretStore`, `SafeOperationalLogger`, Privacy Mode cho `LogManager`, `LearningDbContext` (SQLite), `ApiBudgetGuard`, `LearningBridge` (`LearningSnapshot`) và `EngineStatusBadge`.

## Vấn đề đang vướng
- **Chưa restore NuGet packages** trên workspace local (`obj/project.assets.json` chưa có vì Giai đoạn 0 không tải gói/dữ liệu). Sẽ chạy `dotnet restore` ngay ở bước đầu Giai đoạn 1.

## Lệnh build/test gần nhất và kết quả
- **Lệnh**: `dotnet build RST.csproj -c Release --no-restore`
- **Thời điểm**: 2026-12-27
- **Kết quả**: **FAILED (`NETSDK1004`)** — `Assets file 'D:\Projects\RSTGameTranslation\obj\project.assets.json' not found. Run a NuGet package restore to generate this file.` (Đúng dự kiến vì chưa chạy `dotnet restore` trong giai đoạn audit; `.NET SDK 10.0.201` đã sẵn sàng).
