# Tiến độ Dự án — RSTGameTranslation (Learning Layer)

## Giai đoạn hiện tại
**Giai đoạn 4.6 (Đơn giản hoá 1 luồng duy nhất cho đọc truyện tranh: Khay hệ thống + `Ctrl+Alt+S` + Prompt dịch tự nhiên) — ĐÃ HOÀN TẤT**.

## Việc đã xong
- **Giai đoạn 0–4.5**: Audit, Core Foundation (DPAPI, SQLite v4, `ApiBudgetGuard`, `SafeOperationalLogger`, `LearningBridge`, `EngineStatusBadge`), Hồ sơ Xưng hô & Dịch lại tức thì, Tách từ EN/JA, Từ điển Offline SQLite, `LearningOverlayWindow`, `Fsrs5Scheduler` (FSRS-5), `VocabManagerWindow` (`Ctrl+Alt+V`), `FlashcardReviewWindow` (`Ctrl+Alt+R`), đóng gói OneOCR tự động, fallback OneOCR → Windows OCR minh bạch, chống 429 không bật hộp thoại lặp, chế độ Chọn vùng dịch (`Ctrl+Alt+S`) và Groq làm LLM chính.
- **Đơn giản hoá 1 luồng duy nhất (Single-Flow Comic Reading)**:
  - **Khởi động thẳng vào khay hệ thống (Tray-First)** (`src/App.xaml.cs`, `src/MainWindow.xaml.cs`): bỏ Splash, bỏ tạo `ChatBoxWindow`, **0 OCR nền, 0 API khi mở app hoặc cuộn trang**; đóng cửa sổ trạng thái thu gọn thẳng về khay hệ thống.
  - **Ẩn hoàn toàn UX thừa khỏi giao diện mặc định** (`src/MainWindow.xaml`, `src/SettingsWindow.xaml.cs`):
    - `MainWindow` thu gọn thành bảng trạng thái nhỏ (`CompactHomePanel`) chỉ gồm: trạng thái Sẵn sàng + `EngineStatusBadge`, hướng dẫn phím tắt (`Ctrl+Alt+S/V/R`), và 5 nút chính (`Chọn vùng dịch`, `Cài đặt Provider`, `Kho từ vựng`, `Ôn Flashcard`, `Hồ sơ Xưng hô`). Menu khay hệ thống đồng bộ gọn gàng.
    - `SettingsWindow` ẩn các tab cũ không thuộc luồng đọc truyện (Display Results, ChatBox, Overlay, vùng chụp cố định, Audio/Whisper, Clipboard), chỉ giữ: Provider (`Tab_Translation`), Ngôn ngữ (`Tab_Language`), Phím tắt (`Tab_HotKeys`), TTS (`Tab_TTS`), và Hồ sơ (`Tab_GameProfile`).
  - **Popup chọn vùng siêu gọn** (`src/Learning/UI/RegionTranslationPopupWindow.xaml`): chỉ hiển thị dòng trạng thái ngắn, cảnh báo fallback (nếu có), bản dịch tiếng Việt tự nhiên ở trên, câu gốc tách token tô màu theo trạng thái từ (Chưa biết = xanh, Đang học = vàng, Đã biết/Bỏ qua = không tô) ở dưới và khung tra từ/Lưu từ/Đã biết/Bỏ qua khi bấm vào từ. `Esc`, bấm ra ngoài hoặc nhấn `Ctrl+Alt+S` lần mới sẽ tự đóng/thay popup.
  - **Prompt dịch truyện tranh tiếng Việt tự nhiên** (`learning/RST.Learning.Core/RegionTranslate/ComicTranslationPrompt.cs`, `src/Learning/Bridge/LearningBridge.cs`): cấm dịch sát chữ kiểu word-for-word, chuẩn hoá chữ IN HOA trong bong bóng thoại, tuân thủ `[STORY CONSISTENCY RULES]`, kèm ví dụ chuẩn bắt buộc `"IS THIS THE STUDENT COUNCIL ROOM?"` → `"Đây là phòng hội học sinh à?"`.
  - **Cam kết 1 request/lượt chọn vùng**: tối đa 1 lượt gọi Groq cho mỗi lần kéo chọn (0 lượt nếu trùng cache); Google Translate miễn phí chỉ chạy khi Groq lỗi/hết quota kèm cảnh báo rõ trên popup.
- **Kiểm thử bắt buộc (`RST.Learning.Core.Tests`) — 61/61 Passed** (thêm `SingleFlowComicTests.cs` kiểm tra `ComicTranslationPrompt` với ví dụ `"IS THIS THE STUDENT COUNCIL ROOM?"`, 0 lượt gọi khi mở/cuộn, tối đa 1 lượt Groq mỗi lần kéo chọn, 0 lượt khi trùng cache, 0 lượt fallback Google khi Groq thành công).

## Việc đang làm
- Hoàn tất commit và push bản đơn giản hoá 1 luồng lên `origin/feature/learning-layer`.

## Việc tiếp theo
- Mở `app\rst.exe` (tự nằm gọn trong khay hệ thống), mở truyện tranh tiếng Anh trên trình duyệt và nhấn `Ctrl+Alt+S` để kéo chọn bong bóng thoại cần dịch/lưu từ.

## Vấn đề đang vướng
- Không có. Build `RST.csproj -c Release` đã ghi sạch trực tiếp vào `app\rst.exe` cùng đầy đủ `oneocr.dll`, `oneocr.onemodel`, `onnxruntime.dll`.

## Lệnh build/test gần nhất và kết quả
- **Lệnh 1 (Core + Single-Flow Comic Tests)**: `dotnet test learning\RST.Learning.Core.Tests\RST.Learning.Core.Tests.csproj -c Release --no-restore`
  - **Kết quả**: **PASSED** — `Total: 61, Passed: 61, Failed: 0, Skipped: 0` (634 ms).
- **Lệnh 2 (Release Build trực tiếp vào `app\`)**: `dotnet build RST.csproj -c Release --no-restore`
  - **Kết quả**: **SUCCEEDED** — `0 Error(s)`, `EXE=True`, `ONEOCR_DLL=True`, `ONEOCR_MODEL=True`, `ORT=True`.
