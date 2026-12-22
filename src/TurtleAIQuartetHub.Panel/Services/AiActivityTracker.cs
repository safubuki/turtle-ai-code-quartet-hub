using System.IO;
using TurtleAIQuartetHub.Panel.Models;

namespace TurtleAIQuartetHub.Panel.Services;

public enum AiHookEventKind
{
    Unknown,
    Start,
    Stop,
    Interrupt
}

public sealed record AiHookEvent(string Tool, string EventName, AiHookEventKind Kind, string Cwd, string SessionId, string Detail = "")
{
    // フックなしの表示（CopilotActivityWatcher）が記録から読み取った出来事。会話の ID は必ず正しく、時刻は記録に
    // 書かれた実際の時刻（読み取るまでに最大 1 分ほど遅れる）。フックの知らせでは false。
    public bool IsFromRecords { get; init; }
}

public static class AiHookEventParser
{
    public const string CommandName = "--ai-event";

    // パイプで届く引数: ["--ai-event", tool, event, cwd, session, detail]
    public static AiHookEvent? TryParse(IReadOnlyList<string> args)
    {
        if (args.Count < 4 || !string.Equals(args[0], CommandName, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var tool = args[1].Trim().ToLowerInvariant();
        var eventName = args[2].Trim();
        var cwd = args[3].Trim();
        var session = args.Count > 4 ? args[4].Trim() : string.Empty;
        var detail = args.Count > 5 ? args[5].Trim() : string.Empty;
        if (tool.Length == 0 || eventName.Length == 0 || cwd.Length == 0)
        {
            return null;
        }

        return new AiHookEvent(tool, eventName, Classify(eventName, detail), cwd, session, detail);
    }

    public static AiHookEventKind Classify(string eventName, string detail)
    {
        switch (eventName.Trim().ToLowerInvariant())
        {
            case "userpromptsubmit":
            case "userpromptsubmitted":
            case "preinvocation":
                // Antigravity は毎回のモデル呼び出し前に PreInvocation を送る。作業中への遷移はべき等に保つ。
                return AiHookEventKind.Start;
            case "stop":
            case "agentstop":
                // Antigravity はバックグラウンドタスク実行中（1 task running）の待機時にも
                // fullyIdle=false で Stop(NO_TOOL_CALL) を送る。まだ作業継続中のため完了（青）にせず緑を維持する。
                if (detail.Trim().Equals("background_tasks_running", StringComparison.OrdinalIgnoreCase))
                {
                    return AiHookEventKind.Unknown;
                }

                // Antigravity の USER_CANCELED / cancel 等や Copilot の abort / user_exit は
                // ユーザー自身による中断。偽の完了（青）を残さず、作業中の緑だけを止める。
                return IsCancellationReason(detail)
                    ? AiHookEventKind.Interrupt
                    : AiHookEventKind.Stop;
            case "stopfailure":
            case "stopcancelled":
                // Claude Code / Grok は失敗・中断を Stop 以外のイベントで知らせる。
                // 作業中の緑が残らないよう同じ完了表示へ移す。
                return AiHookEventKind.Stop;
            case "erroroccurred":
                // Copilot CLI の回復可能なツールエラーはターン継続中のため無視し、
                // 非回復の失敗だけが作業中を終了して完了（青）で知らせる。
                return detail.Trim().Equals("recoverable", StringComparison.OrdinalIgnoreCase)
                    ? AiHookEventKind.Unknown
                    : AiHookEventKind.Stop;
            case "permissionrequest":
                // Codex の許可確認は作業の途中。開始済みの緑の周回を続け、青い光にはしない。
                return AiHookEventKind.Unknown;
            case "notification":
                // permission_prompt / elicitation_dialog は許可や質問の確認で、作業の途中。表示を変えない。
                // idle_prompt は入力待ち（AI はもう動いていない）。Esc / Ctrl+C の中断では Stop が来ないため、
                // 残った作業中だけを光らせずに止める。完了の光は付けない（消した光を戻さない）。
                return detail.Trim().ToLowerInvariant() switch
                {
                    "idle_prompt" => AiHookEventKind.Interrupt,
                    _ => AiHookEventKind.Unknown
                };
            case "interrupt":
            case "sessionend":
                return AiHookEventKind.Interrupt;
            default:
                return AiHookEventKind.Unknown;
        }
    }

    private static bool IsCancellationReason(string detail)
    {
        return detail.Trim().ToLowerInvariant() switch
        {
            "user_canceled"
            or "user_cancelled"
            or "cancel"
            or "canceled"
            or "cancelled"
            or "abort"
            or "aborted"
            or "user_exit"
            or "interrupted" => true,
            _ => false
        };
    }
}

// スロット 1 つ分の AI 状態。作業中の会話（セッション）と、まだ見ていない完了を別々に持つ。
// 作業中は時間では片付けない（長い処理を途中で消さない）。終了・中断の知らせ、カードの停止ボタン、
// ウィンドウを閉じる、手動リセットのいずれかで終わる。
//
// 同じウィンドウで複数の会話を動かしたとき（VS Code 版 Claude Code の複数タブ、Antigravity の複数エージェント、
// 別の AI の同時実行など）は、会話ごとに独立して作業中を管理する（2026-12-03 変更）。
//   ・ある会話が終わったら、その会話だけを作業中から外して完了の青で知らせる。ほかの会話の作業中（緑）は続ける。
//   ・作業中の会話が 1 つでも残っていれば、完了の青の間も、青を確認したあとも、緑の光の筋を回し続ける
//     （カードの光の筋は会話 1 つにつき 1 本。AiCardOrbitGlow.SessionCount）。
//   ・停止ボタンで通知なしに止められた会話は、フックからは「まだ動いている」と見分けられないため残る。
//     光の筋 1 本として見えるので、カードの停止ボタンで止められる。上限（MaxWorkingSessions）を超えたら古いものから外す。
//   ・ID で見分けられない完了・中断（空の ID、記録していない ID）は、その AI の作業中の会話が 1 つだけなら
//     その会話のものとみなして止める（開始と終了で ID が食い違っても取り残さない）。2 つ以上あるときは、
//     どの会話のことか分からないため、動いている会話の緑を消さない。
public sealed class AiActivityTracker
{
    // 1 つのウィンドウで同時に追う作業中の会話の上限。超えたら、最後に知らせが届いたのがいちばん古い会話から外す
    // （通知なしに止められた会話がたまり続けないようにする）。実ログでは Antigravity で 6 会話の同時実行がある。
    public const int MaxWorkingSessions = 8;

    private readonly Dictionary<string, WorkingSession> _workingSessions = new(StringComparer.OrdinalIgnoreCase);
    private bool _needsAttention;

    public AiActivityState State => _needsAttention
        ? AiActivityState.Done
        : _workingSessions.Count > 0 ? AiActivityState.Working : AiActivityState.Idle;

    // 作業中の会話が残っているか。完了の青の間も、残っていれば緑の光の筋を回し続け、確認後は緑の作業中に戻る。
    public bool HasWorkingSessions => _workingSessions.Count > 0;

    // 作業中の会話の数（カードの光の筋の本数）。
    public int WorkingSessionCount => _workingSessions.Count;

    // 作業中の会話を AI ごとにまとめた数（ツールチップ用）。早く指示を出した AI から並べる。
    public IReadOnlyList<(string Tool, int Count)> WorkingToolCounts => _workingSessions.Values
        .GroupBy(session => session.Tool, StringComparer.OrdinalIgnoreCase)
        .OrderBy(group => group.Min(session => session.StartedAt))
        .Select(group => (group.Key, group.Count()))
        .ToList();

    public string LastTool { get; private set; } = string.Empty;

    // 作業中の経過時間の数え始め。作業中の会話のうち、いちばん早く指示を出した会話の時刻（ほかの会話が終わっても
    // 時計が巻き戻らないように）。表示だけに使い、時間で状態を変えることはしない。
    // 各会話は、作業中になったとき、または利用者が同じ会話で新しい指示を送ったときに数え始める。
    // Antigravity はモデルを呼ぶたびに開始（PreInvocation）を送るため、それだけでは数え直さない。
    public DateTimeOffset? WorkingSince => _workingSessions.Count == 0
        ? null
        : _workingSessions.Values.Min(session => session.StartedAt);

    // まだ見ていない完了（青）の時刻。ツールチップに出し、カルテットハブを再起動しても完了を戻せるよう保存する。
    // 古さは時間で判断しない（時刻を見せて利用者が判断する）。
    public DateTimeOffset? CompletedAt { get; private set; }

    // 完了した会話にかかった時間（その会話が作業中になってから完了まで）。完了の青と一緒に、止まった時計として見せ続ける。
    public TimeSpan? CompletedDuration { get; private set; }

    // その会話を作業中として持っているか。
    public bool IsWorking(string tool, string sessionId) =>
        !string.IsNullOrEmpty(sessionId) && _workingSessions.ContainsKey($"{tool}:{sessionId}");

    // フォーカス表示中（そのウィンドウを見ている最中）に終わっても、終わったことに気づけるよう必ず光らせる。
    // now は出来事の時刻（フックは届いた時刻、記録からの読み取りは記録に書かれた時刻）。
    // 表示（状態か、作業中の会話の数）が変わったら true を返す。
    public bool Apply(AiHookEvent hookEvent, DateTimeOffset now)
    {
        var before = State;
        var beforeCount = _workingSessions.Count;
        var tool = hookEvent.Tool;
        var hasSessionId = !string.IsNullOrEmpty(hookEvent.SessionId);
        var key = hasSessionId ? $"{tool}:{hookEvent.SessionId}" : tool;
        switch (hookEvent.Kind)
        {
            case AiHookEventKind.Start:
                ApplyStart(tool, key, hasSessionId, IsPromptSubmit(hookEvent.EventName), now, keepNewerCompletion: hookEvent.IsFromRecords);
                break;
            case AiHookEventKind.Stop:
            {
                // 終わった会話だけを作業中から外す。ほかの会話の作業中（緑）は残す。
                List<WorkingSession> finished;
                if (hasSessionId && _workingSessions.Remove(key, out var session))
                {
                    finished = [session];
                }
                else
                {
                    // 記録から読み取った完了は ID が確実なので、ほかの会話の完了とはみなさない。
                    finished = hookEvent.IsFromRecords ? [] : RemoveUnidentifiedSession(tool);
                }

                if (hookEvent.IsFromRecords && _needsAttention && CompletedAt > now)
                {
                    // 遅れて読み取った完了より新しい完了を、すでに知らせている。その時刻とかかった時間を残す。
                    break;
                }

                // かかった時間は、終わった会話自身の分にする（数え始めを知らない完了では出さない）。
                var startedAt = finished.Count > 0 ? finished.Min(item => item.StartedAt) : (DateTimeOffset?)null;
                CompletedDuration = startedAt is { } since && now >= since ? now - since : null;
                _needsAttention = true;
                CompletedAt = now;
                break;
            }
            case AiHookEventKind.Interrupt:
                if (hasSessionId && _workingSessions.Remove(key))
                {
                    // その会話自身の中断・終了・入力待ち（idle_prompt）。光らせず、ほかの会話の作業中も消さない。
                }
                else if (hookEvent.IsFromRecords)
                {
                    // 記録から読み取った中断は ID が確実なので、持っていない会話の分では何も止めない。
                }
                else if (hasSessionId && IsSessionEnd(hookEvent.EventName))
                {
                    // 作業中として記録していないセッションの終了。VS Code 版 Codex は次の会話用に空の予備スレッドを先に作り、
                    // 使わなければ後で終了する。その SessionEnd で、同じウィンドウで動いている別スレッドの作業中まで消さない。
                    // 開始が SessionId なしで届いていた場合（キーがツール名だけ）は、同じセッションとみなして止める。
                    _workingSessions.Remove(tool);
                }
                else
                {
                    RemoveUnidentifiedSession(tool);
                }

                break;
            default:
                return false;
        }

        LastTool = tool;
        return before != State || beforeCount != _workingSessions.Count;
    }

    private void ApplyStart(string tool, string key, bool hasSessionId, bool isPromptSubmit, DateTimeOffset now, bool keepNewerCompletion)
    {
        if (hasSessionId)
        {
            // ID の無い開始で記録していた同じ AI の作業中（キーがツール名だけ）は、どの会話のものか見分けられないため、
            // ID の付いたこの会話へ置き換える。
            _workingSessions.Remove(tool);
        }
        else
        {
            // ID の無い開始は会話を見分けられないため、同じ AI の作業中をこの 1 つにまとめる。
            RemoveSessionsForTool(tool, exceptKey: key);
        }

        var isNewSession = !_workingSessions.TryGetValue(key, out var session);
        if (session is null)
        {
            session = new WorkingSession(tool, now);
            _workingSessions[key] = session;
        }
        else if (isPromptSubmit)
        {
            session.StartedAt = now;
        }

        session.LastSeenAt = now;
        TrimToCapacity(key);

        // 新しい指示（同じ会話での次の指示、または新しい会話の始まり）＝そのウィンドウを見ている。前の完了の光は役目を終えている。
        // 動いている会話の途中の開始（Antigravity のモデル呼び出しごとの PreInvocation）では、ほかの会話の完了の青を消さない。
        // 記録からの読み取りは遅れて届くため、その開始よりあとに付いた（ほかの会話の）完了の青は残す。
        if ((isNewSession || isPromptSubmit) && !(keepNewerCompletion && CompletedAt > now))
        {
            _needsAttention = false;
            CompletedAt = null;
            CompletedDuration = null;
        }
    }

    // ID で見分けられない完了・中断。その AI の作業中の会話が 1 つだけなら、その会話のものとみなして止める
    // （開始と終了で ID が食い違う・空で届く場合でも取り残さない。ID の無い開始で記録した分もここで止まる）。
    // 2 つ以上あるときはどの会話のことか分からないため、動いている会話の緑を消さない。
    private List<WorkingSession> RemoveUnidentifiedSession(string tool)
    {
        var keys = KeysForTool(tool);
        if (keys.Count != 1)
        {
            return [];
        }

        return _workingSessions.Remove(keys[0], out var session) ? [session] : [];
    }

    private void RemoveSessionsForTool(string tool, string? exceptKey = null)
    {
        foreach (var existingKey in KeysForTool(tool))
        {
            if (exceptKey is null || !string.Equals(existingKey, exceptKey, StringComparison.OrdinalIgnoreCase))
            {
                _workingSessions.Remove(existingKey);
            }
        }
    }

    private List<string> KeysForTool(string tool)
    {
        if (string.IsNullOrEmpty(tool))
        {
            return [];
        }

        var prefix = tool + ":";
        return _workingSessions.Keys
            .Where(existingKey => string.Equals(existingKey, tool, StringComparison.OrdinalIgnoreCase)
                || existingKey.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    // 通知なしに止められた会話がたまり続けないよう、上限を超えたら最後に知らせが届いたのがいちばん古い会話から外す。
    private void TrimToCapacity(string keepKey)
    {
        while (_workingSessions.Count > MaxWorkingSessions)
        {
            var stalest = _workingSessions
                .Where(pair => !string.Equals(pair.Key, keepKey, StringComparison.OrdinalIgnoreCase))
                .MinBy(pair => pair.Value.LastSeenAt);
            if (stalest.Key is null)
            {
                return;
            }

            _workingSessions.Remove(stalest.Key);
        }
    }

    private static bool IsPromptSubmit(string eventName) =>
        eventName.Trim().ToLowerInvariant() is "userpromptsubmit" or "userpromptsubmitted";

    private static bool IsSessionEnd(string eventName) =>
        eventName.Trim().Equals("sessionend", StringComparison.OrdinalIgnoreCase);

    // パネルでフォーカス表示を切り替えた（1 面フォーカスにした／4 面表示へ戻した）ので完了の光を消す。
    // 作業中の会話が残っていれば作業中へ戻る。
    public bool Acknowledge()
    {
        if (!_needsAttention)
        {
            return false;
        }

        _needsAttention = false;
        CompletedAt = null;
        CompletedDuration = null;
        return true;
    }

    // カルテットハブの再起動前に保存しておいた、まだ見ていない完了を戻す。
    // 何も表示していないときだけ戻す（再起動後に届いた知らせを優先する）。
    public bool RestoreCompletion(string tool, DateTimeOffset completedAt, TimeSpan? duration = null)
    {
        if (State != AiActivityState.Idle || string.IsNullOrWhiteSpace(tool))
        {
            return false;
        }

        _needsAttention = true;
        CompletedAt = completedAt;
        CompletedDuration = duration is { } value && value >= TimeSpan.Zero ? value : null;
        LastTool = tool;
        return true;
    }

    // 利用者がカードの停止ボタンで作業中の表示を止めた。停止ボタンや Esc で中断しても
    // 終了の知らせを送らないツール（Copilot、VS Code 版の Claude Code、Antigravity の一部）があるため。
    // 作業中の会話があるときだけ働き（完了の青の間も、まだ回っている緑の光の筋を止められる）、完了の青は消さない。
    // 次の指示（開始）でまた作業中になる。AI の処理そのものは止めない。
    public bool StopWorking()
    {
        if (_workingSessions.Count == 0)
        {
            return false;
        }

        _workingSessions.Clear();
        return true;
    }

    public bool Reset()
    {
        var before = State;
        _workingSessions.Clear();
        _needsAttention = false;
        CompletedAt = null;
        CompletedDuration = null;
        return before != State;
    }

    private sealed class WorkingSession(string tool, DateTimeOffset startedAt)
    {
        public string Tool { get; } = tool;

        // その会話が作業中になった（または同じ会話で新しい指示を受けた）時刻。
        public DateTimeOffset StartedAt { get; set; } = startedAt;

        // その会話から最後に開始の知らせが届いた時刻。上限を超えたときに外す順番に使う。
        public DateTimeOffset LastSeenAt { get; set; } = startedAt;
    }
}

// 作業中の経過時間と、完了したタスクにかかった時間の表示。カードの小さな枠に収まる時計の書き方（0:42、12:05、1:02:33）にする。
public static class AiWorkingElapsed
{
    public static string Format(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.Zero)
        {
            elapsed = TimeSpan.Zero;
        }

        var hours = (long)elapsed.TotalHours;
        return hours > 0
            ? $"{hours}:{elapsed.Minutes:00}:{elapsed.Seconds:00}"
            : $"{elapsed.Minutes}:{elapsed.Seconds:00}";
    }
}

public static class AiActivitySlotMatcher
{
    // cwd がスロットのワークスペースと同じか、その配下なら対象。最も深く一致したスロットだけを選ぶ。
    public static IReadOnlyList<T> FindTargets<T>(IEnumerable<T> items, Func<T, IEnumerable<string>> getPaths, string cwd)
    {
        var normalizedCwd = NormalizeLocalPath(cwd);
        if (normalizedCwd.Length == 0)
        {
            return [];
        }

        var best = new List<T>();
        var bestLength = 0;
        foreach (var item in items)
        {
            var length = getPaths(item)
                .Select(NormalizeLocalPath)
                .Where(path => path.Length > 0 && IsSameOrUnder(normalizedCwd, path))
                .Select(path => path.Length)
                .DefaultIfEmpty(0)
                .Max();
            if (length == 0 || length < bestLength)
            {
                continue;
            }

            if (length > bestLength)
            {
                best.Clear();
                bestLength = length;
            }

            best.Add(item);
        }

        return best;
    }

    public static string NormalizeLocalPath(string? path)
    {
        var value = (path ?? string.Empty).Trim().Trim('"').Replace('/', '\\');
        if (value.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            value = value[4..];
        }

        // 「/c/git_home/...」（Git Bash 形式）は C:\git_home\... と同じ場所。
        if (value.Length >= 3 && value[0] == '\\' && char.IsLetter(value[1]) && value[2] == '\\')
        {
            value = $"{value[1]}:{value[2..]}";
        }

        if (value.Length < 3 || !System.IO.Path.IsPathFullyQualified(value))
        {
            return string.Empty;
        }

        try
        {
            value = System.IO.Path.GetFullPath(value);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return string.Empty;
        }

        var root = System.IO.Path.GetPathRoot(value) ?? string.Empty;
        return value.Length > root.Length ? value.TrimEnd('\\') : value;
    }

    // どちらかがもう一方と同じか、その配下なら同じワークスペースとみなす。
    public static bool IsSameWorkspace(string? first, string? second)
    {
        var a = NormalizeLocalPath(first);
        var b = NormalizeLocalPath(second);
        return a.Length > 0 && b.Length > 0 && (IsSameOrUnder(a, b) || IsSameOrUnder(b, a));
    }

    private static bool IsSameOrUnder(string cwd, string root)
    {
        if (string.Equals(cwd, root, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var prefix = root.EndsWith('\\') ? root : root + "\\";
        return cwd.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}
