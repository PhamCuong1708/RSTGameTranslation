using System;
using RSTGameTranslation.Learning.Core.Models;
using RSTGameTranslation.Learning.Core.Tokenization;

namespace RSTGameTranslation.Learning.Core.Vocab;

public sealed record OneTapVocabOutcome(
    bool SavedNew,
    VocabItemRecord Item,
    bool CanUndo);

/// <summary>
/// Handles 1-tap vocabulary saving on token chip click:
/// - Unknown word (not yet in DB or status Unknown): immediately saves + creates Cloze flashcard
///   and returns CanUndo = true so an accidental tap can be undone cleanly in one click.
/// - Already Learning / Known / Ignored: opens inspection ONLY without creating duplicates,
///   without incrementing EncounterCount, and without re-saving Known/Ignored words.
/// </summary>
public sealed class OneTapVocabService
{
    private readonly VocabRepository _vocab;

    public OneTapVocabService(VocabRepository vocab)
    {
        _vocab = vocab ?? throw new ArgumentNullException(nameof(vocab));
    }

    public OneTapVocabOutcome HandleChipClick(SaveVocabRequest request)
    {
        var existing = _vocab.FindByLanguageAndLemma(request.LanguageCode, request.Lemma);

        if (existing == null || existing.Status == VocabStatus.Unknown)
        {
            var saved = _vocab.SaveOrIncrementEncounter(request with { Status = VocabStatus.Learning });
            return new OneTapVocabOutcome(SavedNew: true, Item: saved, CanUndo: true);
        }

        // Already Learning, Known, or Ignored: inspect only — never duplicate or bump encounter
        return new OneTapVocabOutcome(SavedNew: false, Item: existing, CanUndo: false);
    }

    /// <summary>
    /// Undoes a 1-tap save by cleanly removing the vocab item (and cascading its encounter + Cloze card).
    /// </summary>
    public bool UndoOneTapSave(long vocabId)
    {
        return _vocab.DeleteVocab(vocabId);
    }
}
