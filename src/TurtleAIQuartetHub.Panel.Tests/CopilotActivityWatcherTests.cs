using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Text.Json;
using TurtleAIQuartetHub.Panel.Models;
using TurtleAIQuartetHub.Panel.Services;

// VS Code の GitHub Copilot をフックなしで表示する機能（既定はオフ）。会話の記録から読み取る開始・完了・中断が、
// 複数の会話・サブエージェント・古い記録・遅れて書かれる記録でずれないことを確認する。
internal static class CopilotActivityWatcherTests
{
    public static int Count { get; private set; }

    public static void Run(List<string> failures)
    {
        Count = 0;
        VerifySetting(failures);
        VerifyLocalSession(failures);
        VerifyLocalOldRecords(failures);
        VerifyLocalSeparation(failures);
        VerifyLocalCleanup(failures);
        VerifyRewrite(failures);
        VerifyAgentHost(failures);
        VerifyHookPriority(failures);
        VerifyTracker(failures);
    }

    private static void VerifySetting(List<string> failures)
    {
        Check(failures, "フックなし: 既定はオフ", !new AppConfig().WatchCopilotWithoutHooks);
        Check(failures, "フックなし: 設定ファイルに書いて読み戻せ、書いていない古い設定ではオフ",
            JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(new AppConfig { WatchCopilotWithoutHooks = true }))!.WatchCopilotWithoutHooks
            && !JsonSerializer.Deserialize<AppConfig>("{}")!.WatchCopilotWithoutHooks);
    }

    private static void VerifyLocalSession(List<string> failures)
    {
        using (var box = new Sandbox())
        {
            box.Poll(0);
            box.Transcript("a", "s1", ("session.start", 10));
            Check(failures, "ローカル: 新しい会話の最初の記録で開始を知らせる（時刻は記録の時刻）",
                box.Poll(12) is ["Start s1 @10 A"]);
            box.Transcript("a", "s1", ("assistant.turn_start", 14), ("assistant.message", 15), ("tool.execution_start", 15), ("tool.execution_complete", 18));
            Check(failures, "ローカル: 作業の途中の記録では何も知らせない", box.Poll(20) is []);
            box.NewChat("a", "s1", Request(10, 0));
            Check(failures, "ローカル: 1 分ごとの保存に「応答中」とあっても開始を重ねない", box.Poll(60) is []);
            box.Chat("a", "s1", State(0, 1, 75));
            Check(failures, "ローカル: 完了は保存された時刻で知らせる", box.Poll(120) is ["Stop s1 @75 A"]);

            box.Transcript("a", "s1", ("assistant.turn_end", 75), ("user.message", 200), ("assistant.turn_start", 200));
            Check(failures, "ローカル: 前の応答の後始末と次の指示がまとめて書かれても、開始は次の指示の時刻",
                box.Poll(202) is ["Start s1 @200 A"]);
            box.Chat("a", "s1", Push(Request(200, 0)), State(1, 2, 230));
            Check(failures, "ローカル: 停止ボタンで止めた応答は、完了ではなく中断", box.Poll(240) is ["Interrupt s1 @230 A"]);
        }

        using (var box = new Sandbox())
        {
            box.NewChat("a", "s1");
            box.Poll(0);
            box.Chat("a", "s1", Push(Request(20, 1, 45)));
            Check(failures, "ローカル: 保存の合間に始まって終わった応答は、開始と完了を続けて知らせる（かかった時間が正確）",
                box.Poll(60) is ["Start s1 @20 A", "Stop s1 @45 A"]);
            box.Chat("a", "s1", Push(Request(50, 1, 58)), Push(Request(70, 0)));
            Check(failures, "ローカル: 終わった応答と動いている応答が一緒に保存されても、最後は作業中",
                box.Poll(120) is ["Start s1 @50 A", "Stop s1 @58 A", "Start s1 @70 A"]);
            box.Chat("a", "s1", State(2, 4));
            Check(failures, "ローカル: 許可や質問の確認待ちは作業の途中（表示を変えない）", box.Poll(180) is []);
            box.Chat("a", "s1", State(2, 0), State(2, 3, 200));
            Check(failures, "ローカル: 失敗で終わった応答も、終わったこととして知らせる", box.Poll(240) is ["Stop s1 @200 A"]);
        }

        using (var box = new Sandbox())
        {
            box.Poll(0);
            box.NewChat("a", "s1", Request(10, 0));
            box.Poll(60);
            box.Chat("a", "s1", State(0, 2, 65), Push(Request(66, 0)));
            Check(failures, "ローカル: 応答を止めてすぐ送り直しても、新しい指示の作業中になる",
                box.Poll(120) is ["Interrupt s1 @65 A", "Start s1 @66 A"]);
        }

        using (var box = new Sandbox())
        {
            box.Poll(0);
            box.Transcript("a", "s1", ("session.start", 10));
            box.NewChat("a", "s1", Request(10, 0));
            box.Poll(60);
            var quiet = true;
            for (var at = 62; at < 3600; at += 2)
            {
                quiet &= box.Poll(at) is [];
            }

            Check(failures, "ローカル: 記録が動かない長い処理（1 時間のビルドなど）でも、途中で終わりとみなさない", quiet);
            box.Chat("a", "s1", State(0, 1, 3590));
            Check(failures, "ローカル: 長い処理のあとの完了を知らせる", box.Poll(3602) is ["Stop s1 @3590 A"]);
        }
    }

    private static void VerifyLocalOldRecords(List<string> failures)
    {
        using (var box = new Sandbox())
        {
            box.NewChat("a", "done", Request(-9000, 1, -8000));
            box.NewChat("a", "stuck", Request(-90000, 0));
            box.Transcript("a", "done", ("user.message", -9000), ("assistant.turn_start", -8999));
            box.Transcript("a", "stuck", ("user.message", -90000), ("assistant.turn_start", -90000));
            Check(failures, "古い記録: 見張り始める前の会話では何も知らせない", box.Poll(0) is [] && box.Poll(2) is []);
            box.Transcript("a", "done", ("assistant.turn_end", -8000));
            box.Chat("a", "done", State(0, 1, -8000), """{"kind":1,"k":["customTitle"],"v":"x"}""");
            Check(failures, "古い記録: 古い時刻の出来事があとから追記されても無視する", box.Poll(60) is []);
            box.NewChat("a", "copied", Request(-5000, 1, -4000), Request(-3000, 0));
            box.Transcript("a", "copied", ("session.start", -5000), ("user.message", -3000));
            Check(failures, "古い記録: 古い内容のファイルが新しく現れても無視する", box.Poll(62) is []);
            box.Transcript("a", "stuck", ("user.message", 100), ("assistant.turn_start", 100));
            Check(failures, "古い記録: 応答待ちのまま残った会話でも、新しい指示は知らせる", box.Poll(102) is ["Start stuck @100 A"]);
        }

        using (var box = new Sandbox())
        {
            box.NewChat("a", "s1");
            box.Poll(0);
            box.Chat("a", "s1", Push(Request(-30, 0)));
            Check(failures, "見張り始め: 直前に送っていた指示は、最初の保存で作業中として拾う", box.Poll(40) is ["Start s1 @-30 A"]);
        }

        using (var box = new Sandbox())
        {
            box.NewChat("a", "s1", Request(-600, 0));
            box.Poll(0);
            box.Chat("a", "s1", State(0, 1, 30));
            Check(failures, "見張り始め: 動いていた応答の完了は知らせる", box.Poll(60) is ["Stop s1 @30 A"]);
        }
    }

    private static void VerifyLocalSeparation(List<string> failures)
    {
        using (var box = new Sandbox())
        {
            box.Poll(0);
            box.Transcript("a", "s1", ("session.start", 10));
            box.Transcript("a", "s2", ("session.start", 11));
            box.Transcript("b", "s3", ("session.start", 12));
            Check(failures, "複数: 同じウィンドウの 2 つの会話と別のウィンドウの会話を、それぞれ開始として知らせる",
                box.Poll(14) is ["Start s1 @10 A", "Start s2 @11 A", "Start s3 @12 B"]);
            box.NewChat("a", "s1", Request(10, 0));
            box.NewChat("a", "s2", Request(11, 1, 40));
            box.NewChat("b", "s3", Request(12, 0));
            Check(failures, "複数: 1 つの会話が終わっても、ほかの会話は作業中のまま", box.Poll(60) is ["Stop s2 @40 A"]);
            box.Chat("b", "s3", State(0, 1, 90));
            box.Chat("a", "s1", State(0, 1, 80));
            Check(failures, "複数: 同時に見つかった完了は、終わった順に、それぞれのウィンドウへ知らせる",
                box.Poll(120) is ["Stop s1 @80 A", "Stop s3 @90 B"]);
        }

        using (var box = new Sandbox())
        {
            box.Poll(0);
            box.Transcript("a", "s1", ("session.start", 10));
            box.Poll(12);
            box.NewChat("a", "s1", Request(10, 0));
            box.Poll(60);
            box.Transcript("a", "s1", ("user.message", 70), ("assistant.turn_start", 70), ("assistant.turn_end", 80), ("user.message", 81), ("assistant.turn_start", 81));
            Check(failures, "サブエージェント: 途中の指示や返答の終わりを、開始や完了と取り違えない", box.Poll(82) is []);
            box.Chat("a", "s1", State(0, 1, 100));
            Check(failures, "サブエージェント: 親の応答が終わったときに 1 度だけ完了を知らせる",
                box.Poll(120) is ["Stop s1 @100 A"] && box.Poll(122) is []);
        }
    }

    private static void VerifyLocalCleanup(List<string> failures)
    {
        using (var box = new Sandbox())
        {
            box.Poll(0);
            box.Transcript("a", "s1", ("session.start", 10));
            box.Poll(12);
            var quiet = box.PollThrough(14, 150);
            Check(failures, "片付け: 応答中の裏付けが取れないまま動きが止まった開始は、光らせずに片付ける",
                quiet && box.PollThrough(152, 170, "Interrupt s1"));
        }

        using (var box = new Sandbox())
        {
            box.Poll(0);
            box.Transcript("a", "s1", ("session.start", 10));
            box.Poll(12);
            Check(failures, "片付け: PC のスリープで空いた時間は、動きがない時間に数えない", box.Poll(9000) is [] && box.Poll(9002) is []);
        }

        using (var box = new Sandbox())
        {
            box.Poll(0);
            box.NewChat("a", "s1", Request(10, 0));
            box.Poll(12);
            File.Delete(box.ChatPath("a", "s1"));
            Check(failures, "片付け: 会話を削除したら作業中を止める", box.Poll(14) is ["Interrupt s1 @14 A"]);
        }

        using (var box = new Sandbox())
        {
            box.Poll(0);
            box.NewChat("a", "s1", Request(10, 0));
            box.Poll(12);
            Check(failures, "片付け: スロットの情報が一瞬読めないだけでは止めない",
                box.Poll(14, []) is [] && box.Poll(16) is []);
            Check(failures, "片付け: ウィンドウを閉じて見張りから外れた会話は止める",
                box.Poll(18, []) is [] && box.Poll(40, []) is ["Interrupt s1 @40 A"]);
        }

        using (var box = new Sandbox())
        {
            box.Poll(0);
            box.NewChat("a", "s1", Request(10, 0));
            box.AgentHost("h1", "vscode-agent-host", box.WorkspaceA, ("user.message", 10, ""));
            box.Poll(12);
            Check(failures, "片付け: 設定をオフにしたら、作業中として知らせた会話をすべて止める",
                box.Stop(20) is ["Interrupt s1 @20 A", "Interrupt h1 @20 A"] && box.Stop(21) is []);
        }
    }

    private static void VerifyRewrite(List<string> failures)
    {
        using (var box = new Sandbox())
        {
            box.NewChat("a", "s1", Request(-100, 1, -90));
            box.Chat("a", "s1", """{"kind":1,"k":["inputState"],"v":{"text":"0123456789012345678901234567890123456789012345678901234567890123456789"}}""");
            box.Poll(0);
            box.Chat("a", "s1", Push(Request(10, 0)));
            box.Poll(60);
            box.NewChat("a", "s1", Request(10, 1, 70));
            Check(failures, "書き直し: 記録が 1 行にまとめ直されても、完了を見つける", box.Poll(120) is ["Stop s1 @70 A"]);
            box.Chat("a", "s1", Push(Request(130, 0)));
            Check(failures, "書き直し: まとめ直したあとの追記も続けて読む", box.Poll(180) is ["Start s1 @130 A"]);
        }

        using (var box = new Sandbox())
        {
            box.NewChat("a", "s1", Request(-9000, 1, -8000), Request(-7000, 0));
            box.Chat("a", "s1", """{"kind":1,"k":["inputState"],"v":{"text":"0123456789012345678901234567890123456789012345678901234567890123456789"}}""");
            box.Poll(0);
            box.NewChat("a", "s1", Request(-9000, 1, -8000), Request(-7000, 0));
            Check(failures, "書き直し: まとめ直された古い「応答待ち」を、開始と取り違えない", box.Poll(60) is []);
        }

        using (var box = new Sandbox())
        {
            box.NewChat("a", "s1");
            box.Poll(0);
            var line = Push(Request(10, 1, 20));
            File.AppendAllText(box.ChatPath("a", "s1"), line[..40]);
            var partial = box.Poll(60);
            File.AppendAllText(box.ChatPath("a", "s1"), line[40..] + "\n");
            Check(failures, "読み取り: 書きかけの行は、書き終わってから読む",
                partial is [] && box.Poll(62) is ["Start s1 @10 A", "Stop s1 @20 A"]);
            using var locked = new FileStream(box.ChatPath("a", "s1"), FileMode.Append, FileAccess.Write, FileShare.None);
            locked.Write("\n"u8);
            locked.Flush();
            box.Transcript("a", "s2", ("session.start", 63));
            Check(failures, "読み取り: 読めない記録があっても例外にしない", box.Poll(64) is not null);
        }

        var updates = new List<CopilotChatSessionLog.RequestUpdate>();
        var isProgress = CopilotChatSessionLog.ParseLine(
            Encoding.UTF8.GetBytes("""{"kind":2,"k":["requests",0,"response"],"v":[{"value":"\"modelState\":{\"value\":1,\"completedAt\":1}"}]}"""), updates);
        Check(failures, "読み取り: 返答の本文に同じ言葉があっても、状態と取り違えない", isProgress && updates.Count == 0);
        Check(failures, "読み取り: 壊れた行・関係のない行は無視する",
            !CopilotChatSessionLog.ParseLine("{\"kind\":2,"u8.ToArray(), updates)
            && !CopilotChatSessionLog.ParseLine("[]"u8.ToArray(), updates)
            && !CopilotChatSessionLog.ParseLine("""{"kind":1,"k":["customTitle"],"v":"a"}"""u8.ToArray(), updates)
            && updates.Count == 0
            && !CopilotEventLog.TryParse("{\"type\":1}"u8, out _));
    }

    private static void VerifyAgentHost(List<string> failures)
    {
        const string vscode = "vscode-agent-host";
        using (var box = new Sandbox())
        {
            box.AgentHost("old", vscode, box.WorkspaceA, ("user.message", -500, ""), ("assistant.turn_start", -499, ""));
            Check(failures, "Agent Host: 見張り始める前の記録では何も知らせない", box.Poll(0) is []);
            box.AgentHost("h1", vscode, box.WorkspaceA, ("session.start", 10, ""), ("user.message", 11, ""), ("assistant.turn_start", 12, ""));
            Check(failures, "Agent Host: 指示を送ったら開始を知らせる", box.Poll(12) is ["Start h1 @11 A"]);
            box.AgentHost("h1", null, null, ("assistant.message", 20, Tools), ("assistant.turn_end", 21, ""));
            Check(failures, "Agent Host: ツールを使った回の終わりは、時間が空いても完了とみなさない",
                box.Poll(22) is [] && box.Poll(60) is []);
            box.AgentHost("h1", null, null, ("assistant.turn_start", 61, ""), ("assistant.message", 70, ""), ("assistant.turn_end", 71, ""));
            Check(failures, "Agent Host: 最後の返答が終わったら、続きがないことを確かめて完了を知らせる",
                box.Poll(71) is [] && box.Poll(73) is ["Stop h1 @71 A"] && box.Poll(75) is []);
            box.AgentHost("h1", null, null, ("user.message", 80, ""), ("assistant.turn_start", 80, ""), ("abort", 85, ""));
            Check(failures, "Agent Host: 途中で止めた応答は中断", box.Poll(86) is ["Start h1 @80 A", "Interrupt h1 @85 A"]);
            box.AgentHost("h1", null, null, ("assistant.turn_end", 85, ""));
            Check(failures, "Agent Host: 中断のあとの後始末で完了を知らせない", box.Poll(90) is []);
        }

        using (var box = new Sandbox())
        {
            box.Poll(0);
            box.AgentHost("h1", vscode, box.WorkspaceB + "\\src", ("user.message", 10, ""), ("assistant.turn_start", 10, ""),
                ("assistant.message", 11, Tools), ("subagent.started", 12, Subagent), ("user.message", 12, Subagent), ("assistant.turn_start", 12, Subagent),
                ("assistant.message", 13, Subagent), ("assistant.turn_end", 14, Subagent));
            Check(failures, "Agent Host: サブエージェントの返答が終わっても、親の応答は作業中のまま（配下のフォルダも対象）",
                box.Poll(14) is ["Start h1 @10 B"] && box.Poll(30) is []);
            box.AgentHost("h1", null, null, ("assistant.turn_end", 31, ""), ("assistant.turn_start", 31, ""), ("assistant.message", 32, ""),
                ("assistant.turn_end", 33, ""), ("user.message", 34, ""), ("assistant.turn_start", 34, ""));
            Check(failures, "Agent Host: 完了してすぐ次の指示を送っても、完了と開始を順に知らせる",
                box.Poll(35) is ["Stop h1 @33 B", "Start h1 @34 B"]);
        }

        using (var box = new Sandbox())
        {
            box.Poll(0);
            box.AgentHost("cli", "github/cli", box.WorkspaceA, ("user.message", 10, ""), ("assistant.turn_start", 10, ""));
            box.AgentHost("other", vscode, @"C:\elsewhere", ("user.message", 10, ""), ("assistant.turn_start", 10, ""));
            Check(failures, "Agent Host: Copilot CLI の会話と、開いていないフォルダの会話は対象にしない", box.Poll(12) is []);
        }

        using (var box = new Sandbox())
        {
            box.Poll(0);
            box.AgentHost("h1", null, null, ("user.message", 10, ""));
            var beforeDescription = box.Poll(12);
            box.AgentHost("h1", vscode, box.WorkspaceA);
            Check(failures, "Agent Host: 説明書きが遅れて作られても、最初の指示から知らせる",
                beforeDescription is [] && box.Poll(14) is ["Start h1 @10 A"]);
            Directory.Delete(box.AgentHostDirectory("h1"), recursive: true);
            Check(failures, "Agent Host: 会話が消えたら作業中を止める", box.Poll(16) is ["Interrupt h1 @16 A"]);
        }
    }

    private static void VerifyHookPriority(List<string> failures)
    {
        using var box = new Sandbox();
        box.Poll(0);
        box.Hooked["s1"] = 0;
        box.Transcript("a", "s1", ("session.start", 10));
        box.Transcript("a", "s2", ("session.start", 11));
        Check(failures, "フック優先: フックの知らせが届いた会話は、記録からは知らせない（ほかの会話は知らせる）",
            box.Poll(12) is ["Start s2 @11 A"]);
        box.Hooked["s2"] = 0;
        box.NewChat("a", "s2", Request(11, 1, 30));
        Check(failures, "フック優先: 途中からフックが届いた会話も、そのあとはフックに任せる", box.Poll(60) is []);
    }

    private static void VerifyTracker(List<string> failures)
    {
        var t0 = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        AiHookEvent Record(string id, AiHookEventKind kind) =>
            new("copilot", kind == AiHookEventKind.Start ? "userPromptSubmitted" : "agentStop", kind, @"C:\work\a", id) { IsFromRecords = true };

        var tracker = new AiActivityTracker();
        tracker.Apply(Record("s1", AiHookEventKind.Start), t0);
        tracker.Apply(Record("s2", AiHookEventKind.Start), t0.AddSeconds(5));
        tracker.Apply(Record("s1", AiHookEventKind.Stop), t0.AddSeconds(65));
        Check(failures, "表示: 記録からの完了でも、かかった時間は実際の時間。残った会話の緑は続く",
            tracker is { State: AiActivityState.Done, WorkingSessionCount: 1 } && tracker.CompletedDuration == TimeSpan.FromSeconds(65)
            && tracker.IsWorking("copilot", "s2") && !tracker.IsWorking("copilot", "s1"));

        tracker.Apply(Record("unknown", AiHookEventKind.Stop), t0.AddSeconds(70));
        Check(failures, "表示: 開始を知らない会話の完了で、動いている別の会話を止めない", tracker.WorkingSessionCount == 1);
        tracker.Apply(Record("unknown", AiHookEventKind.Interrupt), t0.AddSeconds(71));
        Check(failures, "表示: 開始を知らない会話の中断で、動いている別の会話を止めない", tracker.WorkingSessionCount == 1);

        tracker.Apply(Record("s3", AiHookEventKind.Start), t0.AddSeconds(60));
        Check(failures, "表示: 遅れて読んだ開始で、それよりあとに付いた完了の青を消さない",
            tracker.State == AiActivityState.Done && tracker.CompletedAt == t0.AddSeconds(70));
        tracker.Apply(Record("s3", AiHookEventKind.Stop), t0.AddSeconds(66));
        Check(failures, "表示: 遅れて読んだ古い完了で、新しい完了の時刻を上書きしない",
            tracker.CompletedAt == t0.AddSeconds(70) && !tracker.IsWorking("copilot", "s3"));
        tracker.Apply(Record("s2", AiHookEventKind.Start), t0.AddSeconds(90));
        Check(failures, "表示: 完了のあとの新しい指示では、フックと同じく青を消して緑に戻る", tracker.State == AiActivityState.Working);
    }

    private const string Tools = """ "toolRequests":[{"name":"x"}] """;
    private const string Subagent = """ "parentToolCallId":"call_1" """;

    private static readonly DateTimeOffset Base = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static long Ms(double seconds) => Base.AddSeconds(seconds).ToUnixTimeMilliseconds();

    private static string Request(double at, int state, double? completedAt = null) =>
        $$"""{"requestId":"r{{at}}","timestamp":{{Ms(at)}},"message":{"text":"\"modelState\":{\"value\":1}"},"response":[],"modelState":{{StateValue(state, completedAt)}}}""";

    private static string StateValue(int state, double? completedAt) =>
        completedAt is { } at ? $$"""{"value":{{state}},"completedAt":{{Ms(at)}}}""" : $$"""{"value":{{state}}}""";

    private static string Push(string request) => $$"""{"kind":2,"k":["requests"],"v":[{{request}}]}""";

    private static string State(int index, int state, double? completedAt = null) =>
        $$"""{"kind":1,"k":["requests",{{index}},"modelState"],"v":{{StateValue(state, completedAt)}}}""";

    private static void Check(List<string> failures, string name, bool condition)
    {
        Count++;
        if (!condition)
        {
            failures.Add(name);
        }
    }

    // 2 つのワークスペース（A・B）と Copilot の設定フォルダを一時フォルダに作り、時刻を進めながら見張らせる。
    private sealed class Sandbox : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), $"quartet-copilot-watch-{Guid.NewGuid():N}");
        private readonly CopilotActivityWatcher _watcher;
        private readonly IReadOnlyList<CopilotWatchTarget> _targets;

        public Sandbox()
        {
            WorkspaceA = Path.Combine(_root, "work", "a");
            WorkspaceB = Path.Combine(_root, "work", "b");
            _targets = [new CopilotWatchTarget(WorkspaceA, [Storage("a")]), new CopilotWatchTarget(WorkspaceB, [Storage("b")])];
            _watcher = new CopilotActivityWatcher(Path.Combine(_root, "copilot"), Hooked);
            Directory.CreateDirectory(_root);
        }

        public ConcurrentDictionary<string, byte> Hooked { get; } = new(StringComparer.OrdinalIgnoreCase);

        public string WorkspaceA { get; }

        public string WorkspaceB { get; }

        public List<string> Poll(double at) => Poll(at, _targets);

        public List<string> Poll(double at, IReadOnlyList<CopilotWatchTarget> targets) => Describe(_watcher.Poll(targets, Base.AddSeconds(at)));

        public List<string> Stop(double at) => Describe(_watcher.Stop(Base.AddSeconds(at)));

        // from から to まで 2 秒ごとに見る。expected が null なら何も起きないこと、そうでなければ 1 度だけ起きることを確かめる。
        public bool PollThrough(double from, double to, string? expected = null)
        {
            var found = new List<string>();
            for (var at = from; at <= to; at += 2)
            {
                found.AddRange(Poll(at));
            }

            return expected is null ? found.Count == 0 : found.Count == 1 && found[0].StartsWith(expected, StringComparison.Ordinal);
        }

        public string ChatPath(string workspace, string id) => Path.Combine(Storage(workspace), "chatSessions", $"{id}.jsonl");

        public string AgentHostDirectory(string id) => Path.Combine(_root, "copilot", "session-state", id);

        public void NewChat(string workspace, string id, params string[] requests)
        {
            Write(ChatPath(workspace, id), [$$$"""{"kind":0,"v":{"version":3,"sessionId":"{{{id}}}","requests":[{{{string.Join(",", requests)}}}]}}"""], append: false);
        }

        public void Chat(string workspace, string id, params string[] lines) => Write(ChatPath(workspace, id), lines, append: true);

        public void Transcript(string workspace, string id, params (string Type, double At)[] events)
        {
            Write(
                Path.Combine(Storage(workspace), "GitHub.copilot-chat", "transcripts", $"{id}.jsonl"),
                events.Select(item => Event(item.Type, item.At, "\"content\":\"x\"")),
                append: true);
        }

        public void AgentHost(string id, string? clientName, string? cwd, params (string Type, double At, string Data)[] events)
        {
            var directory = AgentHostDirectory(id);
            if (clientName is not null)
            {
                Write(Path.Combine(directory, "workspace.yaml"), [$"id: {id}", $"cwd: {cwd}", $"client_name: {clientName}"], append: false);
            }

            Write(Path.Combine(directory, "events.jsonl"), events.Select(item => Event(item.Type, item.At, item.Data)), append: true);
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (IOException)
            {
                // 一時フォルダの片付けに失敗しても、検証の結果には影響しない。
            }
        }

        private string Storage(string workspace) => Path.Combine(_root, "storage", workspace);

        private List<string> Describe(IReadOnlyList<CopilotWatchSignal> signals) => signals
            .Select(signal => $"{signal.Event.Kind} {signal.Event.SessionId} @{(signal.At - Base).TotalSeconds:0} "
                + (AiActivitySlotMatcher.IsSameWorkspace(signal.Event.Cwd, WorkspaceA) ? "A" : AiActivitySlotMatcher.IsSameWorkspace(signal.Event.Cwd, WorkspaceB) ? "B" : "?"))
            .ToList();

        private static string Event(string type, double at, string data) =>
            $$$"""{"type":"{{{type}}}","data":{ {{{data}}} },"id":"e","timestamp":"{{{Base.AddSeconds(at):yyyy-MM-ddTHH:mm:ss.fffZ}}}","parentId":null}""";

        private static void Write(string path, IEnumerable<string> lines, bool append)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var text = string.Concat(lines.Select(line => line + "\n"));
            if (append)
            {
                File.AppendAllText(path, text);
            }
            else
            {
                File.WriteAllText(path, text);
            }
        }
    }
}
