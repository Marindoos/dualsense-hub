namespace DualSenseHub.GameScanner;

internal static class VdfParser
{
    public static Dictionary<string, object?> Parse(string text)
    {
        var tokens = Tokenize(text);
        var position = 0;
        var result = ParseObject(tokens, ref position, expectClosingBrace: false);
        if (position != tokens.Count)
        {
            throw new FormatException("После корневого объекта VDF остались лишние данные.");
        }

        return result;
    }

    private static Dictionary<string, object?> ParseObject(IReadOnlyList<string> tokens, ref int position, bool expectClosingBrace)
    {
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        while (position < tokens.Count)
        {
            if (tokens[position] == "}")
            {
                if (!expectClosingBrace)
                {
                    throw new FormatException("Неожиданная закрывающая скобка в VDF.");
                }

                position++;
                return values;
            }

            var key = tokens[position++];
            if (position >= tokens.Count)
            {
                throw new FormatException($"У ключа '{key}' нет значения.");
            }

            if (tokens[position] == "{")
            {
                position++;
                values[key] = ParseObject(tokens, ref position, expectClosingBrace: true);
            }
            else if (tokens[position] != "}")
            {
                values[key] = tokens[position++];
            }
            else
            {
                throw new FormatException($"У ключа '{key}' нет значения.");
            }
        }

        if (expectClosingBrace)
        {
            throw new FormatException("Не закрыта фигурная скобка VDF.");
        }

        return values;
    }

    private static List<string> Tokenize(string text)
    {
        var tokens = new List<string>();
        for (var index = 0; index < text.Length;)
        {
            var current = text[index];
            if (char.IsWhiteSpace(current))
            {
                index++;
                continue;
            }

            if (current == '/' && index + 1 < text.Length && text[index + 1] == '/')
            {
                index += 2;
                while (index < text.Length && text[index] is not '\r' and not '\n')
                {
                    index++;
                }

                continue;
            }

            if (current is '{' or '}')
            {
                tokens.Add(current.ToString());
                index++;
                continue;
            }

            if (current == '"')
            {
                tokens.Add(ReadQuoted(text, ref index));
                continue;
            }

            var start = index;
            while (index < text.Length && !char.IsWhiteSpace(text[index]) && text[index] is not '{' and not '}' and not '"')
            {
                index++;
            }

            if (start == index)
            {
                throw new FormatException($"Недопустимый символ в VDF: '{text[index]}'.");
            }

            tokens.Add(text[start..index]);
        }

        return tokens;
    }

    private static string ReadQuoted(string text, ref int index)
    {
        index++;
        var value = new System.Text.StringBuilder();
        while (index < text.Length)
        {
            var current = text[index++];
            if (current == '"')
            {
                return value.ToString();
            }

            if (current == '\\' && index < text.Length && text[index] is '"' or '\\')
            {
                value.Append(text[index++]);
            }
            else
            {
                value.Append(current);
            }
        }

        throw new FormatException("Не закрыта строка в кавычках VDF.");
    }
}
