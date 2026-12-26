using System;
using System.Collections.Generic;
using RSTGameTranslation.Learning.Core.Tokenization;

namespace RSTGameTranslation.Learning.Core.Vocab;

public sealed record VocabEncounterRecord(
    long Id,
    long VocabId,
    string SourceSentence,
    string TranslatedSentence,
    string ImageFilename,
    string RstProfileName,
    DateTimeOffset CapturedAtUtc);

public sealed record VocabItemRecord(
    long Id,
    string LanguageCode,
    string Surface,
    string Lemma,
    string Reading,
    string PartOfSpeech,
    string MeaningShort,
    string ContextMeaning,
    string AiExplanation,
    string AiProvider,
    string ExampleSource,
    string ExampleTranslation,
    string ImageFilename,
    long? StoryProfileId,
    string RstProfileName,
    VocabStatus Status,
    int EncounterCount,
    string Notes,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    IReadOnlyList<VocabEncounterRecord> Encounters);

public sealed record SaveVocabRequest(
    string LanguageCode,
    string Surface,
    string Lemma,
    string Reading,
    string PartOfSpeech,
    string MeaningShort,
    string SourceSentence,
    string TranslatedSentence,
    string ImageFilename,
    long? StoryProfileId,
    string RstProfileName,
    VocabStatus Status = VocabStatus.Learning,
    string ContextMeaning = "",
    string Notes = "");
