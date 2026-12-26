# Kế hoạch Kiến trúc & Lộ trình Lớp Học Ngôn Ngữ (Learning Layer) cho RSTGameTranslation

> **Trạng thái**: Giai đoạn 0 — Hoàn tất Audit & Đã chốt Quyết định Thiết kế (sẵn sàng chuyển sang Giai đoạn 1 khi người dùng xác nhận).  
> **Phạm vi ngôn ngữ**: Ưu tiên tiếng Anh (`en`) + tiếng Nhật (`ja`), thiết kế mở cho tiếng Trung (`zh`) / tiếng Hàn (`ko`).  
> **Mục tiêu cốt lõi**: Giữ nguyên 100% tính năng dịch overlay thời gian thực của RST; bổ sung lớp Học ngôn ngữ tách biệt và hệ thống **nhất quán xưng hô + tên riêng** theo từng truyện/game (có thể sửa xưng hô và dịch lại tức thì).

### Quyết định Thiết kế đã Chốt (Locked Decisions)
1. **Phím tắt lớp Học (không trùng RST)**: `Ctrl+Alt+H` (bật/tắt chế độ Học), `Ctrl+Alt+V` (danh sách Từ vựng), `Ctrl+Alt+R` (ôn Flashcard FSRS), `Esc` (bắt cục bộ trong cửa sổ Học để thoát).
2. **Bảo mật DPAPI & Chính sách Log cho code RST gốc**:
   - Toàn bộ lớp Học dùng Windows DPAPI (`CurrentUser` + entropy theo `(providerId + normalizedEndpointUrl)`) và `SafeOperationalLogger`.
   - Bổ sung **Privacy Mode (mặc định BẬT)** vào `LogManager` của RST gốc để chặn ghi `last_llm_request_sent.txt`, `last_llm_reply_received.txt`, `last_ocr_response.json`; đồng thời cung cấp cơ chế di chuyển/lưu API key sang DPAPI (`%AppData%\RSTGameTranslation\learning\secrets.dat`) và không hiển thị lại key trên UI mới.
3. **Từ điển Tiếng Anh offline**: Dùng **Open English WordNet** (Anh–Anh) **kèm gói từ điển Anh–Việt offline** (dữ liệu mở FreeDict/Wiktionary biên dịch sang SQLite, tải/import 1 lần vào `%AppData%\RSTGameTranslation\learning\dicts\`).
4. **Hành vi Auto-OCR khi vào chế độ Học**: Tự động tạm dừng Auto-OCR khi bật chế độ Học và tự động khôi phục trạng thái cũ khi thoát (`Esc` hoặc `Ctrl+Alt+H`).

---

## 0. Ràng buộc Xuyên suốt Dự án (Non-Negotiable Constraints)

1. **Bảo toàn luồng hiện có**: Không phá vỡ tính năng overlay/dịch hiện tại của RST; mọi thay đổi vào code gốc (`src/*.cs`) phải tối thiểu, tách biệt qua interface/bridge và giải thích rõ lý do.
2. **Local-first & Không telemetry**: Toàn bộ dữ liệu học (từ vựng, flashcard FSRS, hồ sơ xưng hô, ảnh cắt khung hình, từ điển offline) lưu cục bộ trong `%AppData%\RSTGameTranslation\learning\`. Không telemetry, không gửi dữ liệu ra ngoài ngoài các API dịch/AI mà người dùng chủ động cấu hình.
3. **Bảo mật API key bằng Windows DPAPI**:
   - Không lưu API key dạng plaintext trong repo hay file settings mới.
   - Mã hoá bằng Windows DPAPI (`ProtectedData.Protect`, `DataProtectionScope.CurrentUser`) với `optionalEntropy` gắn với `(providerId + normalizedEndpointUrl)` — đổi endpoint buộc phải nhập lại key.
   - Giao diện **không bao giờ** hiển thị lại giá trị key (kể cả dạng che một phần `xxxx...yyyy`); chỉ hiển thị trạng thái đã cấu hình + nút Thay thế / Xoá.
4. **Kiểm soát chi phí API**:
   - OCR chạy 100% local (OneOCR / Windows OCR).
   - Cache câu đã dịch có giới hạn dung lượng và thời gian sống (TTL), tự vô hiệu hoá khi đổi ngữ cảnh/hồ sơ xưng hô.
   - Các tính năng AI phụ trợ (giải thích ngữ pháp/từ vựng theo ngữ cảnh) chỉ gọi khi người dùng chủ động bấm nút, không tự động gọi khi mở chế độ Học.
   - Có hạn mức token và số lượt gọi theo ngày (cấu hình được) và hiển thị trực tiếp số đã dùng trong buổi/ngày.
5. **Chính sách Log nghiêm ngặt**:
   - Log chỉ ghi sự kiện vận hành và mã lỗi (timestamp, event, engine, HTTP status/error code, latency).
   - **Tuyệt đối không ghi** API key, text gốc, bản dịch, prompt, hay đường dẫn/tiêu đề cửa sổ/trang đang đọc.
6. **Minh bạch Engine**:
   - UI hiển thị rõ OCR engine và Translation engine/model đang chạy.
   - Mọi fallback (ví dụ GPU → CPU, Google Free → Microsoft/Yandex, LLM lỗi → không tự ý nhảy sang Google) đều phải hiển thị lý do rõ ràng, **không âm thầm** đổi chất lượng dịch.
7. **Quy ước ngôn ngữ**: Trao đổi & tài liệu bằng tiếng Việt; code, comment và commit message bằng tiếng Anh.

---

## 1. Audit Cấu trúc Repo & Môi trường Build

### 1.1. Solution, Project và Thư mục
- **Solution**: `RST.sln` (Visual Studio 17, 1 project duy nhất: `RST.csproj`).
- **Project**: `RST.csproj`
  - `OutputType`: `WinExe`
  - `TargetFramework`: `net9.0-windows10.0.19041.0` (`SupportedOSPlatformVersion`: `10.0.19041.0`)
  - `UseWPF`: `true`, `UseWindowsForms`: `true`, `Nullable`: `enable`
  - `RuntimeIdentifier`: `win-x64`
  - `SelfContained`: `true`, `PublishSingleFile`: `false` (chủ đích tắt single-file vì đóng gói `Microsoft.ML.OnnxRuntime.dll` vào single-file làm hỏng native loader cho Supertonic/OneOCR), `PublishTrimmed`: `false`
  - `OutputPath`: `app` (`AppendTargetFrameworkToOutputPath=false`, `AppendRuntimeIdentifierToOutputPath=false`)
  - `AssemblyName`: `rst` (Release) / `rst_debug` (Debug)
  - `EnableDefaultCompileItems`: `false`, gom mã nguồn bằng `<Compile Include="src\**\*.cs" />` và `<Page Include="src\**\*.xaml" Exclude="src\App.xaml" />`.
    > **Lưu ý kiến trúc quan trọng**: Vì `RST.csproj` đang glob toàn bộ `src\**\*.cs`, nếu tạo thêm một `.csproj` con nằm bên trong `src\`, cần exclude thư mục đó khỏi `RST.csproj` hoặc đặt project thư viện lõi ở thư mục ngang hàng (ví dụ `learning/RST.Learning.Core/`) và chỉ đặt phần WPF integration ở `src/Learning/`.
- **Thư mục `src/`**: Chứa phẳng ~105 file `.cs`/`.xaml` (không chia subfolder).
- **Thư mục `app/`**: Chứa tài nguyên runtime (`OneOcr/oneocr.dll`, `OneOcr/oneocr.onemodel`, `AudioModel/ggml-tiny.bin`, `Languages/*.json`, prompt mặc định `gemini_config.txt`, `chatgpt_config.txt`, `ollama_config.txt`) đồng thời là thư mục output khi `dotnet build`.
- **Entry Point**: `src/App.xaml` + `src/App.xaml.cs`:
  1. `App()` đăng ký global exception handlers (`AppDomain.UnhandledException`, `TaskScheduler.UnobservedTaskException`).
  2. `OnStartup()` kiểm tra single-instance bằng named `Mutex` (`Local\RSTGameTranslation-SingleInstance`).
  3. `StartupCore()` ép `CultureInfo.InvariantCulture`, áp dụng theme (`ThemeManager`), hiển thị `SplashManager`, khởi tạo `ChatBoxWindow` (ẩn) và `MainWindow`, nạp ngôn ngữ giao diện (`LocalizationManager`).

### 1.2. Yêu cầu .NET SDK & Lệnh Build / Chạy
- **SDK yêu cầu**:
  - CI (`.github/workflows/release.yml`) dùng **.NET 9 SDK (`9.0.x`)** + **Windows 10 SDK (`10.0.19041.0` UAP)** trên `windows-latest`.
  - Máy hiện tại đang cài **`.NET SDK 10.0.201`** (`C:\Program Files\dotnet\sdk`), hỗ trợ build target `net9.0-windows10.0.19041.0` qua forward-compatibility của .NET SDK.
- **Lệnh build Release (dev/local)**:
  ```powershell
  dotnet build RST.csproj -c Release
  # Output: app\rst.exe
  ```
- **Lệnh publish Release self-contained (giống `MakeReleaseZip.bat` và CI)**:
  ```powershell
  dotnet publish RST.csproj -c Release -r win-x64 --self-contained true
  # Output: app\win-x64\publish\rst.exe
  ```
- **Chạy ứng dụng**:
  ```powershell
  .\app\rst.exe
  ```
  (Đóng gói ZIP phát hành: `MakeReleaseZip.bat` dùng `7-zip\7z.exe` + copy `app\OneOcr\*`, `app\Languages\*`, `app\AudioModel\ggml-tiny.bin` và giữ `onnxruntime.dll` từ NuGet `1.20.1`).

---

## 2. Audit Luồng Dữ liệu & Module Hiện tại

```
[Capture Loop: MainWindow + GraphicsCaptureService]
        │  Bitmap (vùng chọn) + (originX, originY)
        ▼
[FrameChangeDetector + TextColorFilter (tuỳ chọn)]
        │  Clone ảnh vào Logic._ocrSourceFrame (CHỈ KHI AutoSetOverlayBackground=true)
        ▼
[OCR Local: OneOCRManager (oneocr.dll) | WindowsOCRManager (WinRT)]
        │  + SpeechBubbleDetector (nếu Manga Mode bật, gắn bubble_id)
        │  JSON kết quả mức ký tự/từ kèm rect + confidence
        ▼
[Logic.ProcessReceivedTextJsonData]
        │  FilterLowConfidenceCharacters → CharacterBlockDetectionManager.ProcessCharacterResults
        │  → FilterIgnoredPhrases → Hash/Similarity + Settle Time + TextGrowth + Prefetch
        ▼
[Logic.DisplayOcrResults]
        │  MergeOverlappingTextBlocks (hỗ trợ cả chữ dọc tategaki & bubble_id)
        │  → Tạo List<TextObject> lưu trong Logic._textObjects (toạ độ DIPs)
        │  → SampleOverlayColors + TextEraser (rồi DISPOSE _ocrSourceFrame)
        ▼
[Logic.TranslateTextObjectsAsync]
        │  Kiểm tra TranslationCache (in-memory LRU 1000 mục)
        │  → BuildTranslationRequestJson (text_blocks + previous_context + game_info)
        │  → TranslationServiceFactory → ITranslationService (11 nhà cung cấp)
        │  → Cập nhật TextObject.TextTranslated + UpdateUIElement()
        ▼
[Hiển thị Overlay: MonitorWindow (click-through, Topmost, ExcludeFromCapture)]
        └─► + Phát event Logic.TranslationCompleted → ChatBoxWindow & MainWindow history
```

### Bảng ánh xạ Module & File chịu trách nhiệm

| Bước / Chức năng | File / Class chính | Chi tiết kỹ thuật quan trọng |
|---|---|---|
| **Chụp màn hình & Chọn vùng** | `src/MainWindow.xaml.cs`, `src/GraphicsCaptureService.cs`, `src/Direct3D11Helper.cs`, `src/FrameChangeDetector.cs`, `src/TranslationAreaSelectorWindow.xaml.cs`, `src/AreaBorderOverlay.cs`, `src/TextColorFilter.cs`, `src/DpiHelper.cs` | Hỗ trợ WGC (`GraphicsCaptureService`) cho cửa sổ và GDI+ cho vùng màn hình; hỗ trợ đa vùng (parallel / switch Area 1..5) và vùng loại trừ (`excludeRegions`). |
| **OCR Local & Manga Mode** | `src/OneOCRManager.cs`, `src/WindowsOCRManager.cs`, `src/SpeechBubbleDetector.cs` | OneOCR gọi native `oneocr.dll` + `oneocr.onemodel` qua `LibraryImport`. Manga Mode chạy flood-fill vùng sáng trong `SpeechBubbleDetector.AssignBubbleIds()` để gắn `bubble_id`. |
| **Gom khối chữ / bong bóng** | `src/BlockDetectionManager.cs` (`CharacterBlockDetectionManager`), `src/Logic.cs` (`MergeOverlappingTextBlocks`, `GetBlocksInReadingOrder`), `src/TextGrowth.cs` | Hỗ trợ nhận diện chữ dọc tiếng Nhật (`tategaki`), đọc cột phải→trái, gom dòng theo `block_detection_scale`, chống dịch sớm chữ đang chạy (`TextGrowth` + settle time). |
| **Lưu kết quả OCR & Bản dịch** | `src/Logic.cs` (`_textObjects`, `_textObjectsLock`), `src/TextObject.cs` | `TextObject` giữ: `ID`, `Text` (gốc), `TextTranslated` (bản dịch), `X, Y, Width, Height` (toạ độ bbox theo DIPs trên `MonitorWindow`), `CaptureX, CaptureY` (gốc vùng chụp physical px), `FlowDirection`, `EraserElement`. Truy cập an toàn qua `Logic.Instance.GetTextObjects()`. |
| **Dịch & Cache** | `src/Logic.cs` (`TranslateTextObjectsAsync`), `src/TranslationServiceFactory.cs`, `src/ITranslationService.cs`, `src/TranslationCache.cs`, `src/*TranslationService.cs` | 11 nhà cung cấp (7 LLM + 4 MT thuần). `TranslationCache` là LRU 1000 mục trên RAM, reset khi đổi context `(service, model, src, tgt, prompt, gameInfo)`, chưa có TTL hay lưu đĩa. |
| **Overlay Click-through** | `src/MonitorWindow.xaml.cs` | Đặt `WS_EX_TRANSPARENT \| WS_EX_LAYERED \| WS_EX_NOACTIVATE \| WS_EX_TOOLWINDOW` qua `SetWindowLong(GWL_EXSTYLE)` trong `EnableClickThrough()`; đặt `WDA_EXCLUDEFROMCAPTURE` trên Win11+ để không tự chụp chính mình; xử lý chống chồng lấn trong `ResolveOverlayCollisions()`. |
| **Phím tắt toàn cục** | `src/KeyboardShortcuts.cs`, `src/GamepadShortcuts.cs` | Kết hợp `WH_KEYBOARD_LL` trên thread riêng (`KeyboardHookThread` tránh lag UI) + `RegisterHotKey` trên HWND `MainWindow` (xử lý cửa sổ elevated) + fallback polling 30ms. Debounce 250ms. |
| **Settings & API Key** | `src/ConfigManager.cs`, `src/ApiKeyRotation.cs`, `src/SettingsWindow.xaml.cs`, `src/ApiKeysWindow.xaml.cs` | **Điểm cần lưu ý bảo mật**: Hiện lưu toàn bộ settings và **API key dạng plaintext** trong `app/config.txt` (`key\|value\|`). `SettingsWindow` dùng `PasswordBox`, nhưng `ApiKeysWindow` vẫn hiện dạng che `xxxx...yyyy`. |
| **Logging hiện tại** | `src/LogManager.cs`, `Console.WriteLine` rải rác | **Điểm vi phạm ràng buộc mới**: `LogManager` hiện ghi thẳng `prompt`, `input JSON` (text gốc + ngữ cảnh) và `LLM reply` ra đĩa (`last_llm_request_sent.txt`, `last_llm_reply_received.txt`, `last_ocr_response.json`). Lớp Học sẽ dùng `SafeOperationalLogger` riêng và bổ sung tuỳ chọn tắt ghi nội dung nhạy cảm của `LogManager`. |
| **Fallback ẩn hiện tại** | `src/GoogleTranslateService.cs` (`HedgeDelayMs = 1500`) | Khi dùng Google Translate Free, nếu chậm >1.5s hoặc HTTP 429, dịch vụ tự hedge/fallback sang Microsoft hoặc Yandex mà không có cảnh báo rõ trên overlay. Cần lộ diện trạng thái này qua `EngineStatusBadge`. |

---

## 3. Audit Phím tắt Hiện có & Đề xuất Phím tắt Mới (Không trùng)

### 3.1. Danh sách đầy đủ 18 phím tắt mặc định của RST (`ConfigManager._hotKeyEntries`)

| Chức năng RST | Config Key | Phím mặc định | Trùng với đề xuất ban đầu? |
|---|---|---|---|
| Start/Stop | `hotkey_start_stop` | `ALT+G` | Không |
| Overlay | `hotkey_overlay` | `ALT+F` | Không |
| ChatBox | `hotkey_chatbox` | `ALT+C` | Không |
| Select Area | `hotkey_select_area` | `ALT+Q` | Không |
| Log | `hotkey_log` | `ALT+L` | Không |
| Setting | `hotkey_setting` | `ALT+P` | Không |
| **Clear Areas** | `hotkey_clear_areas` | **`ALT+R`** | **TRÙNG `Alt+R` (Ôn flashcard)** |
| **Clear Selected Area** | `Clear Selected Area` | **`ALT+H`** | **TRÙNG `Alt+H` (Bật/tắt chế độ Học)** |
| Show Area | `Show Area` | `ALT+B` | Không |
| Area 1..5 | `hotkey_area_1..5` | `ALT+1` .. `ALT+5` | Không (chỉ bật khi MultiAreaMode=switch) |
| Audio Service | `hotkey_audio_service` | `ALT+K` | Không |
| **Swap Languages** | `hotkey_swap_languages` | **`ALT+V`** | **TRÙNG `Alt+V` (Danh sách từ vựng)** |
| Retry Translation | `hotkey_retry_translation` | `ALT+T` | Không |
| Select Exclude Region | `hotkey_toggle_exclude_regions` | `ALT+X` | Không |

> **Phát hiện quan trọng**: Cả 3 phím tắt dự kiến (`Alt+H`, `Alt+V`, `Alt+R`) đều **trùng 100%** với phím tắt mặc định đang có sẵn của RST! Ngoài ra, `KeyboardShortcuts.TryParseHotkey()` bắt buộc mọi phím toàn cục phải có modifier (`ALT`/`CTRL`/`SHIFT`) trừ `F1–F12`, nên `Esc` **không thể và không nên** đăng ký toàn cục (tránh cướp phím `Esc` của game).

### 3.2. Đề xuất phương án phím tắt không trùng (để người dùng chốt)

- **Phương án 1 (Khuyên dùng — Nhóm `Ctrl+Alt`, giữ nguyên chữ cái gợi nhớ H/V/R, 0 xung đột)**:
  - `Ctrl+Alt+H`: Bật/tắt chế độ Học (Learning Mode)
  - `Ctrl+Alt+V`: Mở danh sách Từ vựng (Vocabulary Manager)
  - `Ctrl+Alt+R`: Mở phiên ôn Flashcard (FSRS Review)
  - `Esc`: **Phím cục bộ** (chỉ bắt trong `PreviewKeyDown` của `LearningOverlayWindow` / panel Học khi chế độ Học đang mở; hoàn toàn không ảnh hưởng game khi chế độ Học tắt).
- **Phương án 2 (Giữ 2 phím `Alt+...` bằng các chữ cái còn trống: `A, D, E, I, J, M, N, O, S, U, W, Y, Z`)**:
  - `Alt+E` (Explore/Học), `Alt+M` (My Vocab), `Alt+U` (Review), `Esc` cục bộ.
- **Phương án 3 (Giữ nguyên `Alt+H`, `Alt+V`, `Alt+R` cho lớp Học và dời 3 phím cũ ít dùng của RST)**:
  - Dời `Clear Selected Area` → `Ctrl+Alt+H`, `Swap Languages` → `Ctrl+Alt+V`, `Clear Areas` → `Ctrl+Alt+R`. *(Chỉ chọn nếu bạn xác nhận chấp nhận đổi phím mặc định của 3 chức năng RST cũ)*.

---

## 4. Đánh giá Điểm Tích hợp cho Lớp Học (Learning Snapshot)

### 4.1. Thực trạng dữ liệu tại thời điểm người dùng bấm phím Học
Khi người dùng kích hoạt chế độ Học, lớp Học cần một **ảnh chụp trạng thái bất biến (`LearningSnapshot`)** gồm:
1. Danh sách khối chữ mới nhất (`SourceText`, `TranslatedText`, `BoundsDip`, `BoundsPixel`, `FlowDirection`).
2. **Ảnh chụp vùng màn hình (`Bitmap`)** tương ứng với đúng khung hình OCR đó (để cắt ảnh ngữ cảnh gắn vào flashcard và hiển thị nền tham chiếu trong chế độ Học).
3. Metadata: `SourceLanguage`, `TargetLanguage`, `OcrEngine`, `TranslationService`, `TranslationModel`, `ActiveProfileName`, `DpiScaleX/Y`, `CapturedAtUtc`.

**Khoảng trống trong code hiện tại**:
- `Logic._textObjects` **đã có** text gốc, bản dịch và toạ độ bbox (DIPs), nhưng:
  1. **Ảnh chụp vùng không được giữ lại**: `MainWindow.xaml.cs` (dòng 702) chỉ clone `image` vào `Logic._ocrSourceFrame` khi `IsAutoSetOverlayBackground()` bật, và `Logic.DisplayOcrResults()` (dòng 1110) lập tức `Dispose()` bitmap này ngay khi tạo xong `TextObject`.
  2. **Nguy cơ mất snapshot khi `HideStaleTranslation` bật**: Khi khung hình mới bắt đầu gõ chữ, `ClearAllTextObjects()` xoá trắng `_textObjects` trước khi bản dịch mới xong. Nếu bấm phím Học đúng lúc chuyển cảnh, `_textObjects` có thể rỗng.
  3. **Chưa gắn metadata engine/fallback** cho từng kết quả dịch.

### 4.2. Đề xuất bổ sung tối thiểu (Zero-Impact trên luồng Overlay)
Chỉ thêm **1 điểm nối mỏng (`LearningBridge`)** với tổng ~30–40 dòng chạm vào code cũ:
1. **`MainWindow.xaml.cs`** (ngay cạnh dòng gọi `SetOcrSourceFrame`): Gọi `LearningBridge.UpdateLatestCapturedFrame(image, originX, originY, dpiScaleX, dpiScaleY)` — lưu **duy nhất 1 khung hình gần nhất** trong RAM (thay thế & dispose khung trước, ~1–4 MB, không ghi đĩa). Có thể bật/tắt bằng flag cấu hình.
2. **`Logic.cs`** (tại 2 điểm: cuối `TranslateTextObjectsAsync` khi dịch xong và cuối nhánh OCR không dịch trong `ProcessReceivedTextJsonData`): Gọi `LearningBridge.PublishCompletedSnapshot(snapshotBlocks, metadata)` — ghép bản sao immutable của `TextObject` với khung hình gần nhất để tạo `LearningSnapshot` mới nhất.
3. **Khi người dùng bật chế độ Học**:
   - Đọc `LearningBridge.GetLatestSnapshot()` (thread-safe, O(1), không chờ OCR/dịch).
   - Tạm dừng auto-OCR (tuỳ chọn, mặc định tạm dừng khi đang học để tránh tốn API và nhảy nội dung).
   - Mở `LearningOverlayWindow` (cửa sổ WPF riêng có tương tác chuột, **không** sửa flag click-through của `MonitorWindow`).
   - Khi bấm `Esc` hoặc tắt chế độ Học: đóng `LearningOverlayWindow`, khôi phục trạng thái auto-OCR trước đó.

---

## 4b. Audit Cơ chế Ngữ cảnh Sẵn có & Thiết kế Hồ sơ Xưng hô Nhất quán

### 4b.1. Hiện trạng ngữ cảnh trong RST
1. **Game Profiles (`ConfigManager.cs`, `app/Profiles/<name>.txt`)**:
   - Lưu tách biệt các thiết lập theo từng game: `TRANSLATION_AREAS`, `SOURCE_LANGUAGE`, `TARGET_LANGUAGE`, `OCR_METHOD`, `MANGA_MODE`, `IGNORE_PHRASES`, `EXCLUDE_CHARACTER_NAME`, `GAME_INFO`, và các tuỳ chọn overlay. Không chứa API key/hotkeys nên an toàn.
   - Có sẵn `GetActiveProfile()` và event `ProfilesChanged`.
   - **Tái dùng được**: Dùng tên `ActiveProfile` làm khoá liên kết 1-1 sang **Hồ sơ Truyện/Game có cấu trúc (`StoryContextProfile`)** lưu trong SQLite của lớp Học. Khi người dùng chuyển Game Profile trong RST, lớp Học tự chuyển sang hồ sơ xưng hô tương ứng.
2. **`GAME_INFO` (`ConfigManager.GAME_INFO`)**:
   - Chỉ là 1 chuỗi văn bản tự do (mặc định `"We're playing an unspecified game."`), gửi trong JSON input dưới field `"game_info"`.
   - **Tái dùng làm mô tả bối cảnh chung**, nhưng **không đủ** để đảm bảo xưng hô nhất quán có cấu trúc (không có bảng nhân vật, không có quan hệ có hướng A→B, không sửa nhanh và dịch lại theo từng nhân vật được).
3. **Lịch sử câu trước (`Logic.GetPreviousContext()` → `ChatBoxWindow.GetRecentOriginalTexts()`)**:
   - Lấy tối đa `max_context_pieces` (mặc định 10) dòng có độ dài ≥ `min_context_size` (mặc định 8).
   - **Lỗ hổng lớn cho mục tiêu nhất quán xưng hô**: `GetRecentOriginalTexts()` **CHỈ gửi text gốc (`OriginalText`), KHÔNG gửi bản dịch trước đó (`TranslatedText`)**! Do đó LLM không biết ở khung hình trước nó đã dịch nhân vật A tự xưng `"tớ"` hay `"tôi"`, hay đã phiên âm tên riêng thế nào.
   - **Hướng nâng cấp**: Bổ sung tuỳ chọn gửi cặp `(source → translated)` cho 3–5 thoại gần nhất (có giới hạn ngân sách token) kết hợp với **Bảng Xưng hô & Tên riêng đã biên dịch**.
4. **Prompt & TranslationCache**:
   - `ConfigManager.defaultLlmPrompt` đã có hướng dẫn chung *"Match formality and pronouns to the speakers' relationship"*, nhưng chưa có schema cứng cho bảng xưng hô.
   - `Logic.BuildTranslationCacheContext(service, model, prompt, gameInfo)` dùng để phân vùng `TranslationCache`. **Tái dùng rất tốt**: chỉ cần ghép thêm `storyProfileVersionHash` vào `BuildTranslationCacheContext` → ngay khi người dùng sửa xưng hô/tên riêng, cache cũ tự động bị vô hiệu hoá và bấm "Dịch lại" (gọi `Logic.Instance.RetryCurrentTranslation()` hoặc re-translate snapshot) sẽ áp dụng xưng hô mới ngay lập tức!

### 4b.2. Phân loại 11 Nhà cung cấp Dịch theo Khả năng Hỗ trợ Ngữ cảnh & Xưng hô

| Nhóm | Nhà cung cấp | File | Cách gửi request | Hỗ trợ System Prompt / Ngữ cảnh dài? | Đảm bảo nhất quán xưng hô? |
|---|---|---|---|---|---|
| **Nhóm A (LLM — Đầy đủ ngữ cảnh)** | **Gemini** | `GeminiTranslationService.cs` | Gửi `prompt + jsonData` (hỗ trợ `systemInstruction`) | **Có** | **Có** |
| **Nhóm A** | **ChatGPT (OpenAI)** | `ChatGptTranslationService.cs` | Gửi `messages[user]` (hỗ trợ `role: system`) | **Có** | **Có** |
| **Nhóm A** | **Groq** | `GroqTranslationService.cs` | OpenAI-compatible (hỗ trợ `role: system`) | **Có** | **Có** |
| **Nhóm A** | **Mistral** | `MistralTranslationService.cs` | OpenAI-compatible (hỗ trợ `role: system`) | **Có** | **Có** |
| **Nhóm A** | **Ollama (Local)** | `OllamaTranslationService.cs` | `/api/generate` (hỗ trợ field `system`) | **Có** (tuỳ dung lượng context model) | **Có** |
| **Nhóm A** | **LM Studio (Local)** | `LMStudioTranslationService.cs` | OpenAI-compatible (hỗ trợ `role: system`) | **Có** (tuỳ model) | **Có** |
| **Nhóm A** | **Custom API** | `CustomApiTranslationService.cs` | OpenAI-compatible (hỗ trợ `role: system`) | **Có** | **Có** |
| **Nhóm B (MT thuần — Bỏ qua ngữ cảnh)** | **Google Translate** (Free & Cloud) | `GoogleTranslateService.cs` | Chỉ lấy `text_blocks[].text`, **bỏ qua hoàn toàn** `prompt`, `previous_context`, `game_info` | **Không** | **Không** |
| **Nhóm B** | **Microsoft** | `MicrosoftLegacyTranslationService.cs` | Chỉ dịch `text_blocks[].text` | **Không** | **Không** |
| **Nhóm B** | **Yandex** | `YandexTranslationService.cs` | Chỉ dịch `text_blocks[].text` | **Không** | **Không** |
| **Nhóm B** | **Firefox Translations** (Bergamot) | `FirefoxTranslationService.cs` | Dịch offline từng câu, bỏ qua prompt/context | **Không** | **Không** |

> **Cảnh báo bắt buộc trong UI**: Khi người dùng chọn bất kỳ nhà cung cấp nào thuộc **Nhóm B** (hoặc khi có sự cố chuyển engine), UI (cả `EngineStatusBadge` và Panel Hồ sơ Xưng hô) phải hiển thị cảnh báo rõ:  
> *"Engine hiện tại ([Tên]) không hỗ trợ ngữ cảnh/system prompt — quy tắc xưng hô và tên riêng sẽ không được áp dụng. Chuyển sang Gemini/Groq/ChatGPT/Ollama để bật dịch nhất quán."*

### 4b.3. Thành phần cần Xây mới cho Hồ sơ Xưng hô (`StoryContextProfile`)
- **Mô hình dữ liệu (SQLite)**:
  - `story_profiles`: `id`, `rst_profile_name` (liên kết Game Profile), `title`, `synopsis`, `default_tone`, `version` (tăng mỗi lần sửa để invalidate cache).
  - `characters`: `id`, `profile_id`, `canonical_name` (tên chuẩn tiếng Việt/Anh), `aliases_json` (tên gốc tiếng Nhật/Anh + biến thể OCR hay sai), `gender`, `default_self_pronoun` (tự xưng mặc định), `speech_style` (lịch sự/suồng sã/cổ trang).
  - `relationships` (**có hướng `speaker_id → listener_id`**): `self_pronoun` (VD: `"tớ"`), `address_pronoun` (VD: `"cậu"`), `tone_note`.
  - `glossary_terms`: `id`, `profile_id`, `source_term`, `target_term`, `category` (Name/Place/Skill/Item), `case_sensitive`.
- **`ContextPromptCompiler`**:
  - Biên dịch hồ sơ đang hoạt động thành block ngắn gọn, định dạng rõ ràng (giới hạn token, ưu tiên các nhân vật/thuật ngữ xuất hiện trong khung hình hiện tại + top nhân vật chính) để chèn vào prompt gửi nhóm A.
- **Luồng "Sửa xưng hô & Dịch lại"**:
  - Ngay trong Learning Panel (hoặc popup sửa nhanh): chọn nhân vật/cặp A→B → sửa đại từ/tên riêng → Lưu (tăng `version`) → tự động xoá cache liên quan → gọi dịch lại khung hình hiện tại (`RetryCurrentTranslation` / re-translate snapshot) và cập nhật ngay cả Learning Panel lẫn Overlay.

---

## 5. Kiến trúc Đề xuất cho Lớp Học (Tách riêng)

### 5.1. Tổ chức Mã nguồn & Project
Để tránh xung đột với `<Compile Include="src\**\*.cs" />` của `RST.csproj` và cho phép chạy unit test (`dotnet test`) nhanh không phụ thuộc WPF:

```text
RSTGameTranslation/
├── RST.sln
├── RST.csproj                         # Ứng dụng WPF chính (chỉ thêm ~40 dòng hook vào LearningBridge)
├── src/
│   ├── ... (code RST gốc giữ nguyên)
│   └── Learning/                      # Lớp WPF UI + Bridge kết nối với RST
│       ├── Bridge/                    # LearningBridge, LearningSnapshot, EngineStatusMonitor
│       ├── UI/                        # LearningOverlayWindow, VocabManagerWindow, FlashcardReviewWindow, StoryProfileWindow, EngineStatusBadge
│       └── Services/                  # LearningCoordinator, HotkeyIntegration
├── learning/
│   ├── RST.Learning.Core/             # Class Library (net9.0-windows10.0.19041.0, không phụ thuộc WPF)
│   │   ├── Context/                   # StoryContextProfile, ContextPromptCompiler
│   │   ├── Tokenization/              # ITokenizer, JapaneseKuromojiTokenizer, EnglishRuleTokenizer
│   │   ├── Dictionary/                # OfflineDictionaryService, DictionaryImporter (JMdict/KANJIDIC2/WordNet)
│   │   ├── Storage/                   # LearningDbContext (SQLite), Repositories, MediaStore
│   │   ├── SRS/                       # Fsrs5Scheduler (pure C#, chuẩn FSRS-5)
│   │   ├── Security/                  # DpapiSecretStore (gắn user + endpoint entropy)
│   │   ├── CostControl/               # ApiBudgetGuard, DailyUsageTracker, BoundedTranslationCache
│   │   └── Logging/                   # SafeOperationalLogger (chỉ event + error code)
│   └── RST.Learning.Core.Tests/       # xUnit tests cho FSRS, Tokenizer, DPAPI, Glossary compiler, Budget guard
```

**Bố cục dữ liệu người dùng (`%AppData%\RSTGameTranslation\learning\`)**:
```text
%AppData%\RSTGameTranslation\learning\
├── learning.db                        # SQLite (vocab, cards, review_logs, story_profiles, characters, relationships, glossary, ai_usage_daily)
├── secrets.dat                        # DPAPI encrypted blobs (gắn user Windows + hash endpoint)
├── dicts/
│   ├── jmdict_kanjidic.db             # Từ điển Nhật-Anh + Kanji đã index SQLite
│   └── wordnet_en.db                  # Từ điển Anh (WordNet / Open English WordNet + tuỳ chọn EN-VI)
├── media/                             # Ảnh cắt khung hình cho flashcard (WebP/PNG, có giới hạn dung lượng)
└── logs/
    └── ops.log                        # Chỉ ghi sự kiện vận hành & mã lỗi (không PII/text/key)
```

### 5.2. Bảng Thư viện & Dữ liệu Dự kiến Thêm (Chi tiết Giấy phép, Dung lượng, Đóng gói)

| Thành phần | Thư viện / Dữ liệu đề xuất | Mục đích | Giấy phép | Dung lượng ước tính | Cách đóng gói vào bản build |
|---|---|---|---|---|---|
| **SQLite Engine** | `Microsoft.Data.Sqlite` (+ `SQLitePCLRaw.bundle_e_sqlite3`) | Lưu từ vựng, FSRS cards, hồ sơ xưng hô, thống kê quota, truy vấn từ điển offline | **MIT** (SQLite: Public Domain) | ~3–4 MB (bao gồm native `e_sqlite3.dll` win-x64) | NuGet package trong `RST.Learning.Core.csproj`, copy tự động vào `app\` khi publish. |
| **Tách từ Tiếng Nhật** | `Lucene.Net.Analysis.Kuromoji` (4.8.0-beta00017) *(Dự phòng: `LibNMeCab` + IPAdic)* | Tách từ tiếng Nhật, lấy nguyên thể (lemma/baseForm), cách đọc (furigana/katakana), từ loại (POS) — thuần C# không cần native DLL | **Apache-2.0** (IPAdic: NAIST/BSD-like) | ~16 MB (tích hợp sẵn từ điển IPAdic trong NuGet) | NuGet package trong `RST.Learning.Core.csproj`, không cần tải file ngoài. |
| **Tách từ & Nguyên thể Tiếng Anh** | Bộ tách từ + Lemmatizer thuần C# (Morphy rules dựa trên WordNet + bảng động/danh từ bất quy tắc) | Tách từ tiếng Anh, quy về dạng gốc (`ran → run`, `berries → berry`) để tra từ điển chính xác | **MIT** (tự viết + bảng quy tắc WordNet) | < 0.5 MB | Compile thẳng vào `RST.Learning.Core.dll`. |
| **Từ điển Nhật-Anh & Kanji** | **JMdict** + **KANJIDIC2** (EDRDG) biên dịch sẵn sang SQLite | Tra nghĩa, cách đọc, JLPT/cấp độ, bộ thủ/nét Kanji hoàn toàn offline | **CC BY-SA 4.0** (ghi công EDRDG trong About/License) | XML gốc ~75 MB → **~30–40 MB** sau khi nén/index SQLite | **Không commit vào git, không nhét vào `rst.exe`**. Tải 1 lần theo yêu cầu (on-demand) hoặc import qua tool vào `%AppData%\...\dicts\` (có kiểm tra SHA-256). |
| **Từ điển Tiếng Anh** | **Open English WordNet** (hoặc Princeton WordNet 3.1) + tuỳ chọn bộ EN-VI mở (FreeDict/Wiktionary) | Tra định nghĩa tiếng Anh, ví dụ, từ đồng nghĩa, loại từ offline | **CC BY 4.0** (OEWN) / **WordNet License** (BSD-like) | **~15–20 MB** (SQLite) | Tương tự trên: lưu ở `%AppData%\...\dicts\`, tải/import 1 lần theo yêu cầu. |
| **Thuật toán SRS** | **FSRS-5** tự triển khai thuần C# (theo đặc tả `open-spaced-repetition`) | Lên lịch ôn flashcard tối ưu (Stability, Difficulty, Retrievability, 4 mức Again/Hard/Good/Easy) | **MIT** | ~15 KB (mã nguồn C#) | Compile thẳng vào `RST.Learning.Core.dll`, kiểm thử bằng bộ test vector chuẩn FSRS-5. |
| **Mã hoá API Key** | `System.Security.Cryptography.ProtectedData` (NuGet chính chủ Microsoft) | Mã hoá/giải mã API key qua Windows DPAPI (`CurrentUser` + endpoint entropy) | **MIT** | ~50 KB | NuGet package trong `RST.Learning.Core.csproj`. |
| **Unit Testing** | `xUnit` + `Microsoft.NET.Test.Sdk` | Kiểm thử FSRS, tách từ EN/JA, DPAPI, biên dịch hồ sơ xưng hô, quota guard | **Apache-2.0 / MIT** | Chỉ ở project test, **0 byte** trong bản Release | Chỉ nằm trong `RST.Learning.Core.Tests.csproj`. |

---

## 6. Lộ trình Triển khai Theo Giai đoạn

### Giai đoạn 0 — Audit & Lập kế hoạch *(Đang thực hiện — Hoàn tất bước này và chờ chốt)*
- Audit toàn bộ codebase, phím tắt, điểm tích hợp, nhà cung cấp dịch, bảo mật.
- Viết `docs/learning-layer-plan.md` và `PROGRESS.md`, tạo branch `feature/learning-layer`.

### Giai đoạn 1 — Nền tảng Core, Bảo mật, Quota & Minh bạch Engine
- Tạo `learning/RST.Learning.Core` + `learning/RST.Learning.Core.Tests`.
- Triển khai `DpapiSecretStore` (DPAPI + endpoint entropy), `SafeOperationalLogger`, `ApiBudgetGuard` (hạn mức ngày + bộ đếm buổi), `LearningDbContext` (SQLite).
- Thêm `LearningBridge` tối thiểu vào `MainWindow.xaml.cs` và `Logic.cs` để chụp `LearningSnapshot` (không phá luồng overlay).
- Thêm `EngineStatusBadge` hiển thị engine OCR/dịch đang chạy, cảnh báo fallback và cảnh báo Nhóm B không hỗ trợ xưng hô.

### Giai đoạn 2 — Hồ sơ Xưng hô & Tên riêng Nhất quán + Dịch lại Tức thì
- Xây `StoryContextProfile` (Characters, A→B Relationships, GlossaryTerms) liên kết với Game Profile của RST.
- Xây `ContextPromptCompiler` + nâng cấp ngữ cảnh thoại gần nhất (cặp gốc–dịch có giới hạn token) cho 7 nhà cung cấp Nhóm A.
- Gắn `storyProfileVersion` vào `TranslationCache` context key.
- Xây `StoryProfileWindow` + luồng "Sửa xưng hô & Dịch lại" (1 bấm để cập nhật đại từ/tên riêng và dịch lại khung hình hiện tại).

### Giai đoạn 3 — Tách từ (EN/JA), Từ điển Offline & Learning Overlay
- Tích hợp `JapaneseKuromojiTokenizer` + `EnglishRuleTokenizer`.
- Xây bộ nạp & tra cứu từ điển offline (`JMdict`, `KANJIDIC2`, `WordNet`) trong `%AppData%`.
- Xây `LearningOverlayWindow` (mở bằng phím tắt đã chốt, thoát bằng `Esc` cục bộ): click từ để tra offline tức thì, hiển thị furigana/POS/nghĩa, cắt ảnh khung hình, nút "Hỏi AI giải thích" (chỉ gọi khi chủ động bấm và qua `ApiBudgetGuard`), nút "Lưu thành Flashcard".

### Giai đoạn 4 — Quản lý Từ vựng & Ôn Flashcard FSRS-5
- Triển khai `Fsrs5Scheduler` kèm unit test theo vector chuẩn.
- Xây `VocabManagerWindow` (tìm kiếm, lọc theo truyện/ngôn ngữ, sửa ghi chú, phát âm lại qua TTS sẵn có của RST, export CSV/Anki).
- Xây `FlashcardReviewWindow` (ôn tập có ảnh cắt + câu ngữ cảnh + dự báo khoảng cách ngày của 4 nút Again/Hard/Good/Easy).

### Giai đoạn 5 — Hoàn thiện, Kiểm thử Hồi quy & Mở rộng ZH/KO
- Kiểm thử hồi quy toàn bộ luồng overlay cũ (Win10/Win11, DPI scaling, Manga Mode, Multi-area).
- Kiểm tra rò rỉ bộ nhớ ảnh bitmap (`LearningSnapshot`), kiểm tra log không chứa dữ liệu nhạy cảm.
- Sẵn sàng cắm thêm tokenizer tiếng Trung/Hàn qua `ITokenizer`.

---

## 7. Rủi ro Chính & Biện pháp Giảm thiểu

| Rủi ro | Mức độ | Biện pháp giảm thiểu |
|---|---|---|
| **Trùng phím tắt với RST hoặc game** (`Alt+H/V/R` đều trùng mặc định RST) | Cao | Dùng bộ phím không trùng (`Ctrl+Alt+H/V/R` hoặc phương án người dùng chốt); `Esc` chỉ bắt cục bộ trong cửa sổ Học; cho phép tuỳ chỉnh phím trong Settings. |
| **GDI+ `Bitmap` leak hoặc tranh chấp đa luồng** khi giữ khung hình cho `LearningSnapshot` | Cao | Dùng lock + ownership rõ ràng trong `LatestSnapshotStore`, luôn `Dispose()` khung cũ khi thay mới; khi vào chế độ Học thì chuyển sang WPF `BitmapSource` đã `Freeze()` để an toàn trên UI thread. |
| **Tăng chi phí token khi chèn Hồ sơ Xưng hô + thoại cũ** | Trung bình | `ContextPromptCompiler` lọc ưu tiên nhân vật/thuật ngữ khớp chuỗi trong khung hình hiện tại + giới hạn cứng token budget (VD: ≤ 500 token); giới hạn lượt gọi/token theo ngày bằng `ApiBudgetGuard`. |
| **LLM bỏ qua quy tắc xưng hô hoặc trả JSON lỗi** | Trung bình | Đưa bảng xưng hô vào `system` prompt (nhóm A hỗ trợ) với ví dụ cực ngắn; giữ nguyên cơ chế retry từng block lỗi của `Logic.cs`; cho phép sửa nhanh + "Dịch lại". |
| **Rò rỉ nội dung đọc / API key qua code RST cũ** (`config.txt` plaintext, `LogManager.cs` ghi prompt ra đĩa) | Cao | Mọi key/dữ liệu của lớp Học dùng DPAPI + `%AppData%`. Với code RST cũ: ở Giai đoạn 1 đề xuất thêm công tắc "Privacy Mode" để tắt ghi file `last_llm_*.txt` / `last_ocr_response.json` và tuỳ chọn di chuyển API key cũ sang DPAPI. |
| **Khác biệt DPI đa màn hình** khi cắt ảnh từ `TextObject` (DIPs) trên `Bitmap` (physical px) | Trung bình | Lưu kèm `DpiScaleX/Y` và `BoundsPixel` ngay lúc tạo `LearningSnapshot` trong `Logic.DisplayOcrResults` thay vì quy đổi ngược lại từ DIPs về sau. |
| **Xung đột `RST.csproj` wildcard `<Compile Include="src\**\*.cs" />`** | Thấp | Đặt `RST.Learning.Core` ở thư mục `learning/` ngoài `src/`, chỉ đặt mã nguồn WPF tích hợp trong `src/Learning/`. |
