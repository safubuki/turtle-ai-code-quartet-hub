using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TurtleAIQuartetHub.Panel.Services;

/// <summary>
/// VS Code の settings.json（コメント・末尾カンマ付き JSON）の最上位の項目だけを、
/// コメントや並び・字下げを残したまま読み書きする。
/// 行単位の正規表現では、入れ子の中の同名キーを書き換えたり、末尾がコメントのファイルで
/// カンマをコメントの中へ入れて壊したりするため、字句を順に読んで位置を求める。
/// </summary>
internal static class JsoncObject
{
    private static readonly JsonDocumentOptions ValueOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private readonly record struct Property(string Key, int KeyStart, int ValueStart, int ValueEnd, int CommaIndex);

    private sealed record Layout(IReadOnlyList<Property> Properties, int CloseBrace);

    /// <summary>最上位の「キー → 値の原文」。同じキーが複数あるときは VS Code と同じく後を優先する。</summary>
    public static IReadOnlyDictionary<string, string> ReadRawValues(string text)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(text))
        {
            return values;
        }

        foreach (var property in Parse(text).Properties)
        {
            values[property.Key] = text[property.ValueStart..property.ValueEnd];
        }

        return values;
    }

    /// <summary>書き方（空白・コメント・キー順）の違いを無視して値が同じか。</summary>
    public static bool ValuesEqual(string? left, string? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        if (string.Equals(left, right, StringComparison.Ordinal))
        {
            return true;
        }

        try
        {
            return JsonNode.DeepEquals(
                JsonNode.Parse(left, documentOptions: ValueOptions),
                JsonNode.Parse(right, documentOptions: ValueOptions));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static string Set(string text, string key, string rawValue)
    {
        var entry = $"{JsonSerializer.Serialize(key)}: {rawValue}";
        if (string.IsNullOrWhiteSpace(text))
        {
            return "{\n  " + entry + "\n}\n";
        }

        var layout = Parse(text);
        for (var index = layout.Properties.Count - 1; index >= 0; index--)
        {
            var property = layout.Properties[index];
            if (string.Equals(property.Key, key, StringComparison.Ordinal))
            {
                return ValuesEqual(text[property.ValueStart..property.ValueEnd], rawValue)
                    ? text
                    : text[..property.ValueStart] + rawValue + text[property.ValueEnd..];
            }
        }

        var newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var closeBrace = layout.CloseBrace;
        if (layout.Properties.Count > 0 && layout.Properties[^1] is { CommaIndex: < 0 } last)
        {
            // カンマは値の直後へ入れる。値の後ろの行コメントに飲み込まれないようにするため。
            text = text[..last.ValueEnd] + "," + text[last.ValueEnd..];
            closeBrace++;
        }

        var before = text[..closeBrace].TrimEnd(' ', '\t');
        if (!before.EndsWith('\n'))
        {
            before += newLine;
        }

        return before + "  " + entry + newLine + text[closeBrace..];
    }

    public static string Remove(string text, string key)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return text;
        }

        while (true)
        {
            var layout = Parse(text);
            var index = layout.Properties.ToList().FindLastIndex(property => string.Equals(property.Key, key, StringComparison.Ordinal));
            if (index < 0)
            {
                return text;
            }

            var target = layout.Properties[index];
            var start = target.KeyStart;
            while (start > 0 && text[start - 1] is ' ' or '\t')
            {
                start--;
            }

            var end = target.CommaIndex >= 0 ? target.CommaIndex + 1 : target.ValueEnd;
            var startsLine = start == 0 || text[start - 1] == '\n';
            if (startsLine)
            {
                var lineEnd = end;
                while (lineEnd < text.Length && text[lineEnd] is ' ' or '\t' or '\r')
                {
                    lineEnd++;
                }

                if (lineEnd < text.Length && text[lineEnd] == '\n')
                {
                    end = lineEnd + 1;
                }
            }

            var result = text[..start] + text[end..];
            // 最後の項目を消したときは、1 つ前の項目に残るカンマも消す。
            if (target.CommaIndex < 0 && index > 0 && layout.Properties[index - 1].CommaIndex is >= 0 and var comma)
            {
                result = result.Remove(comma, 1);
            }

            text = result;
        }
    }

    private static Layout Parse(string text)
    {
        var position = SkipTrivia(text, text.StartsWith('\uFEFF') ? 1 : 0);
        if (position >= text.Length || text[position] != '{')
        {
            throw new InvalidDataException("settings.json の先頭が { ではありません。");
        }

        position++;
        var properties = new List<Property>();
        while (true)
        {
            position = SkipTrivia(text, position);
            if (position >= text.Length)
            {
                throw new InvalidDataException("settings.json の } が見つかりません。");
            }

            switch (text[position])
            {
                case '}':
                    return new Layout(properties, position);
                case ',':
                    // VS Code と同じく、余分なカンマは読み飛ばす。
                    if (properties.Count > 0 && properties[^1].CommaIndex < 0)
                    {
                        properties[^1] = properties[^1] with { CommaIndex = position };
                    }

                    position++;
                    continue;
                case '"':
                    break;
                default:
                    throw new InvalidDataException($"settings.json の {position} 文字目を読めません。");
            }

            var keyStart = position;
            position = SkipString(text, position);
            var key = JsonSerializer.Deserialize<string>(text[keyStart..position]) ?? string.Empty;
            position = SkipTrivia(text, position);
            if (position >= text.Length || text[position] != ':')
            {
                throw new InvalidDataException($"settings.json の項目「{key}」に : がありません。");
            }

            var valueStart = SkipTrivia(text, position + 1);
            position = SkipValue(text, valueStart, key);
            properties.Add(new Property(key, keyStart, valueStart, position, -1));
        }
    }

    private static int SkipValue(string text, int position, string key)
    {
        if (position < text.Length)
        {
            if (text[position] == '"')
            {
                return SkipString(text, position);
            }

            if (text[position] is '{' or '[')
            {
                var depth = 0;
                while (position < text.Length)
                {
                    position = SkipTrivia(text, position);
                    if (position >= text.Length)
                    {
                        break;
                    }

                    switch (text[position])
                    {
                        case '"':
                            position = SkipString(text, position);
                            continue;
                        case '{' or '[':
                            depth++;
                            break;
                        case '}' or ']':
                            depth--;
                            break;
                    }

                    position++;
                    if (depth == 0)
                    {
                        return position;
                    }
                }
            }
            else
            {
                var start = position;
                while (position < text.Length && (char.IsLetterOrDigit(text[position]) || text[position] is '-' or '+' or '.'))
                {
                    position++;
                }

                if (position > start)
                {
                    return position;
                }
            }
        }

        throw new InvalidDataException($"settings.json の項目「{key}」の値を読めません。");
    }

    private static int SkipString(string text, int position)
    {
        for (position++; position < text.Length; position++)
        {
            if (text[position] == '\\')
            {
                position++;
            }
            else if (text[position] == '"')
            {
                return position + 1;
            }
            else if (text[position] == '\n')
            {
                break;
            }
        }

        throw new InvalidDataException("settings.json の文字列が閉じられていません。");
    }

    private static int SkipTrivia(string text, int position)
    {
        while (position < text.Length)
        {
            if (char.IsWhiteSpace(text[position]))
            {
                position++;
            }
            else if (text[position] == '/' && position + 1 < text.Length && text[position + 1] == '/')
            {
                var lineEnd = text.IndexOf('\n', position);
                position = lineEnd < 0 ? text.Length : lineEnd + 1;
            }
            else if (text[position] == '/' && position + 1 < text.Length && text[position + 1] == '*')
            {
                var commentEnd = text.IndexOf("*/", position + 2, StringComparison.Ordinal);
                position = commentEnd < 0 ? text.Length : commentEnd + 2;
            }
            else
            {
                break;
            }
        }

        return position;
    }
}
