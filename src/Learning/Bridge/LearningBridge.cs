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

        // Run local OCR ONLY on the captured region
        string ocrText = string.Empty;
        if (string.Equals(effectiveOcr, "Windows OCR", StringComparison.OrdinalIgnoreCase))
        {
            var winLines = await WindowsOCRManager.Instance.GetOcrLinesFromBitmapAsync(bmp, sourceLang);
            ocrText = string.Join(" ", winLines.Select(l => l.Text).Where(t => !string.IsNullOrWhiteSpace(t)));
        }
        else
        {
            await OneOCRManager.Instance.InitializeAsync();
            if (OneOCRManager.Instance.IsPipelineReady)
            {
                var lines = await OneOCRManager.Instance.GetOcrLinesFromBitmapAsync(bmp);
                ocrText = string.Join(" ", lines.Select(l => l.Text).Where(t => !string.IsNullOrWhiteSpace(t)));
            }
            else
            {
                string reason = OneOCRManager.Instance.LastInitError ?? "ONEOCR_UNAVAILABLE";
                effectiveOcr = "Windows OCR (Fallback)";
                ReportFallback("OneOCR", "Windows OCR", $"OneOCR lỗi ({reason}), chuyển sang Windows OCR");
                var winLines = await WindowsOCRManager.Instance.GetOcrLinesFromBitmapAsync(bmp, sourceLang);
                ocrText = string.Join(" ", winLines.Select(l => l.Text).Where(t => !string.IsNullOrWhiteSpace(t)));
            }
        }

        if (string.IsNullOrWhiteSpace(ocrText))
        {
            var empty = new RegionTranslationResult(
                string.Empty, string.Empty, primaryService, primaryModel,
                FromCache: false, UsedFallback: false, FallbackFromProvider: null,
                WarningMessage: "Không nhận diện được chữ trong vùng vừa chọn.", BlockedByBudget: false);
            return (effectiveOcr, sourceLang, empty, cropPng);
        }

        string srcName = LanguageCatalog.GetEnglishName(sourceLang);
        string tgtName = LanguageCatalog.GetEnglishName(targetLang);
        string basePrompt = ConfigManager.Instance.GetLlmPrompt()
            .Replace("source_language", srcName)
            .Replace("target_language", tgtName);

        StoryContextBundle bundle = GetActiveStoryBundle();
        var recentPairs = StoryContext.GetRecentDialoguePairs(CurrentSessionId, bundle.Profile.Id, maxCount: 4);

        ITranslationService primarySvc = TranslationServiceFactory.CreateService(primaryService);
        ITranslationService googleFreeSvc = new GoogleTranslateService();

        var result = await RegionTranslate.TranslateRegionAsync(
            sourceText: ocrText,
            sourceLanguage: srcName,
            targetLanguage: tgtName,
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

        return (effectiveOcr, sourceLang, result, cropPng);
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
