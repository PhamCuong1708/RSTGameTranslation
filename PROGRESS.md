# Tiến độ Dự án — RSTGameTranslation (Learning Layer)

## Giai đoạn hiện tại
**Giai đoạn 4.8 (Nâng cấp gom bong bóng XY-Cut tách cột + Tách Tiêu đề/SFX + Nối từ gạch nối chuẩn + Thứ tự đọc theo cột) — ĐÃ HOÀN TẤT**.

## Việc đã xong
- **Giai đoạn 0–4.7**: Audit, Core Foundation (DPAPI, SQLite v4, `ApiBudgetGuard`, `SafeOperationalLogger`, `LearningBridge`, `EngineStatusBadge`), Hồ sơ Xưng hô, Tách từ EN/JA, Từ điển Offline SQLite, `LearningOverlayWindow`, `Fsrs5Scheduler`, `VocabManagerWindow`, `FlashcardReviewWindow`, đóng gói OneOCR tự động, chế độ Chọn vùng dịch (`Ctrl+Alt+S`), đơn giản hoá 1 luồng chạy nền ở khay hệ thống, dịch nhiều bong bóng trong 1 request.
- **Sửa hồi quy gom bong bóng nhiều cột (`SpeechBubbleGrouper.cs`, `RegionTranslationPopupWindow.xaml.cs`)**:
  - **Tách Tiêu đề / SFX cỡ chữ lớn trước khi gom thoại**: các dòng có chiều cao `>= 1.38×` chiều cao dòng thoại chuẩn (phân vị 40%) được tách riêng thành `BubbleKind.TitleOrSfx`, không bao giờ bắc cầu gộp nhầm các cột thoại bên dưới. Trên popup hiện nhãn màu tím `Tiêu đề / SFX` kèm nút **Bỏ qua** (0 request).
  - **Cắt đường trắng đệ quy ưu tiên tách cột (Recursive Projection-Profile XY-Cut)**: cắt theo khe trắng dọc (tách cột ngang trước với ngưỡng `>= 0.55×` chiều cao dòng), sau đó mới cắt theo khe trắng ngang (tách bong bóng xếp chồng với ngưỡng `>= 0.85×` chiều cao dòng), rồi mới gom cụm lá có ràng buộc thẳng tâm cột nghiêm ngặt. Hai bong bóng kề nhau theo chiều ngang không bao giờ bị gộp nhầm.
  - **Nối từ bị gạch nối chuẩn hoá cả liên dòng và nội dòng**: `DISTR-` + `ACTED` → `DISTRACTED`, `UNDER-` + `STAND` → `UNDERSTAND`, `LASCI-` + `VIOUS` → `LASCIVIOUS` ngay trước khi dịch, tách token và lưu từ; không bao giờ tạo token ghép sai xuyên cột như `UNDERHOW`.
  - **Quy tắc thứ tự đọc bong bóng (nhất quán theo cột)**:
    1. Tiêu đề / SFX ở đầu khung đứng trước thoại (hoặc theo vị trí tương ứng nếu nằm dưới cùng).
    2. Các bong bóng thoại được chia thành tầng hàng ngang (row tier) **chỉ khi** có khe trắng ngang xuyên suốt toàn chiều rộng khung.
    3. Trong mỗi tầng hàng ngang, các bong bóng thẳng cột dọc (chồng X `>= 35%` bề rộng bong bóng hẹp hơn và lệch tâm `<= 55%` bề rộng bong bóng rộng hơn) được gom chung một cột và **đọc hết cột đó từ trên xuống dưới** trước khi chuyển sang cột kế tiếp theo hướng đọc đã chọn (**Trái → Phải** cho Anh/webtoon, **Phải → Trái** cho manga Nhật). Nhờ đó bong bóng trái dưới luôn đi ngay sau bong bóng trái trên, không bị nhảy xuống cuối.
- **Kiểm thử bắt buộc (`RST.Learning.Core.Tests`) — 67/67 Passed** (bổ sung test hồi quy `Regression_DiscountNipplesPanel_SeparatesTitleAndFourBubbles_RejoinsHyphens_AndKeepsColumnOrder` dựng đúng bố cục tiêu đề `DISCOUNT NIPPLES` + 4 bong bóng thoại: tách đúng 5 mục không lẫn mảnh, nối đúng `DISTRACTED` / `UNDERSTAND` / `LASCIVIOUS`, không có `UNDERHOW`, đúng thứ tự đọc cả LTR và RTL).

## Việc đang làm
- Commit và push bản sửa hồi quy gom bong bóng lên `origin/feature/learning-layer`.

## Việc tiếp theo
- Thoát tiến trình `rst.exe` cũ (PID 24644, đang chạy quyền Administrator dưới khay hệ thống), sau đó chạy `dotnet build RST.csproj -c Release --no-restore` để cập nhật `app\rst.exe` mới nhất và kiểm thử lại khung truyện nhiều bong bóng bằng `Ctrl+Alt+S`.

## Vấn đề đang vướng
- Tiến trình `rst.exe` (PID 24644) chạy quyền Administrator đang khoá `app\RST.Learning.Core.dll` khi copy; đã xác minh build sạch `RST.csproj -c Release` vào thư mục tạm đạt **0 Error(s)** cùng đủ `rst.exe`, `oneocr.dll`, `oneocr.onemodel`, `onnxruntime.dll`.

## Lệnh build/test gần nhất và kết quả
- **Lệnh 1 (Core + Regression Tests)**: `dotnet test learning\RST.Learning.Core.Tests\RST.Learning.Core.Tests.csproj -c Release --no-restore`
  - **Kết quả**: **PASSED** — `Total: 67, Passed: 67, Failed: 0, Skipped: 0` (884 ms).
- **Lệnh 2 (Clean Release Build Verification)**: `dotnet build RST.csproj -c Release --no-restore -p:OutputPath=tempbuild_verify\`
  - **Kết quả**: **SUCCEEDED** — `0 Error(s)`, `EXE=True`, `ONEOCR_DLL=True`, `ONEOCR_MODEL=True`, `ORT=True`.
