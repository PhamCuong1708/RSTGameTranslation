using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows;
using RSTGameTranslation.Learning.Core.Context;
using RSTGameTranslation.Learning.Core.CostControl;
using RSTGameTranslation.Learning.Core.Dictionary;
using RSTGameTranslation.Learning.Core.Logging;
using RSTGameTranslation.Learning.Core.Models;
using RSTGameTranslation.Learning.Core.RegionTranslate;
using RSTGameTranslation.Learning.Core.Security;
using RSTGameTranslation.Learning.Core.SRS;
using RSTGameTranslation.Learning.Core.Storage;
using RSTGameTranslation.Learning.Core.Tokenization;
using RSTGameTranslation.Learning.Core.Vocab;

namespace RSTGameTranslation.Learning.Bridge;

/// <summary>
/// Minimal, thread-safe integration boundary between RST's live OCR/translation pipeline
/// and the decoupled Learning Layer. Captures immutable snapshots without modifying
/// MonitorWindow click-through behavior or blocking the overlay hot path.
/// </summary>
public sealed class LearningBridge : IDisposable
{
    private static readonly Lazy<LearningBridge> _lazy = new(() => new LearningBridge());
    public static LearningBridge Instance => _lazy.Value;

    private readonly object _frameLock = new();
    private readonly object _snapshotLock = new();
    private readonly object _statusLock = new();

    private Bitmap? _latestCapturedFrame;
    private int _latestOriginX;
    private int _latestOriginY;

    private LearningSnapshot? _latestSnapshot;
    private EngineStatusInfo _engineStatus;
    private bool _initialized;

    public LearningPaths Paths { get; }
    public SafeOperationalLogger Logger { get; }
    public DpapiSecretStore SecretStore { get; }
    public LearningDbContext Database { get; }
    public ApiBudgetGuard BudgetGuard { get; }
    public StoryContextRepository StoryContext { get; }
    public RetranslationWorkflow Retranslation { get; }
    public TokenizerRegistry Tokenizers { get; }
    public OfflineDictionaryService Dictionary { get; }
    public DictionaryImporter DictionaryImporter { get; }
    public VocabRepository Vocab { get; }
    public FlashcardRepository Flashcards { get; }
    public RegionTranslationService RegionTranslate { get; }
    public string CurrentSessionId { get; } = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss-") + Guid.NewGuid().ToString("N")[..6];

    /// <summary>
    /// Privacy Mode is ON by default: suppresses RST's legacy disk dumps of raw OCR text,
    /// prompts, and LLM replies (last_llm_*.txt, last_ocr_response.json).
    /// </summary>
    public bool IsPrivacyModeEnabled { get; set; } = true;

    public event EventHandler<LearningSnapshot>? SnapshotUpdated;
    public event EventHandler<EngineStatusInfo>? EngineStatusChanged;

    private LearningBridge()
    {
        Paths = new LearningPaths();
        Logger = new SafeOperationalLogger(Paths.OperationalLogPath);
        SecretStore = new DpapiSecretStore(Paths.SecretsPath);
        Database = new LearningDbContext(Paths.DatabasePath);
        BudgetGuard = new ApiBudgetGuard(Database);
        StoryContext = new StoryContextRepository(Database);
        Retranslation = new RetranslationWorkflow(StoryContext, BudgetGuard, Logger);
        Tokenizers = new TokenizerRegistry();
        Dictionary = new OfflineDictionaryService(Paths.DictionariesDirectory);
        DictionaryImporter = new DictionaryImporter(Paths.DictionariesDirectory, Logger);
        Vocab = new VocabRepository(Database);
        Flashcards = new FlashcardRepository(Database, Vocab);
        RegionTranslate = new RegionTranslationService(BudgetGuard, Logger);

        // Conservative default per-provider rate limits to prevent quota spikes
        BudgetGuard.SetProviderRateLimit("Gemini", new ProviderRateLimitPolicy(MinIntervalMs: 1500, MaxRequestsPerMinute: 15));
        BudgetGuard.SetProviderRateLimit("Groq", new ProviderRateLimitPolicy(MinIntervalMs: 1200, MaxRequestsPerMinute: 25));

        _engineStatus = new EngineStatusInfo(
            OcrEngine: "OneOCR",
            TranslationService: "Gemini",
            TranslationModel: string.Empty,
            SupportsPronounConsistency: true,
            ActiveFallback: null);
    }

    public void Initialize()
    {
        if (_initialized)
            return;

        try
        {
            Paths.EnsureDirectoriesExist();
            Database.InitializeSchema();
            _initialized = true;
            Logger.Info("learning_bridge_initialized");
        }
        catch (Exception ex)
        {
            Logger.Error("learning_bridge_init_failed", ex.GetType().Name);
        }
    }

    /// <summary>
    /// Retains a single latest captured region frame in RAM (disposing the previous one)
    /// so Learning Mode can crop flashcard context images even when AutoSetOverlayBackground is off.
    /// </summary>
    public void UpdateLatestCapturedFrame(Bitmap frame, int originX, int originY)
    {
        if (frame == null)
            return;

        Bitmap copy;
        try
        {
            copy = new Bitmap(frame);
        }
        catch
        {
            return;
        }

        lock (_frameLock)
        {
            _latestCapturedFrame?.Dispose();
            _latestCapturedFrame = copy;
            _latestOriginX = originX;
            _latestOriginY = originY;
        }
    }

    /// <summary>
    /// Publishes an immutable point-in-time snapshot after OCR/translation completes.
    /// </summary>
    public void PublishCompletedSnapshot(
        IReadOnlyList<TextObject> textObjects,
        string sourceLanguage,
        string targetLanguage,
        string ocrEngine,
        string translationService,
        string translationModel,
        string activeProfileName,
        double dpiScaleX,
        double dpiScaleY)
    {
        if (textObjects == null || textObjects.Count == 0)
            return;

        double safeScaleX = dpiScaleX > 0 ? dpiScaleX : 1.0;
        double safeScaleY = dpiScaleY > 0 ? dpiScaleY : 1.0;

        byte[]? framePng = EncodeLatestFramePng();

        var blocks = textObjects
            .Where(t => t != null && !string.IsNullOrWhiteSpace(t.Text))
            .Select(t => new SnapshotTextBlock(
                Id: t.ID,
                SourceText: t.Text,
                TranslatedText: t.TextTranslated ?? string.Empty,
                BoundsDip: new RectD(t.X, t.Y, t.Width, t.Height),
                BoundsPixel: new IntRect(
                    (int)Math.Round(t.X * safeScaleX),
                    (int)Math.Round(t.Y * safeScaleY),
                    Math.Max(1, (int)Math.Round(t.Width * safeScaleX)),
                    Math.Max(1, (int)Math.Round(t.Height * safeScaleY))),
                IsRightToLeft: t.FlowDirection == System.Windows.FlowDirection.RightToLeft,
                CaptureOriginX: (int)Math.Round(t.CaptureX),
                CaptureOriginY: (int)Math.Round(t.CaptureY)))
            .ToList();

        if (blocks.Count == 0)
            return;

        var snapshot = new LearningSnapshot(
            SnapshotId: Guid.NewGuid(),
            CapturedAtUtc: DateTimeOffset.UtcNow,
            SourceLanguage: sourceLanguage ?? string.Empty,
            TargetLanguage: targetLanguage ?? string.Empty,
            OcrEngine: ocrEngine ?? string.Empty,
            TranslationService: translationService ?? string.Empty,
            TranslationModel: translationModel ?? string.Empty,
            ActiveProfileName: activeProfileName ?? string.Empty,
            DpiScaleX: safeScaleX,
            DpiScaleY: safeScaleY,
            Blocks: blocks,
            CapturedFramePngBytes: framePng);

        lock (_snapshotLock)
        {
            _latestSnapshot = snapshot;
        }

        RecordSnapshotTranslations(snapshot);
        UpdateActiveEngines(ocrEngine ?? string.Empty, translationService ?? string.Empty, translationModel ?? string.Empty, clearFallback: false);
        Logger.Info("snapshot_published", engine: translationService, itemCount: blocks.Count);
        SnapshotUpdated?.Invoke(this, snapshot);
    }

    public StoryContextBundle GetActiveStoryBundle()
    {
        Initialize();
        string rstProfile = ConfigManager.Instance.GetActiveProfile();
        string srcLang = ConfigManager.Instance.GetSourceLanguage();
        string tgtLang = ConfigManager.Instance.GetTargetLanguage();
        return StoryContext.GetOrCreateBundleForRstProfile(rstProfile, srcLang, tgtLang);
    }

    public CompiledContextResult CompileActiveContextForPrompt(string translationService, IReadOnlyList<TextObject>? currentBlocks = null)
    {
        try
        {
            StoryContextBundle bundle = GetActiveStoryBundle();
            var recentPairs = StoryContext.GetRecentDialoguePairs(CurrentSessionId, bundle.Profile.Id, maxCount: 5);
            IReadOnlyList<CurrentBlockSpeakerHint>? hints = currentBlocks?
                .Where(b => b != null && !string.IsNullOrWhiteSpace(b.Text))
                .Select(b => new CurrentBlockSpeakerHint(b.ID, b.Text, null, null))
                .ToList();

            return ContextPromptCompiler.Compile(translationService, bundle, hints, recentPairs);
        }
        catch (Exception ex)
        {
            Logger.Error("context_compile_failed", ex.GetType().Name, engine: translationService);
            return new CompiledContextResult(true, string.Empty, 0, false, null);
        }
    }

    private void RecordSnapshotTranslations(LearningSnapshot snapshot)
    {
        try
        {
            Initialize();
            StoryContextBundle bundle = StoryContext.GetOrCreateBundleForRstProfile(
                snapshot.ActiveProfileName,
                snapshot.SourceLanguage,
                snapshot.TargetLanguage);

            foreach (var block in snapshot.Blocks)
            {
                if (string.IsNullOrWhiteSpace(block.TranslatedText))
                    continue;

                // Deterministic block key per source text in the session so re-translating appends a new version
                string blockKey = BuildSessionBlockKey(block.SourceText);
                StoryContext.RecordDialogueTranslation(
                    sessionId: CurrentSessionId,
                    profileId: bundle.Profile.Id,
                    blockKey: blockKey,
                    sourceText: block.SourceText,
                    translatedText: block.TranslatedText,
                    profileVersion: bundle.Profile.Version,
                    translationService: snapshot.TranslationService,
                    translationModel: snapshot.TranslationModel);
            }
        }
        catch (Exception ex)
        {
            Logger.Error("dialogue_version_record_failed", ex.GetType().Name);
        }
    }

    public static string BuildSessionBlockKey(string sourceText)
    {
        byte[] hash = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes((sourceText ?? string.Empty).Trim()));
        return "blk_" + Convert.ToHexString(hash)[..12].ToLowerInvariant();
    }

    /// <summary>
    /// Captures ONLY the dragged screen region, runs local OCR (OneOCR with explicit
    /// Windows OCR fallback if OneOCR fails), and translates via RegionTranslationService.
    /// </summary>
    public async System.Threading.Tasks.Task<(string OcrEngine, string SourceLang, RegionTranslationResult Result, byte[]? CropPng)> CaptureAndTranslateRegionAsync(
        System.Drawing.Rectangle screenPixelRect)
    {
        Initialize();

        string sourceLang = ConfigManager.Instance.GetSourceLanguage();
        string targetLang = ConfigManager.Instance.GetTargetLanguage();
        string primaryService = ConfigManager.Instance.GetCurrentTranslationService();
        string primaryModel = ConfigManager.Instance.GetCurrentTranslationModel();
        string effectiveOcr = ConfigManager.Instance.GetOcrMethod();

        using var bmp = new Bitmap(screenPixelRect.Width, screenPixelRect.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.CopyFromScreen(screenPixelRect.Left, screenPixelRect.Top, 0, 0, screenPixelRect.Size, CopyPixelOperation.SourceCopy);
        }

        byte[]? cropPng = null;
        try
        {
            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            cropPng = ms.ToArray();
        }
        catch { }

        // Run local OCR ONLY on the captured region, keeping line bounding boxes for multi-bubble grouping
        var lineBoxes = new List<OcrLineBox>();
        if (string.Equals(effectiveOcr, "Windows OCR", StringComparison.OrdinalIgnoreCase))
        {
            var winLines = await WindowsOCRManager.Instance.GetOcrLinesFromBitmapAsync(bmp, sourceLang);
            ExtractWindowsOcrBoxes(winLines, lineBoxes);
        }
        else
        {
            await OneOCRManager.Instance.InitializeAsync();
            if (OneOCRManager.Instance.IsPipelineReady)
            {
                var lines = await OneOCRManager.Instance.GetOcrLinesFromBitmapAsync(bmp);
                ExtractOneOcrBoxes(lines, lineBoxes);
            }
            else
            {
                string reason = OneOCRManager.Instance.LastInitError ?? "ONEOCR_UNAVAILABLE";
                effectiveOcr = "Windows OCR (Fallback)";
                ReportFallback("OneOCR", "Windows OCR", $"OneOCR lỗi ({reason}), chuyển sang Windows OCR");
                var winLines = await WindowsOCRManager.Instance.GetOcrLinesFromBitmapAsync(bmp, sourceLang);
                ExtractWindowsOcrBoxes(winLines, lineBoxes);
            }
        }

        ReadingDirection configuredDir = SpeechBubbleGrouper.ParseDirection(ConfigManager.Instance.GetComicReadingDirection());
        ReadingDirection effectiveDir = SpeechBubbleGrouper.ResolveDirection(configuredDir, sourceLang);
        Func<string, bool>? isKnownWord = null;
        string normLang = TokenizerRegistry.NormalizeLanguageCode(sourceLang, string.Empty);
        if (normLang == "en")
        {
            var probe = Dictionary.Lookup("en", "the", "the");
            if (probe.IsDictionaryInstalled)
            {
                isKnownWord = candidate =>
                {
                    string lemma = EnglishRuleTokenizer.Lemmatize(candidate);
                    var hit = Dictionary.Lookup("en", lemma, candidate);
                    return hit.Entries.Count > 0;
                };
            }
        }

        // Segment manga panels on the captured region bitmap before hierarchical bubble ordering
        IReadOnlyList<PanelRect>? detectedPanels = DetectPanelsFromBitmap(bmp, effectiveDir);
        IReadOnlyList<SpeechBubble> bubbles = SpeechBubbleGrouper.GroupAndSort(lineBoxes, configuredDir, sourceLang, isKnownWord, detectedPanels);

        if (bubbles.Count == 0)
        {
            var empty = new RegionTranslationResult(
                string.Empty, string.Empty, primaryService, primaryModel,
                FromCache: false, UsedFallback: false, FallbackFromProvider: null,
                WarningMessage: "Không nhận diện được chữ trong vùng vừa chọn.", BlockedByBudget: false,
                Bubbles: Array.Empty<TranslatedBubble>());
            return (effectiveOcr, sourceLang, empty, cropPng);
        }

        var result = await RetranslateBubblesAsync(bubbles, sourceLang);
        return (effectiveOcr, sourceLang, result, cropPng);
    }

    /// <summary>
    /// Translates an explicit list of speech bubbles (either auto-grouped or manually merged/split by user)
    /// in ONE single API request (0 requests if cached).
    /// </summary>
    public async System.Threading.Tasks.Task<RegionTranslationResult> RetranslateBubblesAsync(
        IReadOnlyList<SpeechBubble> bubbles,
        string sourceLang)
    {
        Initialize();

        string targetLang = ConfigManager.Instance.GetTargetLanguage();
        string primaryService = ConfigManager.Instance.GetCurrentTranslationService();
        string primaryModel = ConfigManager.Instance.GetCurrentTranslationModel();
        ReadingDirection configuredDir = SpeechBubbleGrouper.ParseDirection(ConfigManager.Instance.GetComicReadingDirection());
        ReadingDirection effectiveDir = SpeechBubbleGrouper.ResolveDirection(configuredDir, sourceLang);

        string srcName = LanguageCatalog.GetEnglishName(sourceLang);
        string tgtName = LanguageCatalog.GetEnglishName(targetLang);
        string basePrompt = ComicTranslationPrompt.Build(srcName, tgtName, bubbles.Count);

        StoryContextBundle bundle = GetActiveStoryBundle();
        var recentPairs = StoryContext.GetRecentDialoguePairs(CurrentSessionId, bundle.Profile.Id, maxCount: 4);

        ITranslationService primarySvc = TranslationServiceFactory.CreateService(primaryService);
        ITranslationService googleFreeSvc = new GoogleTranslateService();

        var result = await RegionTranslate.TranslateBubblesAsync(
            bubbles: bubbles,
            sourceLanguage: srcName,
            targetLanguage: tgtName,
            readingDirection: effectiveDir,
            primaryService: primaryService,
            primaryModel: primaryModel,
            basePrompt: basePrompt,
            storyBundle: bundle,
            recentPairs: recentPairs,
            primaryTranslateRawAsync: (json, prompt) => primarySvc.TranslateAsync(json, prompt),
            googleFreeFallbackRawAsync: (json, prompt) => googleFreeSvc.TranslateAsync(json, prompt),
            allowExplicitGoogleFallback: true,
            enforceBudgetHere: false);

        if (result.UsedFallback && !string.IsNullOrWhiteSpace(result.FallbackFromProvider))
        {
            ReportFallback(result.FallbackFromProvider, result.EffectiveProvider, "Provider chính lỗi/quota — không đảm bảo nhất quán xưng hô");
        }

        // Record translated dialogue bubbles into session history so the next region call receives up to 4 recent pairs
        if (!result.FromCache && result.Bubbles != null && result.Bubbles.Count > 0)
        {
            try
            {
                foreach (var tb in result.Bubbles)
                {
                    if (tb.Bubble.Kind == BubbleKind.TitleOrSfx || string.IsNullOrWhiteSpace(tb.TranslatedText))
                        continue;

                    StoryContext.RecordDialogueTranslation(
                        sessionId: CurrentSessionId,
                        profileId: bundle.Profile.Id,
                        blockKey: BuildSessionBlockKey(tb.Bubble.Text),
                        sourceText: tb.Bubble.Text,
                        translatedText: tb.TranslatedText,
                        profileVersion: bundle.Profile.Version,
                        translationService: result.EffectiveProvider,
                        translationModel: result.EffectiveModel);
                }
            }
            catch (Exception ex)
            {
                Logger.Error("region_dialogue_record_failed", ex.GetType().Name);
            }
        }

        return result;
    }

    private static IReadOnlyList<PanelRect>? DetectPanelsFromBitmap(Bitmap bmp, ReadingDirection direction)
    {
        try
        {
            if (bmp.Width < 120 || bmp.Height < 120)
                return null;

            const int maxDim = 600;
            int longest = Math.Max(bmp.Width, bmp.Height);
            double scaleToOrig = longest > maxDim ? (double)longest / maxDim : 1.0;
            int gw = Math.Max(1, (int)Math.Round(bmp.Width / scaleToOrig));
            int gh = Math.Max(1, (int)Math.Round(bmp.Height / scaleToOrig));

            using Bitmap scaled = scaleToOrig > 1.0
                ? new Bitmap(bmp, new System.Drawing.Size(gw, gh))
                : bmp.Clone(new Rectangle(0, 0, bmp.Width, bmp.Height), PixelFormat.Format32bppArgb);

            byte[] gray = new byte[gw * gh];
            var bd = scaled.LockBits(new Rectangle(0, 0, gw, gh), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int stride = bd.Stride;
                byte[] rowBuf = new byte[Math.Abs(stride)];
                for (int y = 0; y < gh; y++)
                {
                    System.Runtime.InteropServices.Marshal.Copy(bd.Scan0 + y * stride, rowBuf, 0, rowBuf.Length);
                    int dstRow = y * gw;
                    for (int x = 0; x < gw; x++)
                    {
                        int src = x * 4; // BGRA
                        byte b = rowBuf[src];
                        byte g = rowBuf[src + 1];
                        byte r = rowBuf[src + 2];
                        gray[dstRow + x] = (byte)((r * 77 + g * 150 + b * 29) >> 8);
                    }
                }
            }
            finally
            {
                scaled.UnlockBits(bd);
            }

            return MangaPanelSegmenter.DetectAndSortPanels(gray, gw, gh, direction, scaleToOrig);
        }
        catch
        {
            return null;
        }
    }

    private static void ExtractOneOcrBoxes(List<OneOCRManager.Line> lines, List<OcrLineBox> dest)
    {
        foreach (var l in lines)
        {
            if (string.IsNullOrWhiteSpace(l.Text))
                continue;

            double minX = Math.Min(Math.Min(l.X1, l.X2), Math.Min(l.X3, l.X4));
            double maxX = Math.Max(Math.Max(l.X1, l.X2), Math.Max(l.X3, l.X4));
            double minY = Math.Min(Math.Min(l.Y1, l.Y2), Math.Min(l.Y3, l.Y4));
            double maxY = Math.Max(Math.Max(l.Y1, l.Y2), Math.Max(l.Y3, l.Y4));
            dest.Add(new OcrLineBox(l.Text.Trim(), minX, minY, Math.Max(1, maxX - minX), Math.Max(1, maxY - minY)));
        }
    }

    private static void ExtractWindowsOcrBoxes(List<Windows.Media.Ocr.OcrLine> lines, List<OcrLineBox> dest)
    {
        foreach (var l in lines)
        {
            if (string.IsNullOrWhiteSpace(l.Text))
                continue;

            if (l.Words == null || l.Words.Count == 0)
            {
                dest.Add(new OcrLineBox(l.Text.Trim(), 0, dest.Count * 24, 100, 20));
                continue;
            }

            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            foreach (var w in l.Words)
            {
                var r = w.BoundingRect;
                if (r.X < minX) minX = r.X;
                if (r.Y < minY) minY = r.Y;
                if (r.X + r.Width > maxX) maxX = r.X + r.Width;
                if (r.Y + r.Height > maxY) maxY = r.Y + r.Height;
            }

            dest.Add(new OcrLineBox(l.Text.Trim(), minX, minY, Math.Max(1, maxX - minX), Math.Max(1, maxY - minY)));
        }
    }

    public LearningSnapshot? GetLatestSnapshot()
    {
        lock (_snapshotLock)
        {
            return _latestSnapshot;
        }
    }

    public EngineStatusInfo GetEngineStatus()
    {
        lock (_statusLock)
        {
            return _engineStatus;
        }
    }

    public void UpdateActiveEngines(string ocrEngine, string translationService, string translationModel, bool clearFallback = true)
    {
        EngineStatusInfo updated;
        lock (_statusLock)
        {
            FallbackNotice? fallback = clearFallback ? null : _engineStatus.ActiveFallback;
            if (fallback != null && !string.Equals(fallback.PrimaryEngine, translationService, StringComparison.OrdinalIgnoreCase))
            {
                fallback = null;
            }

            updated = new EngineStatusInfo(
                OcrEngine: ocrEngine,
                TranslationService: translationService,
                TranslationModel: translationModel,
                SupportsPronounConsistency: ProviderCapabilityCatalog.SupportsPronounConsistency(translationService),
                ActiveFallback: fallback);
            _engineStatus = updated;
        }

        EngineStatusChanged?.Invoke(this, updated);
    }

    /// <summary>
    /// Surfaces any engine fallback (e.g., Google Free -> Microsoft/Yandex, GPU -> CPU)
    /// transparently to the UI and operational log.
    /// </summary>
    public void ReportFallback(string primaryEngine, string fallbackEngine, string reason)
    {
        EngineStatusInfo updated;
        lock (_statusLock)
        {
            var notice = new FallbackNotice(primaryEngine, fallbackEngine, reason, DateTimeOffset.UtcNow);
            updated = _engineStatus with { ActiveFallback = notice };
            _engineStatus = updated;
        }

        Logger.Warn("engine_fallback", engine: fallbackEngine, errorCode: "FALLBACK_ACTIVATED");
        EngineStatusChanged?.Invoke(this, updated);
    }

    public void ReportBudgetBlocked(string serviceName, string reasonCode)
    {
        EngineStatusInfo updated;
        lock (_statusLock)
        {
            updated = _engineStatus with { BudgetBlockedReason = $"{serviceName}: {reasonCode}" };
            _engineStatus = updated;
        }

        EngineStatusChanged?.Invoke(this, updated);
    }

    public void ClearBudgetBlocked()
    {
        EngineStatusInfo? updated = null;
        lock (_statusLock)
        {
            if (_engineStatus.BudgetBlockedReason != null)
            {
                updated = _engineStatus with { BudgetBlockedReason = null };
                _engineStatus = updated;
            }
        }

        if (updated != null)
        {
            EngineStatusChanged?.Invoke(this, updated);
        }
    }

    private byte[]? EncodeLatestFramePng()
    {
        lock (_frameLock)
        {
            if (_latestCapturedFrame == null)
                return null;

            try
            {
                using var ms = new MemoryStream();
                _latestCapturedFrame.Save(ms, ImageFormat.Png);
                return ms.ToArray();
            }
            catch
            {
                return null;
            }
        }
    }

    public void Dispose()
    {
        lock (_frameLock)
        {
            _latestCapturedFrame?.Dispose();
            _latestCapturedFrame = null;
        }
    }
}
