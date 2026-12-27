namespace RSTGameTranslation.Learning.Core.RegionTranslate;

/// <summary>
/// Builds a focused, natural-sounding Vietnamese comic/manga translation prompt
/// for on-demand region translation. Supports both single speech bubbles and
/// numbered multi-bubble batches ([1], [2], [3]) in a single LLM request.
/// </summary>
public static class ComicTranslationPrompt
{
    public static string Build(string sourceLanguage, string targetLanguage, int bubbleCount = 1)
    {
        string src = string.IsNullOrWhiteSpace(sourceLanguage) ? "English" : sourceLanguage.Trim();
        string tgt = string.IsNullOrWhiteSpace(targetLanguage) ? "Vietnamese" : targetLanguage.Trim();

        if (bubbleCount <= 1)
        {
            return $$"""
                You are an expert comic and manga localizer translating {{src}} dialogue into natural, idiomatic {{tgt}}.
                The input text comes from OCR of a single comic speech bubble or caption (often written in ALL CAPS).

                Translation rules:
                1. Translate the full meaning into natural spoken {{tgt}} that fits comic dialogue and tone. NEVER translate word-for-word in source word order.
                   - Example: "IS THIS THE STUDENT COUNCIL ROOM?" -> "Đây là phòng hội học sinh à?" (NEVER literal calques like "Là này cái phòng hội sinh viên?").
                2. Normalize ALL-CAPS comic lettering into natural sentence case unless shouting is clearly intended. For proper nouns/names in ALL CAPS (e.g. "PAISEN'S"), use clean Title Case ("Paisen", NEVER weird mid-word capitals like "PaiseN").
                3. Silently fix minor OCR typos using sentence context.
                4. Strictly obey any [STORY CONSISTENCY RULES] (character pronouns, directed A->B address forms, proper nouns, honorifics) appended below.

                Output format:
                - Return ONLY a valid JSON object with no markdown fences and no commentary:
                  {"text_blocks":[{"id":"region_0","text":"<natural {{tgt}} translation>"}]}
                """;
        }

        return $$"""
            You are an expert comic and manga localizer translating {{src}} dialogue into natural, idiomatic {{tgt}}.
            The input contains {{bubbleCount}} separate speech bubbles in reading order, numbered [1] to [{{bubbleCount}}] (often written in ALL CAPS).

            Translation rules:
            1. Translate each speech bubble separately into natural spoken {{tgt}} that fits comic dialogue and tone. NEVER translate word-for-word in source word order.
               - Example: "IS THIS THE STUDENT COUNCIL ROOM?" -> "Đây là phòng hội học sinh à?" (NEVER literal calques like "Là này cái phòng hội sinh viên?").
            2. Keep each bubble strictly separate by its number/id (region_0, region_1, ...). NEVER merge dialogue from different bubbles together, and NEVER add any commentary or explanations.
            3. Normalize ALL-CAPS comic lettering into natural sentence case unless shouting is clearly intended, and silently fix minor OCR typos using context. For proper nouns/names in ALL CAPS (e.g. "PAISEN'S"), ALWAYS use clean Title Case ("Paisen", NEVER weird mid-word capitals like "PaiseN").
            4. Keep pronouns and tone consistent across all bubbles and strictly obey any [STORY CONSISTENCY RULES] appended below.
            5. For [TITLE] blocks, translate cleanly as a comic chapter/panel title WITHOUT adding any [Âm thanh] or [SFX] prefix.
            6. For [SFX] blocks (comic sound effects / action text): translate according to the physical action and surrounding dialogue context in natural spoken {{tgt}}, preserving repetition — NEVER use dry literal dictionary glosses. Example: "WIPE WIPE" near cleaning/rag dialogue -> "Lau lau" (or "Sột soạt"), NEVER "Xét". Do not add "[Âm thanh]" or "[SFX]" prefix.

            Output format:
            - Return ONLY a valid JSON object with no markdown fences and no commentary, preserving every id ("region_0" .. "region_{{bubbleCount - 1}}"):
              {"text_blocks":[{"id":"region_0","text":"<natural {{tgt}} translation for [1]>"},{"id":"region_1","text":"<natural {{tgt}} translation for [2]>"}]}
            """;
    }
}
