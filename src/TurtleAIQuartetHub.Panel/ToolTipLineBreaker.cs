namespace TurtleAIQuartetHub.Panel;

/// <summary>
/// ツールチップの文章を、日本語として読みやすい位置で折り返す行に分ける。
/// </summary>
/// <remarks>
/// <para>
/// WPF 標準の折り返しは日本語を文字単位で切るため「スロ / ット」のように単語の途中で改行されやすい。
/// ここでは区切りに優先度をつけ、上位の区切りで収まるならそこでだけ改行する。
/// </para>
/// <list type="number">
/// <item>文末（。！？）と元の改行 — 必ず改行する。文ごとに行頭がそろい、拾い読みしやすい。</item>
/// <item>節（読点「、」や「：」の後、全角括弧「（」の前）— 行に収まらない節は次の行の頭から始める。</item>
/// <item>文節（ひらがなの後に漢字・カタカナ・英字・開き括弧が来る所、空白の後）— 1 節が 1 行に収まらないときだけ使う。</item>
/// <item>文字 — 区切りの無い長い語（パスや URL など）が 1 行に収まらないときの最後の手段。</item>
/// </list>
/// <para>
/// どの段でも、句読点や閉じ括弧・小書きのかなを行頭に置かず、開き括弧を行末に残さない（禁則）。
/// 短い鉤括弧（「ここに表示」など画面上の名前）は途中で切らない。
/// 幅は呼び出し側の測定関数で測るので、純粋関数としてテストできる。
/// </para>
/// </remarks>
internal static class ToolTipLineBreaker
{
    // 鉤括弧の中身をひとかたまりとして扱う上限。ユーザーが付けた長い表示名などはこれを超えたら文節で切る。
    internal const int MaxAtomicQuoteLength = 20;

    private const string SentenceEnds = "。！？";
    private const string ClauseEnds = "、，：";
    private const string ClauseStartsBefore = "（";
    private const string OpeningBrackets = "（「『【〔〈《［｛〘〖([{‘“";
    private const string ClosingBrackets = "）」』】〕〉》］｝〙〗)]}’”";
    private const string NoLineStartMarks = "、。，．・：；？！ー〜～…‥ゝゞヽヾ々!?,.:;%";
    private const string SmallKana = "ぁぃぅぇぉっゃゅょゎゕゖァィゥェォッャュョヮヵヶㇰㇱㇲㇳㇴㇵㇶㇷㇸㇹㇺㇻㇼㇽㇾㇿ";
    private const string AtomicQuoteOpeners = "「『";
    private const string AtomicQuoteClosers = "」』";
    private const string SoftBreakAfterInLongToken = "/\\-_.?&=";

    /// <summary>
    /// <paramref name="text"/> を <paramref name="maxWidth"/> 以内の行に分ける。
    /// 空行は空文字列として残す。1 文字でも収まらない極端な幅では、1 行に最低 1 文字を置く。
    /// </summary>
    public static IReadOnlyList<string> BreakLines(string? text, double maxWidth, Func<string, double> measure)
    {
        var lines = new List<string>();
        if (string.IsNullOrEmpty(text))
        {
            return lines;
        }

        bool Fits(string candidate) => measure(candidate) <= maxWidth;

        foreach (var row in SplitRows(text))
        {
            if (row.Length == 0)
            {
                lines.Add(string.Empty);
                continue;
            }

            var current = string.Empty;
            foreach (var clause in SplitClauses(row))
            {
                if (TryAppend(ref current, clause, Fits))
                {
                    continue;
                }

                // 節が今の行に入りきらないときは、節の頭から次の行を始める（読点の位置で改行される）。
                FlushLine(lines, ref current);
                var clauseText = clause.TrimStart();
                if (Fits(clauseText.TrimEnd()))
                {
                    current = clauseText;
                    continue;
                }

                // 1 行に収まらない節だけ、文節の切れ目で詰めて折り返す。
                foreach (var phrase in SplitPhrases(clauseText))
                {
                    if (TryAppend(ref current, phrase, Fits))
                    {
                        continue;
                    }

                    FlushLine(lines, ref current);
                    var phraseText = phrase.TrimStart();
                    if (Fits(phraseText.TrimEnd()))
                    {
                        current = phraseText;
                        continue;
                    }

                    var pieces = BreakLongToken(phraseText, Fits);
                    for (var i = 0; i < pieces.Count - 1; i++)
                    {
                        lines.Add(pieces[i].TrimEnd());
                    }

                    current = pieces[^1];
                }
            }

            FlushLine(lines, ref current);
        }

        return lines;
    }

    /// <summary>元の改行と文末（。！？）で行を分ける。文末直後の閉じ括弧・句読点は前の文に残す。</summary>
    internal static List<string> SplitRows(string text)
    {
        var rows = new List<string>();
        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        foreach (var rawRow in normalized.Split('\n'))
        {
            var row = rawRow.TrimEnd();
            if (row.Trim().Length == 0)
            {
                rows.Add(string.Empty);
                continue;
            }

            var start = 0;
            for (var i = 0; i < row.Length; i++)
            {
                if (SentenceEnds.IndexOf(row[i]) < 0)
                {
                    continue;
                }

                // 「。」」や「？！」のように続く閉じ括弧・記号は文の一部として前に付ける。
                var end = i + 1;
                while (end < row.Length && IsNoLineStart(row[end]))
                {
                    end++;
                }

                if (end >= row.Length || row[end..].Trim().Length == 0)
                {
                    break;
                }

                rows.Add(row[start..end].Trim());
                start = end;
                i = end - 1;
            }

            var tail = row[start..].Trim();
            if (tail.Length > 0)
            {
                rows.Add(tail);
            }
        }

        // 末尾の改行や空白だけの行は表示しない（途中の空行は段落の区切りとして残す）。
        while (rows.Count > 0 && rows[^1].Length == 0)
        {
            rows.RemoveAt(rows.Count - 1);
        }

        return rows;
    }

    /// <summary>読点・全角コロンの後と、全角括弧「（」の前で節に分ける。区切り文字は前の節に残す。</summary>
    internal static List<string> SplitClauses(string row)
    {
        var clauses = new List<string>();
        var start = 0;
        for (var i = 0; i < row.Length; i++)
        {
            var c = row[i];
            if (ClauseStartsBefore.IndexOf(c) >= 0 && i > start && !char.IsWhiteSpace(row[i - 1]) && !IsOpeningBracket(row[i - 1]))
            {
                clauses.Add(row[start..i]);
                start = i;
                continue;
            }

            if (ClauseEnds.IndexOf(c) < 0)
            {
                continue;
            }

            var end = i + 1;
            while (end < row.Length && (IsNoLineStart(row[end]) || char.IsWhiteSpace(row[end])))
            {
                end++;
            }

            if (end >= row.Length)
            {
                break;
            }

            clauses.Add(row[start..end]);
            start = end;
            i = end - 1;
        }

        if (start < row.Length)
        {
            clauses.Add(row[start..]);
        }

        return clauses;
    }

    /// <summary>文節（改行してよい切れ目）で分ける。つなげると元の文字列に戻る。</summary>
    internal static List<string> SplitPhrases(string clause)
    {
        var phrases = new List<string>();
        if (clause.Length == 0)
        {
            return phrases;
        }

        var insideAtomicQuote = MarkAtomicQuotes(clause);
        var start = 0;
        for (var i = 1; i < clause.Length; i++)
        {
            if (!insideAtomicQuote[i] && CanBreakBetween(clause[i - 1], clause[i]))
            {
                phrases.Add(clause[start..i]);
                start = i;
            }
        }

        phrases.Add(clause[start..]);
        return phrases;
    }

    /// <summary>
    /// 区切りの無い長い語を文字単位で行に分ける。区切り記号（/ \ - _ . など）が行の後半にあればその直後で切り、
    /// 行頭禁則の文字は前の行へ送らずに 1 文字戻して次の行へ回す。
    /// </summary>
    internal static List<string> BreakLongToken(string token, Func<string, bool> fits)
    {
        var pieces = new List<string>();
        var start = 0;
        while (start < token.Length)
        {
            if (fits(token[start..].TrimEnd()))
            {
                pieces.Add(token[start..]);
                return pieces;
            }

            var end = start + 1;
            while (end < token.Length && fits(token[start..(end + 1)].TrimEnd()))
            {
                end++;
            }

            end = AvoidSplittingSurrogate(token, start, end);

            var adjusted = end;
            while (adjusted > start + 1 && adjusted < token.Length && IsNoLineStart(token[adjusted]))
            {
                adjusted--;
            }

            adjusted = AvoidSplittingSurrogate(token, start, adjusted);
            if (adjusted > start)
            {
                end = adjusted;
            }

            var half = start + ((end - start) / 2);
            for (var k = end; k > half && k > start + 1; k--)
            {
                if (SoftBreakAfterInLongToken.IndexOf(token[k - 1]) >= 0)
                {
                    end = k;
                    break;
                }
            }

            pieces.Add(token[start..end]);
            start = end;
        }

        return pieces;
    }

    private static int AvoidSplittingSurrogate(string token, int start, int end)
    {
        if (end > start + 1 && end < token.Length && char.IsLowSurrogate(token[end]) && char.IsHighSurrogate(token[end - 1]))
        {
            return end - 1;
        }

        return end;
    }

    private static bool TryAppend(ref string current, string segment, Func<string, bool> fits)
    {
        var candidate = current.Length == 0 ? segment.TrimStart() : current + segment;
        if (!fits(candidate.TrimEnd()))
        {
            return false;
        }

        current = candidate;
        return true;
    }

    private static void FlushLine(List<string> lines, ref string current)
    {
        var line = current.TrimEnd();
        if (line.Length > 0)
        {
            lines.Add(line);
        }

        current = string.Empty;
    }

    private static bool[] MarkAtomicQuotes(string clause)
    {
        var inside = new bool[clause.Length];
        for (var i = 0; i < clause.Length; i++)
        {
            var openerIndex = AtomicQuoteOpeners.IndexOf(clause[i]);
            if (openerIndex < 0)
            {
                continue;
            }

            var close = clause.IndexOf(AtomicQuoteClosers[openerIndex], i + 1);
            if (close < 0 || close - i - 1 > MaxAtomicQuoteLength)
            {
                continue;
            }

            for (var k = i + 1; k <= close; k++)
            {
                inside[k] = true;
            }

            i = close;
        }

        return inside;
    }

    // previous と next の間で改行してよいか。
    private static bool CanBreakBetween(char previous, char next)
    {
        if (IsNoLineStart(next) || IsOpeningBracket(previous) || char.IsWhiteSpace(next))
        {
            return false;
        }

        if (char.IsWhiteSpace(previous))
        {
            // 「VS Code の」のように空白の後に助詞が続くときは、助詞を行頭に置かない。
            return !IsHiragana(next);
        }

        if (IsHiragana(previous) || IsClosingBracket(previous))
        {
            return IsKanji(next) || IsKatakana(next) || IsOpeningBracket(next) || char.IsAsciiLetterOrDigit(next);
        }

        return false;
    }

    private static bool IsNoLineStart(char c) =>
        NoLineStartMarks.IndexOf(c) >= 0 || SmallKana.IndexOf(c) >= 0 || IsClosingBracket(c);

    private static bool IsOpeningBracket(char c) => OpeningBrackets.IndexOf(c) >= 0;

    private static bool IsClosingBracket(char c) => ClosingBrackets.IndexOf(c) >= 0;

    private static bool IsHiragana(char c) => c is >= 'ぁ' and <= 'ゟ';

    private static bool IsKatakana(char c) =>
        c is >= '゠' and <= 'ヿ' or >= 'ㇰ' and <= 'ㇿ' or >= 'ｦ' and <= 'ﾟ';

    private static bool IsKanji(char c) =>
        c is >= '一' and <= '鿿' or >= '㐀' and <= '䶿' or >= '豈' and <= '﫿' or '々' or '〆';
}
