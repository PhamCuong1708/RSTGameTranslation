namespace RSTGameTranslation.Learning.Core.RegionTranslate;

/// <summary>
/// Builds a focused, natural-sounding Vietnamese comic/manga translation prompt
/// for on-demand region translation. Prevents literal word-for-word calques and
/// handles ALL-CAPS comic lettering naturally while honoring StoryContext pronouns.
/// </summary>
public static class ComicTranslationPrompt
{
    public static string Build(string sourceLanguage, string targetLanguage)
    {
        string src = string.IsNullOrWhiteSpace(sourceLanguage) ? "English" : sourceLanguage.Trim();
        string tgt = string.IsNullOrWhiteSpace(targetLanguage) ? "Vietnamese" : targetLanguage.Trim();

        return $$"""
            You are an expert comic and manga localizer translating {{src}} dialogue into natural, idiomatic {{tgt}}.
            The input text comes from OCR of a single comic speech bubble or caption (often written in ALL CAPS).

            Translation rules:
            1. Translate the full meaning into natural spoken {{tgt}} that fits comic dialogue and tone. NEVER translate word-for-word in source word order.
               - Example: "IS THIS THE STUDENT COUNCIL ROOM?" -> "Đây là phòng hội học sinh à?" (NEVER literal calques like "Là này cái phòng hội sinh viên?").
            2. Normalize ALL-CAPS comic lettering into natural sentence case unless shouting is clearly intended.
            3. Silently fix minor OCR typos using sentence context.
            4. Strictly obey any [STORY CONSISTENCY RULES] (character pronouns, directed A->B address forms, proper nouns, honorifics) appended below.

            Output format:
            - Return ONLY a valid JSON object with no markdown fences and no commentary:
              {"text_blocks":[{"id":"region_0","text":"<natural {{tgt}} translation>"}]}
            """;
    }
}
