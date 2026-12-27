using System.Text;

namespace DualSenseHub.ModSearch;

internal static class ModSearchText
{
    private static readonly HashSet<string> LeadingArticles = new(StringComparer.Ordinal)
    {
        "a", "an", "the"
    };

    public static string[] Tokenize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var builder = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            if (character is '\'' or '\u2019')
            {
                // "Baldur's Gate" and "Baldurs Gate" should tokenize to the same phrase.
                continue;
            }

            if (char.IsLetterOrDigit(character))
            {
                builder.Append(char.ToLowerInvariant(character));
            }
            else
            {
                builder.Append(' ');
            }
        }

        return builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    public static string[] TokenizeParts(params string?[] parts)
    {
        var tokens = new List<string>();
        foreach (var part in parts)
        {
            if (string.IsNullOrWhiteSpace(part))
            {
                continue;
            }

            tokens.AddRange(Tokenize(part));
        }

        return tokens.ToArray();
    }

    public static bool ContainsExactPhrase(string[] tokens, string[] phrase)
    {
        if (phrase.Length == 0 || tokens.Length < phrase.Length)
        {
            return false;
        }

        for (var index = 0; index <= tokens.Length - phrase.Length; index++)
        {
            var matched = true;
            for (var phraseIndex = 0; phraseIndex < phrase.Length; phraseIndex++)
            {
                if (!string.Equals(tokens[index + phraseIndex], phrase[phraseIndex], StringComparison.Ordinal))
                {
                    matched = false;
                    break;
                }
            }

            if (matched)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Returns exact token phrases for a game name. The full name is required; only a leading
    /// article (a/an/the) may be omitted so "The Witcher 3" also matches "Witcher 3".
    /// Pronouns and other words are never dropped, so "It Takes Two" does not match just "takes two".
    /// </summary>
    public static string[][] GetGameNamePhrases(string? gameName)
    {
        var tokens = Tokenize(gameName);
        if (tokens.Length == 0)
        {
            return [];
        }

        if (tokens.Length > 1 && LeadingArticles.Contains(tokens[0]))
        {
            return [tokens, tokens[1..]];
        }

        return [tokens];
    }

    public static bool MatchesAnyAlias(string[] tokens, IReadOnlyList<string[]> aliases)
    {
        return aliases.Any(alias => MatchesPhrase(tokens, alias));
    }

    public static bool MatchesPhrase(string[] tokens, string[] phrase)
    {
        if (phrase.Length == 0 || tokens.Length < phrase.Length)
        {
            return false;
        }

        for (var index = 0; index <= tokens.Length - phrase.Length; index++)
        {
            var matched = true;
            for (var phraseIndex = 0; phraseIndex < phrase.Length; phraseIndex++)
            {
                if (!TokenMatches(tokens[index + phraseIndex], phrase[phraseIndex]))
                {
                    matched = false;
                    break;
                }
            }

            if (matched)
            {
                return true;
            }
        }

        return false;
    }

    private static bool TokenMatches(string token, string phraseToken)
    {
        // Tokens must be complete words; no prefix matching, so "gyroid" is not "gyro".
        return string.Equals(token, phraseToken, StringComparison.Ordinal);
    }
}
