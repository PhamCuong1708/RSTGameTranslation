using System.Collections.Generic;

namespace RSTGameTranslation.Learning.Core.Tokenization;

public interface ITokenizer
{
    string LanguageCode { get; }
    IReadOnlyList<TokenInfo> Tokenize(string text);
}
