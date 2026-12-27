# Tiến độ Dự án — RSTGameTranslation (Learning Layer)

## Giai đoạn hiện tại
**Giai đoạn 4.5 (Sửa lỗi dùng thật + Chế độ Chọn vùng dịch cho truyện tranh + Groq làm LLM chính) — ĐÃ HOÀN TẤT**.

## Việc đã xong
- **Giai đoạn 0–4**: Audit, Core Foundation (DPAPI, SQLite v4, `ApiBudgetGuard`, `SafeOperationalLogger`, Privacy Mode, `LearningBridge`, `EngineStatusBadge`), Hồ sơ Xưng hô & Dịch lại tức thì (`StoryContextRepository`, `ContextPromptCompiler`, `StoryProfileWindow`), Tách từ EN/JA (`Kuromoji` + `EnglishRuleTokenizer`), Từ điển Offline SQLite (`JMdict`, `KANJIDIC2`, `Open English WordNet`, `FreeDict Anh–Việt`), `LearningOverlayWindow` (`Ctrl+Alt+H`), `Fsrs5Scheduler` (FSRS-5), `VocabManagerWindow` (`Ctrl+Alt+V`, xuất CSV/Anki), `FlashcardReviewWindow` (`Ctrl+Alt+R`).
- **A. Sửa lỗi dùng thật**:
  - **A1. Đóng gói OneOCR tự động** (`RST.csproj`): bổ sung `<None Include="app\OneOcr\oneocr.dll" CopyToOutputDirectory="PreserveNewest" Link="oneocr.dll" />` và `oneocr.onemodel` — đã xác minh build vào thư mục sạch ra đủ `rst.exe`, `oneocr.dll`, `oneocr.onemodel` và `onnxruntime.dll` không cần copy tay.
  - **A2. Fallback OneOCR → Windows OCR minh bạch** (`OneOCRManager.cs`, `Logic.cs`, `LearningBridge.cs`): khi OneOCR thiếu model hoặc lỗi nạp DLL/pipeline, báo rõ lên `EngineStatusBadge` và tự chuyển sang Windows OCR kèm lý do fallback, không chỉ ghi log ẩn.
  - **A3. Chống vượt quota & 429 không bật hộp thoại lặp**:
    - `ApiBudgetGuard.cs`: bổ sung giới hạn tốc độ cấu hình được theo từng provider (`MinIntervalMs`, `MaxRequestsPerMinute`) và `RecordRateLimitBackoff(provider, retryAfter)` tôn trọng header `Retry-After` khi gặp HTTP 429 (`GeminiTranslationService.cs`, `GroqTranslationService.cs`).
    - `TranslationErrorNotifier.cs`: thay hộp thoại modal `MessageBox.Show` bằng cảnh báo **không modal** hiển thị một lần trên `EngineStatusBadge`, tránh lặp popup khi 429.
- **B. Chế độ Chọn vùng dịch mặc định cho truyện tranh (`Ctrl+Alt+S`)**:
  - `RegionSelectionOverlayWindow.xaml(.cs)`: lớp phủ toàn màn hình kéo chuột khoanh đúng bong bóng/đoạn cần dịch; chưa chọn vùng thì **0 OCR, 0 API**, trang gốc giữ nguyên; giữ nguyên chế độ dịch cả trang (`Alt+G`) cho game/tiếng Nhật.
  - `RegionPopupPlacer.cs` + `RegionTranslationPopupWindow.xaml(.cs)`: thả chuột mới OCR đúng vùng chọn rồi dịch; popup đặt **bên cạnh** vùng chọn (ưu tiên Phải → Trái → Dưới → Trên, không che chữ gốc), hiển thị câu gốc tách token bấm được (Chưa biết = xanh, Đang học = vàng, Đã biết/Bỏ qua = không tô), bản dịch tiếng Việt theo hồ sơ xưng hô, tra offline + lưu từ kèm ngữ cảnh vùng chọn + ảnh cắt + tự tạo thẻ Cloze; `Esc` hoặc bấm ra ngoài để đóng, kéo vùng mới thay popup cũ.
  - `RegionTranslationService.cs`: cache theo nội dung vùng chọn + `storyProfileVersion` (chọn lại cùng nội dung tốn 0 API; sửa hồ sơ xưng hô tự vô hiệu cache).
- **C. Groq làm LLM chính bên cạnh Gemini + Dự phòng Google Translate miễn phí minh bạch**:
  - `SettingsWindow.xaml(.cs)`: bổ sung model Groq phổ biến (`llama-3.3-70b-versatile`, `llama-3.1-8b-instant`, `qwen/qwen3-32b`, `openai/gpt-oss-120b`), API key lưu DPAPI, nút **"Kiểm tra kết nối"** gửi 1 lượt gọi thử qua `ApiBudgetGuard` khi người dùng chủ động bấm.
  - Khi provider chính (Groq/Gemini) lỗi hoặc chạm 429/quota, fallback sang Google Translate miễn phí kèm cảnh báo tường minh trên popup & `EngineStatusBadge` (*"Fallback: Groq → Google Translate miễn phí — không đảm bảo nhất quán xưng hô"*).
- **Kiểm thử bắt buộc (`RST.Learning.Core.Tests`) — 59/59 Passed** (thêm `RegionTranslateAndRateLimitTests.cs`).

## Việc đang làm
- Commit và push toàn bộ phần A/B/C lên `origin/feature/learning-layer`.

## Việc tiếp theo
- Đóng tiến trình `rst.exe` cũ (nếu đang mở trên khay hệ thống), chạy `dotnet build RST.csproj -c Release` để cập nhật `app\rst.exe` mới nhất và dùng thử ngay `Ctrl+Alt+S` (Chọn vùng dịch), `Ctrl+Alt+H/V/R` trên truyện tiếng Anh.

## Vấn đề đang vướng
- Khi chạy `dotnet build RST.csproj -c Release` vào thư mục `app\` trong phiên này, tiến trình `rst.exe` (PID 17576) đang mở trên máy khoá file `app\RST.Learning.Core.dll` và `app\oneocr.dll`; đã xác minh build sạch vào thư mục tạm thành công **0 Error(s)** và tự động copy đủ `rst.exe`, `oneocr.dll`, `oneocr.onemodel`, `onnxruntime.dll`.

## Lệnh build/test gần nhất và kết quả
- **Lệnh 1 (Core + A/B/C Tests)**: `dotnet test learning\RST.Learning.Core.Tests\RST.Learning.Core.Tests.csproj -c Release --no-restore`
  - **Kết quả**: **PASSED** — `Total: 59, Passed: 59, Failed: 0, Skipped: 0` (742 ms).
- **Lệnh 2 (Clean Release Build + OneOCR Auto-Copy Verification)**: `dotnet build RST.csproj -c Release --no-restore -p:OutputPath=tempbuild_verify\`
  - **Kết quả**: **SUCCEEDED** — `0 Error(s)`, `EXE=True`, `ONEOCR_DLL=True`, `ONEOCR_MODEL=True`, `ORT=True`.
