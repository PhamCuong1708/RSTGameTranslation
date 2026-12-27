# Tiến độ Dự án — RSTGameTranslation (Learning Layer)

## Giai đoạn hiện tại
**Giai đoạn 4.10 (Khắc phục hồi quy vỡ bong bóng 12→4 thoại chuẩn + Tiêu đề tách khỏi số thứ tự thoại + Trigger chuột/phím tuỳ chỉnh) — ĐÃ HOÀN TẤT**.

## Việc đã xong
- **Giai đoạn 0–4.8**: Audit, Core Foundation (DPAPI, SQLite v4, `ApiBudgetGuard`, `SafeOperationalLogger`, `LearningBridge`, `EngineStatusBadge`), Hồ sơ Xưng hô, Tách từ EN/JA, Từ điển Offline SQLite, `LearningOverlayWindow`, `Fsrs5Scheduler`, `VocabManagerWindow`, `FlashcardReviewWindow`, đóng gói OneOCR tự động, chế độ Chọn vùng dịch, đơn giản hoá 1 luồng chạy nền ở khay hệ thống, dịch nhiều bong bóng trong 1 request.
- **Trigger chọn vùng bằng chuột & tuỳ chỉnh phím/chuột (commits `0e5ded1`, `a308106`)**:
  - `0e5ded1`: kích hoạt chọn vùng dịch bằng **nút giữa của chuột (Middle Click)** qua `MouseManager` (`WH_MOUSE_LL`), chặn `WM_MBUTTONDOWN`/`WM_MBUTTONUP` để trình duyệt không bật auto-scroll hay đóng tab nhầm.
  - `a308106`: thêm khung **Kích hoạt Chọn vùng dịch (Chuột hoặc Tổ hợp phím)** ngay đầu tab **Settings → Phím tắt**, cho phép bấm **"Ghi phím / chuột..."** để ghi bất kỳ tổ hợp bàn phím nào hoặc `Chuột giữa` / `Mouse4` / `Mouse5` (kèm `Ctrl`/`Alt`/`Shift`), hoặc chọn nhanh 1 click; áp dụng tức thì và tự đồng bộ nhãn trên khay hệ thống & bảng trạng thái.
  - Đã kiểm tra `MouseManager.cs`: chỉ lắng nghe nút chuột đã cấu hình (`WM_MBUTTON*` / `WM_XBUTTON*`), hoàn toàn không can thiệp cuộn bánh xe (`WM_MOUSEWHEEL`) hay bấm link chuột trái/phải (`WM_LBUTTON*` / `WM_RBUTTON*`); khi chuyển sang tổ hợp phím, chuột giữa tự trả về mặc định cho trình duyệt.
- **Khắc phục hồi quy vỡ bong bóng (7 mục → 12 mảnh) của commit `d42f08a`**:
  - **Nguyên nhân hồi quy**: (1) Ngưỡng tách `TitleOrSfx` quá thấp (`1.38×` phân vị 40%) và không kiểm tra tách biệt không gian khiến chữ hơi đậm như `"NOW"` nằm ngay trong bong bóng bị rút ra thành `TitleOrSfx` và đẩy lên đầu danh sách `[2]`; (2) Ngưỡng cắt XY-Cut (`0.55×` ngang, `0.85×` dọc) và ràng buộc chồng ngang `ClusterLeafColumnStrict` quá gắt so với hộp chữ sát nét của OneOCR nên xé vụn bong bóng phải 2 cột và làm rơi các từ ngắn (`"UNDERSTAND"`, `"HOW LASCIVIOUS"`) thành mục riêng; (3) Tiêu đề được đánh số `[1]` trộn lẫn vào số thứ tự thoại.
  - **Cách sửa triệt để (`SpeechBubbleGrouper.cs`, `RegionTranslationService.cs`, `RegionTranslationPopupWindow.xaml.cs`)**:
    - Chỉ tách `TitleOrSfx` khi cỡ chữ `>= 1.65×` chiều cao chuẩn **và** tách biệt không gian (không dính liền dòng thoại cùng cột bên dưới/trên). Tiêu đề/SFX có `Index = 0` (không đánh số vào thoại `[1]..[N]`), hiển thị riêng ở cuối popup với nhãn tím `Tiêu đề / SFX` + nút `Bỏ qua`.
    - Khôi phục độ kết dính của bong bóng: nới ngưỡng cắt XY-Cut (`>= 1.15×` ngang, `>= 1.35×` dọc), gom cụm lá kết dính (`ClusterLeafCohesive`) giữ nguyên bong bóng 2 cột liền nhau, và thêm bước hấp thụ từ đơn lẻ mồ côi (`AbsorbSingleLineOrphans`) để các từ như `"NOW"`, `"STAND"`, `"ACTED"` không bao giờ thành mục riêng.
    - Thứ tự thoại mặc định **Phải → Trái, trên → dưới**: `[1]` bong bóng phải nguyên vẹn (`Iyaa~ ... UNDERSTAND OH MY HOW LASCIVIOUS`, cột phải trước cột trái), `[2]` bong bóng giữa (`NO WAIT...`), `[3]` bong bóng trái trên (`NOW THERE, NO NEED TO GET DISTRACTED`), `[4]` bong bóng trái dưới (`WE'RE TALKING ABOUT PAISEN'S PEEPING INCIDENT, HMN?`). Thứ tự gửi Groq `[1]..[4]` khớp 1-1 với popup.
    - Nối từ gạch nối (`DISTR-`+`ACTED`, `UNDER-`+`STAND`, `LASCI-`+`VIOUS`) ở cả `SpeechBubbleGrouper` và `EnglishRuleTokenizer` cho ra đúng 1 chip duy nhất kèm lemma chuẩn trong đúng bong bóng chứa chúng.
- **Kiểm thử bắt buộc (`RST.Learning.Core.Tests`) — 67/67 Passed** (`MultiBubbleGroupingTests.cs` dựng đúng bố cục khung `DISCOUNT NIPPLES` kèm chữ `"NOW"` hơi lớn H=22px: khẳng định đúng 4 mục thoại `[1]..[4]` theo đúng thứ tự Phải → Trái, 1 tiêu đề `Index = 0` không lẫn vào số thoại, không có mục 1 từ, và 3 từ gạch nối đều hiện 1 chip duy nhất ở `EnglishRuleTokenizer`).

## Việc đang làm
- Hoàn tất build Release vào `app\`, commit và push lên `origin/feature/learning-layer`.

## Việc tiếp theo
- Mở `app\rst.exe`, bấm nút giữa chuột (hoặc phím đã tuỳ chỉnh trong Settings → Phím tắt) để kiểm chứng lại khung truyện `DISCOUNT NIPPLES`.

## Vấn đề đang vướng
- Không có ở phần mã nguồn và kiểm thử (67/67 passed).

## Lệnh build/test gần nhất và kết quả
- **Lệnh 1 (Core + Regression Tests)**: `dotnet test learning\RST.Learning.Core.Tests\RST.Learning.Core.Tests.csproj -c Release --no-restore`
  - **Kết quả**: **PASSED** — `Total: 67, Passed: 67, Failed: 0, Skipped: 0` (835 ms).
- **Lệnh 2 (Release Build trực tiếp vào `app\`)**: `dotnet build RST.csproj -c Release --no-restore`
  - **Kết quả**: **SUCCEEDED** — `0 Error(s)`, `EXE=True`, `ONEOCR_DLL=True`, `ONEOCR_MODEL=True`, `ORT=True`.
