using System;
using System.Collections.Generic;

namespace RSTGameTranslation.Learning.Core.Context;

public sealed record StoryProfile(
    long Id,
    string RstProfileName,
    string Title,
    string SourceLanguage,
    string TargetLanguage,
    string Synopsis,
    string DefaultTone,
    string GenrePreset,
    string HonorificRules,
    int Version,
    DateTimeOffset UpdatedAtUtc);

public sealed record CharacterProfile(
    long Id,
    long ProfileId,
    string OriginalName,
    string CanonicalName,
    IReadOnlyList<string> Aliases,
    string Gender,
    string AgeGroup,
    string DefaultSelfPronoun,
    string SpeechStyle,
    string Notes);

public sealed record CharacterRelationship(
    long Id,
    long ProfileId,
    long SpeakerId,
    long ListenerId,
    string SelfPronoun,
    string AddressPronoun,
    string ToneNote);

public sealed record GlossaryTerm(
    long Id,
    long ProfileId,
    string SourceTerm,
    string TargetTerm,
    string Category,
    bool CaseSensitive,
    string Notes);

public sealed record StoryContextBundle(
    StoryProfile Profile,
    IReadOnlyList<CharacterProfile> Characters,
    IReadOnlyList<CharacterRelationship> Relationships,
    IReadOnlyList<GlossaryTerm> GlossaryTerms);

public sealed record TranslationVersionRecord(
    long Id,
    long DialogueBlockId,
    int VersionNumber,
    string TranslatedText,
    int ProfileVersion,
    string TranslationService,
    string TranslationModel,
    DateTimeOffset CreatedAtUtc);

public sealed record DialogueBlockRecord(
    long Id,
    string SessionId,
    long ProfileId,
    string BlockKey,
    string SourceText,
    long? SpeakerCharacterId,
    long? ListenerCharacterId,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    IReadOnlyList<TranslationVersionRecord> Versions)
{
    public string LatestTranslation => Versions.Count > 0 ? Versions[^1].TranslatedText : string.Empty;
    public int LatestVersionNumber => Versions.Count > 0 ? Versions[^1].VersionNumber : 0;
}

public sealed record DialoguePairContext(
    string SpeakerLabel,
    string SourceText,
    string TranslatedText);

public sealed record CurrentBlockSpeakerHint(
    string BlockId,
    string SourceText,
    long? SpeakerCharacterId,
    long? ListenerCharacterId);
