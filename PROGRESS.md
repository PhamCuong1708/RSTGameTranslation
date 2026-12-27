# Tiến độ Dự án — RSTGameTranslation (Learning Layer)

## Giai đoạn hiện tại
**Giai đoạn 4.15 (Sửa triệt để tải & nạp cả 4 gói Từ điển Offline — đã kiểm chứng tải nạp thật 4/4 gói thành công) — ĐÃ HOÀN TẤT**.

## Việc đã xong
- **Giai đoạn 0–4.14**: Audit, Core Foundation (DPAPI, SQLite v4, `ApiBudgetGuard`, `SafeOperationalLogger`, `LearningBridge`, `EngineStatusBadge`), Hồ sơ Xưng hô (truyền bundle + 4 cặp thoại gần nhất + ghi lịch sử phiên + nhắc mở hồ sơ trên popup), Tách từ EN/JA, `LearningOverlayWindow`, `Fsrs5Scheduler`, `VocabManagerWindow`, `FlashcardReviewWindow`, đóng gói OneOCR tự động, chế độ Chọn vùng dịch, đơn giản hoá 1 luồng chạy nền khay hệ thống, dịch nhiều bong bóng trong 1 request, SFX trong khung đứng đúng thứ tự đọc + gom SFX lặp `WIPE WIPE`, lưu từ 1 chạm + Hoàn tác + khung tra ngay dưới thẻ, sửa hồi quy khung `PRESIDENT` + `sO`/`YOu` + `NOI` → `NO I`.
- **Trigger chọn vùng bằng chuột & tuỳ chỉnh phím/chuột (commits `0e5ded1`, `a308106`)**:
  - `0e5ded1`: kích hoạt chọn vùng dịch bằng **nút giữa của chuột (Middle Click)** qua `MouseManager` (`WH_MOUSE_LL`), chặn auto-scroll trên trình duyệt.
  - `a308106`: khung **Kích hoạt Chọn vùng dịch (Chuột hoặc Tổ hợp phím)** trong **Settings → Phím tắt**, ghi bất kỳ tổ hợp phím hoặc nút chuột nào (`Chuột giữa` / `Mouse4` / `Mouse5` + `Ctrl`/`Alt`/`Shift`), đồng bộ nhãn tức thì.
- **Sửa triệt để 3 lỗi tải/nạp Từ điển Offline (`DictionaryImporter.cs`, `DictionaryCatalog.cs`, `DictionaryManagerWindow.xaml(.cs)`)**:
  1. **JMdict & KANJIDIC2**: chuyển `XmlReaderSettings` sang `DtdProcessing = DtdProcessing.Parse` kết hợp `XmlResolver = null` (chặn tuyệt đối tải DTD ngoài qua mạng / XXE) và `MaxCharactersFromEntities = 100_000_000` (JMdict mở rộng ~25 triệu ký tự entity trên 150k+ mục); bổ sung tự nhận diện GZip theo magic bytes (`0x1F 0x8B`). Sửa dứt điểm lỗi `Reference to undeclared entity 'unc'` (JMdict) và `':' is an unexpected token` (KANJIDIC2).
  2. **Từ điển Anh – Việt**: FreeDict `freedict-database.json` chính thức hiện không còn phát hành gói `eng-vie` (gây 404). Chuyển sang nguồn mở còn sống **FVDP `anhviet109K.txt`** (Free Vietnamese Dictionary Project / Hồ Ngọc Đức, giấy phép `GPL-2.0 / GFDL`, ~14.8 MB, đã kiểm tra HTTP 200) kèm bộ nạp `ImportEnViFvdpText(...)` (vẫn giữ hỗ trợ nhập file cục bộ TEI XML / TSV).
  3. **Nạp độc lập từng gói & không nạp trùng**: gói lỗi không chặn gói khác; trạng thái từng gói hiển thị rõ `Đã cài (N mục)` hoặc `Lỗi: <nguyên nhân ngắn tiếng Việt>`; bấm lại gói đã cài sẽ bỏ qua để không nạp trùng, không ghi đè WordNet đã nạp và không đụng dữ liệu từ vựng/flashcard của người dùng.
- **Kiểm chứng tải & nạp thật cả 4 gói từ điển (môi trường dev, ngày 27/12/2026)**:
  - **JMdict (Nhật – Anh)**: **151.778 mục** (11.8 giây)
  - **KANJIDIC2 (Hán tự / Kanji)**: **6.554 mục** (2.2 giây)
  - **Open English WordNet (Anh – Anh)**: **203.371 mục** (10.3 giây)
  - **Từ điển Anh – Việt (FVDP 109K)**: **108.571 mục** (7.8 giây)
  - **Tổng cộng**: **470.274 mục** từ điển offline, tra cứu ngay lập tức không cần khởi động lại app.
- **Kiểm thử bắt buộc (`RST.Learning.Core.Tests`) — 75/75 Passed** (bổ sung `DictionaryImportFixTests.cs` kiểm tra DTD entity `&unc;` của JMdict, DTD comment `[N]` của KANJIDIC2, và nạp FVDP Anh–Việt giữ nguyên WordNet).

## Việc đang làm
- Hoàn tất build Release vào `app\`, commit và push lên `origin/feature/learning-layer`.

## Việc tiếp theo
- Mở `app\rst.exe`, mở Quản lý Từ điển Offline và bấm **"Tải & nạp 3 gói chưa cài"** (sẽ tự giữ nguyên WordNet 203.371 mục đã cài và nạp nốt JMdict, KANJIDIC2, Anh–Việt 109K).

## Vấn đề đang vướng
- Không có ở phần mã nguồn và kiểm thử (75/75 passed, 4/4 gói từ điển kiểm chứng tải nạp thật thành công).

## Lệnh build/test gần nhất và kết quả
- **Lệnh 1 (Core + Dictionary Fix Tests)**: `dotnet test learning\RST.Learning.Core.Tests\RST.Learning.Core.Tests.csproj -c Release --no-restore`
  - **Kết quả**: **PASSED** — `Total: 75, Passed: 75, Failed: 0, Skipped: 0`.
- **Lệnh 2 (Release Build trực tiếp vào `app\`)**: `dotnet build RST.csproj -c Release --no-restore`
  - **Kết quả**: **SUCCEEDED** — `0 Error(s)`, `EXE=True`, `ONEOCR_DLL=True`, `ONEOCR_MODEL=True`, `ORT=True`.
