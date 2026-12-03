using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TurtleAIQuartetHub.Panel;

// ツールチップの見た目（黒地＋緑の縁取り）と、日本語の区切り（文末・読点・文節）での折り返しを確認する。
internal static class ToolTipLayoutTests
{
    public const int Count = 12;

    // 実際にアプリで出しているツールチップの文言（折り返しの性質テスト用）。
    private static readonly string[] RealToolTips =
    [
        "控えの一覧をパネルの右側に開きます。カードを選んでスロットの「ここに表示」を押すか、カードをスロットへドラッグして配置できます。",
        "カードを選ぶと本体のスロット A〜D が「ここに表示」に変わり、押したスロットに表示します。カードをスロットへドラッグしても配置できます。右クリックで登録・名前の変更・クリアと、行の上への区切り線の追加ができます。",
        "このスロットの登録内容を空きに戻します（フォルダは削除されません）。",
        "各パネルで選択されている VS Code / Antigravity / CLI で未起動のスロットを一括起動します。",
        "管理中ウィンドウを非表示（右クリックで一括起動・すべて閉じる）",
        "AI の処理は止まりません。AI 側で停止したあとに押してください。",
        "マウスが乗っていない間の極小表示の濃さ（不透明度）を 10% 刻みで選びます。",
        "pagefile.sys がディスク上で使っている容量です。設定と使用状況に応じて Windows が拡張する場合があります。\r\n設定: システム管理\r\nメモリ確保量（コミット）12.3 GB / 上限 40.0 GB（上限まで 27.7 GB）",
        "GitHub で開く: https://github.com/example-organization/a-very-long-repository-name-for-testing/pulls?q=is%3Aopen+is%3Apr",
        "本体のスロット A〜D が「ここに表示」に変わります。押したスロットに「とても長い控えの表示名がここに入るケースを想定したタイトル」を表示します（Esc か、もう一度カードを押すと取消）。"
    ];

    private const string NoLineStartChars = "、。，．・：；？！ー〜～…）」』】〕〉》］｝)]}!?,.:;%ぁぃぅぇぉっゃゅょゎァィゥェォッャュョヮヵヶ";
    private const string NoLineEndChars = "（「『【〔〈《［｛([{";

    public static void Run(List<string> failures)
    {
        VerifySentencesAndClauses(failures);
        VerifyParentheticalClause(failures);
        VerifyPhraseBreaksAvoidMidWord(failures);
        VerifyShortQuotedLabelStaysTogether(failures);
        VerifyParticleNotAtLineStartAfterSpace(failures);
        VerifyExplicitNewLines(failures);
        VerifyRealToolTipProperties(failures);
        VerifyLongTokenFallback(failures);
        RunOnStaThread(() => VerifyWpfElementLayout(failures));
        RunOnStaThread(() => VerifyTemplateSelector(failures));
        VerifyXamlWiring(failures);
    }

    // 全角 12、半角 6.5 の固定幅で測る（Segoe UI 12px のおおよその比率）。
    private static double FakeMeasure(string text)
    {
        var width = 0.0;
        foreach (var c in text)
        {
            width += c < 0x80 ? 6.5 : 12.0;
        }

        return width;
    }

    private static void VerifySentencesAndClauses(List<string> failures)
    {
        var lines = ToolTipLineBreaker.BreakLines(RealToolTips[0], 360, FakeMeasure);
        string[] expected =
        [
            "控えの一覧をパネルの右側に開きます。",
            "カードを選んでスロットの「ここに表示」を押すか、",
            "カードをスロットへドラッグして配置できます。"
        ];
        Check(
            failures,
            "文ごとに改行し、収まらない節は読点の後で改行する",
            lines.SequenceEqual(expected),
            Describe(lines));
    }

    private static void VerifyParentheticalClause(List<string> failures)
    {
        var lines = ToolTipLineBreaker.BreakLines(RealToolTips[2], 360, FakeMeasure);
        string[] expected =
        [
            "このスロットの登録内容を空きに戻します",
            "（フォルダは削除されません）。"
        ];
        Check(
            failures,
            "補足の全角括弧は括弧の前で改行し、括弧の中を分断しない",
            lines.SequenceEqual(expected),
            Describe(lines));
    }

    private static void VerifyPhraseBreaksAvoidMidWord(List<string> failures)
    {
        var lines = ToolTipLineBreaker.BreakLines("控えの一覧をパネルの右側に開きます。", 100, FakeMeasure);
        string[] expected = ["控えの一覧を", "パネルの右側に", "開きます。"];
        Check(
            failures,
            "1 行に収まらない節は文節の切れ目（単語の途中ではない所）で折り返す",
            lines.SequenceEqual(expected),
            Describe(lines));
    }

    private static void VerifyShortQuotedLabelStaysTogether(List<string> failures)
    {
        var lines = ToolTipLineBreaker.BreakLines("スロットの「ここに表示」を押す", 108, FakeMeasure);
        string[] expected = ["スロットの", "「ここに表示」を", "押す"];
        Check(
            failures,
            "短い鉤括弧（画面上の名前）は途中で切らない",
            lines.SequenceEqual(expected),
            Describe(lines));
    }

    private static void VerifyParticleNotAtLineStartAfterSpace(List<string> failures)
    {
        var lines = ToolTipLineBreaker.BreakLines("VS Code の設定", 50, FakeMeasure);
        Check(
            failures,
            "英単語の後の空白で改行しても、助詞（の・で など）を行頭に置かない",
            lines.Count > 1 && lines.All(line => !line.StartsWith('の')),
            Describe(lines));
    }

    private static void VerifyExplicitNewLines(List<string> failures)
    {
        var lines = ToolTipLineBreaker.BreakLines("システムモニタ\r\n注意: メモリ使用率が高い\n\n", 360, FakeMeasure);
        string[] expected = ["システムモニタ", "注意: メモリ使用率が高い"];
        Check(
            failures,
            "元の改行は必ず改行し、末尾の空行は出さない",
            lines.SequenceEqual(expected),
            Describe(lines));
    }

    private static void VerifyRealToolTipProperties(List<string> failures)
    {
        var problems = new List<string>();
        foreach (var width in new[] { 120.0, 200.0, 280.0, 360.0 })
        {
            foreach (var text in RealToolTips)
            {
                var lines = ToolTipLineBreaker.BreakLines(text, width, FakeMeasure);
                var joined = string.Concat(lines).Replace(" ", string.Empty, StringComparison.Ordinal);
                var original = text.Replace("\r", string.Empty, StringComparison.Ordinal)
                    .Replace("\n", string.Empty, StringComparison.Ordinal)
                    .Replace(" ", string.Empty, StringComparison.Ordinal);
                if (joined != original)
                {
                    problems.Add($"w={width}: 文字が欠けた/増えた: {Describe(lines)}");
                }

                for (var i = 0; i < lines.Count; i++)
                {
                    var line = lines[i];
                    if (line.Length == 0)
                    {
                        continue;
                    }

                    if (FakeMeasure(line) > width)
                    {
                        problems.Add($"w={width}: 幅超過「{line}」");
                    }

                    if (i > 0 && NoLineStartChars.IndexOf(line[0]) >= 0)
                    {
                        problems.Add($"w={width}: 行頭禁則「{line}」");
                    }

                    if (NoLineEndChars.IndexOf(line[^1]) >= 0)
                    {
                        problems.Add($"w={width}: 行末禁則「{line}」");
                    }

                    if (line != line.Trim())
                    {
                        problems.Add($"w={width}: 行の前後に空白「{line}」");
                    }
                }
            }
        }

        Check(
            failures,
            "実際の文言: 幅に収まり、文字を失わず、句読点・閉じ括弧を行頭に、開き括弧を行末に置かない",
            problems.Count == 0,
            string.Join(" / ", problems.Take(6)));
    }

    private static void VerifyLongTokenFallback(List<string> failures)
    {
        var url = "https://github.com/example-organization/a-very-long-repository-name-for-testing/pulls";
        var lines = ToolTipLineBreaker.BreakLines(url, 160, FakeMeasure);
        var preserved = string.Concat(lines) == url;
        var withinWidth = lines.All(line => FakeMeasure(line) <= 160);
        var breaksAtSeparators = lines.Take(lines.Count - 1).All(line => "/-.".Contains(line[^1]));
        Check(
            failures,
            "区切りの無い長い URL は幅で切り、なるべく / - . の直後で改行する",
            lines.Count > 1 && preserved && withinWidth && breaksAtSeparators,
            Describe(lines));
    }

    private static void VerifyWpfElementLayout(List<string> failures)
    {
        var element = new WrappedToolTipText
        {
            Text = RealToolTips[0],
            MaxLineWidth = 360,
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 12
        };
        element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var desired = element.DesiredSize;
        Check(
            failures,
            "WrappedToolTipText: 実フォントで 3 行（文・読点の位置）に割り付け、最大幅以内に収まる",
            element.Lines.Count == 3
            && element.Lines[1].EndsWith('、')
            && desired.Width > 0 && desired.Width <= 360
            && desired.Height > 3 * 12,
            $"lines={Describe(element.Lines)}, desired={desired}");

        var single = new WrappedToolTipText
        {
            Text = "閉じる",
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 12
        };
        single.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Check(
            failures,
            "WrappedToolTipText: 短い文言は 1 行・文字幅ぴったりで、余計な横幅を取らない",
            single.Lines.Count == 1 && single.DesiredSize.Width is > 0 and < 80,
            $"lines={Describe(single.Lines)}, desired={single.DesiredSize}");
    }

    private static void VerifyTemplateSelector(List<string> failures)
    {
        var textTemplate = new DataTemplate();
        var selector = new ToolTipContentTemplateSelector { TextTemplate = textTemplate };
        var container = new ContentPresenter();
        Check(
            failures,
            "テンプレート選択: 文字列は折り返し表示、要素（StackPanel など）はそのまま表示",
            ReferenceEquals(selector.SelectTemplate("説明", container), textTemplate)
            && selector.SelectTemplate(new StackPanel(), container) is null,
            null);
    }

    private static void VerifyXamlWiring(List<string> failures)
    {
        var root = FindRepoRoot();
        var appXaml = File.ReadAllText(Path.Combine(root, "src", "TurtleAIQuartetHub.Panel", "App.xaml"));
        var mainXaml = File.ReadAllText(Path.Combine(root, "src", "TurtleAIQuartetHub.Panel", "MainWindow.xaml"));
        var styleStart = appXaml.IndexOf("<Style TargetType=\"ToolTip\">", StringComparison.Ordinal);
        var styleEnd = styleStart < 0 ? -1 : appXaml.IndexOf("</Style>", styleStart, StringComparison.Ordinal);
        var style = styleEnd < 0 ? string.Empty : appXaml[styleStart..styleEnd];
        Check(
            failures,
            "XAML 統合: アプリ全体のツールチップを黒地＋緑の縁取りにし、文字列は WrappedToolTipText で折り返す",
            style.Contains("OverridesDefaultStyle", StringComparison.Ordinal)
            && style.Contains("#3F9466", StringComparison.Ordinal)
            && style.Contains("ToolTipContentTemplateSelector", StringComparison.Ordinal)
            && appXaml.Contains("<local:WrappedToolTipText", StringComparison.Ordinal)
            && !mainXaml.Contains("<ToolTip.ContentTemplate>", StringComparison.Ordinal),
            $"styleFound={styleStart >= 0}");
    }

    private static string Describe(IReadOnlyList<string> lines) => "[" + string.Join(" | ", lines) + "]";

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "TurtleAIQuartetHub.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("TurtleAIQuartetHub.sln が見つかりませんでした。");
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(captured).Throw();
        }
    }

    private static void Check(List<string> failures, string name, bool condition, string? detail)
    {
        if (!condition)
        {
            failures.Add(detail is null ? $"ToolTip: {name}" : $"ToolTip: {name}: {detail}");
        }
    }
}
