# Tiến độ Dự án — RSTGameTranslation (Learning Layer)

## Giai đoạn hiện tại
**Giai đoạn 0: Audit & Lập kế hoạch** (Chưa sửa code tính năng, chưa thêm thư viện/dữ liệu).

## Việc đã xong
- Kiểm tra cấu trúc repo (`RST.sln`, `RST.csproj`, `src/`, `app/`, `MakeReleaseZip.bat`, `.github/workflows/release.yml`) và môi trường `.NET SDK 10.0.201` (project target `net9.0-windows10.0.19041.0`).
- Audit đầy đủ luồng dữ liệu: Capture (`MainWindow`, `GraphicsCaptureService`) → OCR (`OneOCRManager`, `WindowsOCRManager`, `SpeechBubbleDetector`) → Gom khối (`CharacterBlockDetectionManager`, `Logic.MergeOverlappingTextBlocks`) → Dịch (`Logic.TranslateTextObjectsAsync`, `TranslationCache`, 11 `ITranslationService`) → Overlay (`MonitorWindow` click-through, `TextObject`).
- Audit toàn bộ 18 phím tắt mặc định trong `ConfigManager._hotKeyEntries` và `KeyboardShortcuts.cs` → phát hiện cả 3 phím dự kiến (`Alt+H`, `Alt+V`, `Alt+R`) đều trùng phím mặc định của RST.
- Audit cơ chế ngữ cảnh hiện có (`Game Profile`, `game_info`, `ChatBoxWindow.GetRecentOriginalTexts`, prompt của 11 nhà cung cấp dịch) và phân loại Nhóm A (7 LLM) vs Nhóm B (4 MT thuần).
- Đề xuất điểm tích hợp tối thiểu (`LearningBridge` / `LearningSnapshot`), kiến trúc tách riêng (`learning/RST.Learning.Core` + `src/Learning/`), danh sách thư viện/từ điển offline (giấy phép, dung lượng, cách đóng gói) và lộ trình 5 giai đoạn trong `docs/learning-layer-plan.md`.

## Việc đang làm
- Tạo nhánh `feature/learning-layer` và commit `docs/learning-layer-plan.md` + `PROGRESS.md` trên fork local (không push).
- Chờ người dùng chốt các quyết định thiết kế trước khi chuyển sang Giai đoạn 1.

## Việc tiếp theo
- Sau khi người dùng duyệt kế hoạch và chốt các lựa chọn (phím tắt, chính sách di chuyển API key cũ sang DPAPI, từ điển EN-VI bổ sung):
  1. Bắt đầu **Giai đoạn 1**: dựng project `learning/RST.Learning.Core` + `RST.Learning.Core.Tests`, cài đặt DPAPI secret store, SQLite schema, `ApiBudgetGuard`, `SafeOperationalLogger`, `LearningBridge` và `EngineStatusBadge`.

## Vấn đề đang vướng
- **Chưa restore NuGet packages** trên workspace local (`obj/project.assets.json` chưa có vì giai đoạn này không tải gói/dữ liệu). Khi sang Giai đoạn 1 cần chạy `dotnet restore` (có mạng) để build xác nhận baseline trước khi code.
- **Xung đột phím tắt mặc định**: `Alt+H` (Clear Selected Area), `Alt+V` (Swap Languages), `Alt+R` (Clear Areas) đang bị RST sử dụng — cần người dùng chốt bộ phím thay thế (`Ctrl+Alt+H/V/R` hoặc phương án khác).
- **Bảo mật kế thừa của RST gốc**: `ConfigManager.cs` hiện lưu API key dạng plaintext trong `app/config.txt` và `LogManager.cs` ghi prompt/text ra `last_llm_*.txt` — cần người dùng chốt mức độ can thiệp vào phần cũ (chỉ áp dụng cho lớp Học hay thêm tuỳ chọn nâng cấp bảo mật cho cả RST gốc).

## Lệnh build/test gần nhất và kết quả
- **Lệnh**: `dotnet build RST.csproj -c Release --no-restore`
- **Thời điểm**: 2026-12-27
- **Kết quả**: **FAILED (`NETSDK1004`)** — `Assets file 'D:\Projects\RSTGameTranslation\obj\project.assets.json' not found. Run a NuGet package restore to generate this file.` (Đúng dự kiến vì chưa chạy `dotnet restore` trong giai đoạn audit; `.NET SDK 10.0.201` đã sẵn sàng).
