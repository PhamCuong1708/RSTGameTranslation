# Tiến độ Dự án — RSTGameTranslation (Learning Layer)

## Giai đoạn hiện tại
**Giai đoạn 4.16 (Nhận diện khung truyện `MangaPanelSegmenter` + Thứ tự đọc phân cấp Panel → Bong bóng + Dải phân cách `Khung 1`/`Khung 2`) — ĐÃ HOÀN TẤT**.

## Việc đã xong
- **Giai đoạn 0–4.15**: Audit, Core Foundation (DPAPI, SQLite v4, `ApiBudgetGuard`, `SafeOperationalLogger`, `LearningBridge`, `EngineStatusBadge`), Hồ sơ Xưng hô, Tách từ EN/JA, Từ điển Offline SQLite (đã kiểm chứng tải nạp thật 4/4 gói: JMdict 151.778 mục, KANJIDIC2 6.554 mục, WordNet 203.371 mục, FVDP Anh–Việt 108.571 mục), `LearningOverlayWindow`, `Fsrs5Scheduler`, `VocabManagerWindow`, `FlashcardReviewWindow`, đóng gói OneOCR tự động, chế độ Chọn vùng dịch, trigger chuột giữa & bộ chọn trigger tuỳ chỉnh (`0e5ded1`, `a308106`), SFX `WIPE WIPE`, lưu từ 1 chạm + Hoàn tác + khung tra ngay dưới thẻ, sửa hồi quy `DISCOUNT NIPPLES` và `PRESIDENT`.
- **Nhận diện khung truyện & Thứ tự đọc phân cấp Panel → Bong bóng (`MangaPanelSegmenter.cs`, `SpeechBubbleGrouper.cs`, `LearningBridge.cs`, `RegionTranslationPopupWindow.xaml.cs`)**:
  1. **Cách nhận diện khung truyện (`MangaPanelSegmenter`)**: thuật toán thuần C# không thêm dependency ngoài, chạy trực tiếp trên ảnh grayscale của vùng chọn (thu nhỏ tối đa 600px, < 5ms). Ước lượng màu nền trang (khe trắng hoặc khe tối), cắt đệ quy XY-Cut theo khe ngăn cách panel (`>= 91%` pixel nền, ưu tiên khe có viền đen kề bên, vẫn chịu được bóng thoại/nét vẽ hơi tràn mép và panel hở viền), lọc bỏ vùng quá nhỏ/không có mực. Nếu nhận diện `< 2` panel đáng tin cậy (ảnh game, một khung duy nhất, một bong bóng) thì tự động rơi về cách sắp xếp hiện tại (`PanelIndex = 0`).
  2. **Quy tắc thứ tự đọc phân cấp**:
     - Tiêu đề chương (`BubbleKind.TitleOrSfx`) đứng đầu tiên, không đánh số (`Index = 0`, `PanelIndex = 0`).
     - Các dòng OCR còn lại được gán ổn định vào panel chứa tâm (hoặc diện tích giao lớn nhất / khoảng cách gần nhất khi sát mép) **trước khi** gom bong bóng, tránh gộp nhầm chữ xuyên khung.
     - Các panel được sắp theo tầng hàng ngang (row tier) từ trên xuống dưới; trong cùng tầng hàng, gom panel cùng cột dọc và đọc theo hướng đọc đã chọn (**Phải → Trái** cho manga, **Trái → Phải** cho webtoon). Nhờ đó khung lớn bên phải (gồm cả `"Y-YOU'RE RIGHT...!"` ở đáy khung phải) luôn được đọc hết trước khi sang khung hẹp bên trái (`"CHARACTER IS DRAWN OUT..."` → `"IT WAS ALL HER EDITOR'S FAULT."`).
     - Trong từng panel mới sắp bong bóng / hộp dẫn / SFX theo Phải → Trái, trên → dưới; đánh số thoại `[1], [2], ...` liên tục qua các panel và gửi cho Groq đúng thứ tự này trong 1 request duy nhất.
  3. **Tách hai bong bóng kề ngang trong cùng panel**: thu hẹp `maxSameBubbleHGap` xuống `0.72× H` trong `ClusterLeafCohesive` để hai bong bóng riêng cạnh nhau (`"OKAY, SO THEN..."` và `"HEY, ISN'T THIS CHARACTER..."`) tách thành hai mục riêng đúng thứ tự phải → trái, không làm vỡ bong bóng 2 cột `DISCOUNT NIPPLES` hay `PRESIDENT`.
  4. **Popup hiện ranh giới khung nhẹ nhàng**: tự hiện dải phân cách mỏng **`Khung 1`**, **`Khung 2`**, ... chỉ khi nhận diện được từ 2 panel có chữ trở lên (1 panel thì không hiện); giữ nguyên Gộp/Tách tay và Hoàn tác.
- **Kiểm thử bắt buộc (`RST.Learning.Core.Tests`) — 78/78 Passed** (thêm `PanelSegmentationOrderingTests.cs` kiểm tra đúng ca thực tế khung lớn phải + khung hẹp trái, hai panel cùng hàng + panel hàng dưới, và fallback khi 1 panel / ảnh game không có gutter; toàn bộ ca `DISCOUNT NIPPLES`, `PRESIDENT`, `WIPE WIPE` đều pass).

## Việc đang làm
- Hoàn tất build Release vào `app\`, commit và push lên `origin/feature/learning-layer`.

## Việc tiếp theo
- Mở `app\rst.exe` và kiểm chứng trực tiếp trên trang truyện nhiều khung bằng nút giữa chuột.

## Vấn đề đang vướng
- Không có ở phần mã nguồn và kiểm thử (78/78 passed).

## Lệnh build/test gần nhất và kết quả
- **Lệnh 1 (Core + Multi-Panel Regression Tests)**: `dotnet test learning\RST.Learning.Core.Tests\RST.Learning.Core.Tests.csproj -c Release --no-restore`
  - **Kết quả**: **PASSED** — `Total: 78, Passed: 78, Failed: 0, Skipped: 0`.
- **Lệnh 2 (Release Build trực tiếp vào `app\`)**: `dotnet build RST.csproj -c Release --no-restore`
  - **Kết quả**: **SUCCEEDED** — `0 Error(s)`, `EXE=True`, `ONEOCR_DLL=True`, `ONEOCR_MODEL=True`, `ORT=True`.
