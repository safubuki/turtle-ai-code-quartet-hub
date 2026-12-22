using System.Collections.Concurrent;
using System.IO;

namespace TurtleAIQuartetHub.Panel.Services;

/// <summary>見張る相手 1 つ。スロットで開いているワークスペースと、VS Code がその会話を保存するフォルダ。</summary>
public sealed record CopilotWatchTarget(string WorkspacePath, IReadOnlyList<string> StorageDirectories);

/// <summary>記録から読み取った開始・完了・中断。At は記録に書かれた実際の時刻（読み取った時刻ではない）。</summary>
public sealed record CopilotWatchSignal(AiHookEvent Event, DateTimeOffset At);

// VS Code の GitHub Copilot でフックが使えない環境のための、つなぎの機能（既定はオフ）。
// 基本はフックで知らせる。フックの知らせが届いた会話は、この機能の対象から外す（二重に知らせない）。
//
// 読む記録は 2 系統（VS Code の版と、チャットで選んだ実行環境によって変わる）。
//   ① ローカル: workspaceStorage/<ハッシュ>/
//      ・GitHub.copilot-chat/transcripts/<会話 ID>.jsonl … モデルを呼ぶたびに追記される。開始は早く分かるが、終わりは書かれない。
//      ・chatSessions/<会話 ID>.jsonl … VS Code 本体の保存。完了・中断・失敗とその時刻が正確に残るが、書かれるのは約 60 秒ごと。
//      開始は早いほうで知らせ、終わりは必ず後者の記録で決める。「しばらく動きがない」では終わりとみなさない（長いビルドで消さない）。
//   ② Copilot（Agent Host）: ~/.copilot/session-state/<会話 ID>/events.jsonl … 開始・完了・中断がすぐ書かれる。
//      ターミナルの Copilot CLI も同じ場所を使うが、CLI はフックが使えるため、VS Code が始めた会話だけを見る。
//
// 以前の推定（2026-05 に撤去）でずれた原因への対策:
//   ・古い記録: 見張り始めた時点の末尾から、増えた分だけを読む。さらに、見張り始める前の時刻の出来事は使わない。
//   ・複数の会話: ファイル名が会話 ID なので、会話ごとに別々に開始・終了を決める。
//   ・複数のウィンドウ: 保存先のフォルダはワークスペースごとに分かれるため、別のスロットの会話と混ざらない。
//   ・サブエージェント: ①は親の会話に書かれ、親の応答が終わるまで完了にならない。②は印が付くため、開始・終了の判定に使わない。
public sealed class CopilotActivityWatcher
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    // 開始が chatSessions で裏付けられないまま、記録の動きも止まったときに片付けるまでの時間（VS Code の保存 2 回分と余裕）。
    internal static readonly TimeSpan UnconfirmedTimeout = TimeSpan.FromSeconds(150);

    // Agent Host の最後の返答のあと、続きが始まらないことを確かめる時間（実測では続くときは 1 ミリ秒以内に始まる）。
    internal static readonly TimeSpan SettleDelay = TimeSpan.FromSeconds(1.5);

    // 見張り始める直前に送った指示を、最初の保存で拾うための幅（保存の間隔と余裕）。
    internal static readonly TimeSpan PendingGrace = TimeSpan.FromSeconds(90);

    // 2 つの記録の時刻のずれとして許す幅。
    private static readonly TimeSpan ClockTolerance = TimeSpan.FromSeconds(2);

    // スロットの情報が一時的に読めないだけで、見張りをやめないための猶予。
    private static readonly TimeSpan TargetGrace = TimeSpan.FromSeconds(15);

    private const string ToolName = "copilot";

    private readonly object _gate = new();
    private readonly string _sessionStateDirectory;
    private readonly ConcurrentDictionary<string, byte> _hookedSessions;
    private readonly Dictionary<string, LocalWorkspace> _localWorkspaces = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TargetState> _targets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AgentHostSession> _agentHostSessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _reportedErrors = new(StringComparer.Ordinal);
    private bool _agentHostScanned;
    private DateTimeOffset? _lastPollAt;

    /// <param name="copilotHome">Copilot の設定フォルダ（既定は ~/.copilot）。</param>
    /// <param name="hookedSessions">フックの知らせが届いた会話の ID。呼び出し側が足していく。</param>
    public CopilotActivityWatcher(string copilotHome, ConcurrentDictionary<string, byte> hookedSessions)
    {
        _sessionStateDirectory = Path.Combine(copilotHome, "session-state");
        _hookedSessions = hookedSessions;
    }

    public static string ResolveCopilotHome()
    {
        var configured = Environment.GetEnvironmentVariable("COPILOT_HOME")?.Trim().Trim('"');
        return string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".copilot")
            : configured;
    }

    /// <summary>増えた記録を読み、起きたことを古い順に返す。ファイルを読むため、画面のスレッドでは呼ばない。</summary>
    public IReadOnlyList<CopilotWatchSignal> Poll(IReadOnlyList<CopilotWatchTarget> targets, DateTimeOffset now)
    {
        lock (_gate)
        {
            // PC のスリープなどで間が空いたときは、止まっていた時間を「動きがない時間」に数えない。
            var paused = _lastPollAt is { } last && now - last > TimeSpan.FromSeconds(30) ? now - last : TimeSpan.Zero;
            _lastPollAt = now;

            var signals = new List<CopilotWatchSignal>();
            UpdateTargets(targets, now, signals);
            foreach (var workspace in _localWorkspaces.Values)
            {
                Guard($"local:{workspace.StorageDirectory}", () => workspace.Poll(now, paused, signals));
            }

            Guard("agent-host", () => PollAgentHost(now, signals));
            return SelectSignals(signals);
        }
    }

    /// <summary>見張りをやめる。作業中として知らせたままの会話を片付ける中断を返す。</summary>
    public IReadOnlyList<CopilotWatchSignal> Stop(DateTimeOffset now)
    {
        lock (_gate)
        {
            var signals = new List<CopilotWatchSignal>();
            foreach (var workspace in _localWorkspaces.Values)
            {
                workspace.Close(now, signals);
            }

            foreach (var session in _agentHostSessions.Values)
            {
                session.Close(now, signals);
            }

            _localWorkspaces.Clear();
            _agentHostSessions.Clear();
            _targets.Clear();
            _agentHostScanned = false;
            _lastPollAt = null;
            return SelectSignals(signals);
        }
    }

    // フックの知らせが届く会話を除き、起きた順に並べる（同じ回に複数の会話の開始と完了が見つかっても、フックと同じ順で適用する）。
    private List<CopilotWatchSignal> SelectSignals(List<CopilotWatchSignal> signals)
    {
        return signals
            .Where(signal => !_hookedSessions.ContainsKey(signal.Event.SessionId))
            .OrderBy(signal => signal.At)
            .ToList();
    }

    private void UpdateTargets(IReadOnlyList<CopilotWatchTarget> targets, DateTimeOffset now, List<CopilotWatchSignal> signals)
    {
        foreach (var target in targets)
        {
            if (_targets.TryGetValue(target.WorkspacePath, out var state))
            {
                state.LastWantedAt = now;
            }
            else
            {
                _targets[target.WorkspacePath] = new TargetState(now);
            }

            foreach (var directory in target.StorageDirectories)
            {
                if (_localWorkspaces.TryGetValue(directory, out var workspace))
                {
                    workspace.LastWantedAt = now;
                }
                else
                {
                    _localWorkspaces[directory] = new LocalWorkspace(directory, target.WorkspacePath, now);
                }
            }
        }

        foreach (var path in _targets.Where(pair => now - pair.Value.LastWantedAt > TargetGrace).Select(pair => pair.Key).ToList())
        {
            _targets.Remove(path);
        }

        foreach (var workspace in _localWorkspaces.Values.Where(item => now - item.LastWantedAt > TargetGrace).ToList())
        {
            workspace.Close(now, signals);
            _localWorkspaces.Remove(workspace.StorageDirectory);
        }
    }

    private void PollAgentHost(DateTimeOffset now, List<CopilotWatchSignal> signals)
    {
        if (!Directory.Exists(_sessionStateDirectory))
        {
            _agentHostScanned = true;
            return;
        }

        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var directory in Directory.EnumerateDirectories(_sessionStateDirectory))
        {
            var id = Path.GetFileName(directory);
            existing.Add(id);
            if (!_agentHostSessions.TryGetValue(id, out var session))
            {
                session = new AgentHostSession(id, directory, existedBefore: !_agentHostScanned);
                _agentHostSessions[id] = session;
            }

            if (!session.TryDescribe())
            {
                continue;
            }

            var target = AiActivitySlotMatcher.FindTargets(_targets, pair => [pair.Key], session.Cwd).FirstOrDefault();
            if (target.Value is null)
            {
                session.Close(now, signals);
                continue;
            }

            Guard($"agent-host:{id}", () => session.Poll(now, target.Value.Since, signals));
        }

        foreach (var (id, session) in _agentHostSessions.Where(pair => !existing.Contains(pair.Key)).ToList())
        {
            session.Close(now, signals);
            _agentHostSessions.Remove(id);
        }

        _agentHostScanned = true;
    }

    // 読めない記録が 1 つあっても、ほかの会話の見張りは続ける。同じ失敗は 1 度だけ記録する。
    private void Guard(string source, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            if (_reportedErrors.Add($"{source}:{ex.GetType().Name}"))
            {
                DiagnosticLog.Write(LogLevel.Warn, $"Copilot watch could not read a record ({source}): {ex.Message}");
            }
        }
    }

    private static CopilotWatchSignal Start(string cwd, string id, DateTimeOffset at, bool isPrompt) => new(
        new AiHookEvent(ToolName, isPrompt ? "userPromptSubmitted" : "turnStarted", AiHookEventKind.Start, cwd, id) { IsFromRecords = true }, at);

    private static CopilotWatchSignal Finish(string cwd, string id, DateTimeOffset at, string detail) => new(
        new AiHookEvent(ToolName, "agentStop", AiHookEventKind.Stop, cwd, id, detail) { IsFromRecords = true }, at);

    private static CopilotWatchSignal Interrupt(string cwd, string id, DateTimeOffset at, string detail) => new(
        new AiHookEvent(ToolName, "interrupt", AiHookEventKind.Interrupt, cwd, id, detail) { IsFromRecords = true }, at);

    private sealed class TargetState(DateTimeOffset since)
    {
        public DateTimeOffset Since { get; } = since;

        public DateTimeOffset LastWantedAt { get; set; } = since;
    }

    // ① ローカルの会話。ワークスペース 1 つ分の保存先。
    private sealed class LocalWorkspace(string storageDirectory, string workspacePath, DateTimeOffset since)
    {
        private readonly Dictionary<string, LocalSession> _sessions = new(StringComparer.OrdinalIgnoreCase);
        private readonly string _chatDirectory = Path.Combine(storageDirectory, "chatSessions");
        private readonly string _transcriptDirectory = Path.Combine(storageDirectory, "GitHub.copilot-chat", "transcripts");
        private readonly DateTimeOffset _since = since;
        private bool _scanned;

        public string StorageDirectory { get; } = storageDirectory;

        public DateTimeOffset LastWantedAt { get; set; } = since;

        public void Poll(DateTimeOffset now, TimeSpan paused, List<CopilotWatchSignal> signals)
        {
            // 終わりの記録（chatSessions）を先に読む。前の応答の完了と次の指示の開始が同じ回に見つかっても、順番どおりに扱える。
            var chats = Enumerate(_chatDirectory);
            var transcripts = Enumerate(_transcriptDirectory);
            foreach (var (id, file) in chats)
            {
                GetSession(id).ReadChat(file, _scanned, now, signals);
            }

            foreach (var (id, file) in transcripts)
            {
                GetSession(id).ReadTranscript(file, _scanned, now, signals);
            }

            foreach (var session in _sessions.Values)
            {
                session.Tick(chats.ContainsKey(session.Id), now, paused, signals);
            }

            _scanned = true;
        }

        public void Close(DateTimeOffset now, List<CopilotWatchSignal> signals)
        {
            foreach (var session in _sessions.Values)
            {
                session.Close(now, "watch_ended", signals);
            }
        }

        private LocalSession GetSession(string id)
        {
            if (!_sessions.TryGetValue(id, out var session))
            {
                session = new LocalSession(id, workspacePath, _since);
                _sessions[id] = session;
            }

            return session;
        }

        private static Dictionary<string, FileInfo> Enumerate(string directory)
        {
            var root = new DirectoryInfo(directory);
            var files = new Dictionary<string, FileInfo>(StringComparer.OrdinalIgnoreCase);
            if (root.Exists)
            {
                foreach (var file in root.EnumerateFiles("*.jsonl"))
                {
                    files[Path.GetFileNameWithoutExtension(file.Name)] = file;
                }
            }

            return files;
        }
    }

    // ローカルの会話 1 つ。時刻の前後だけで開始と終わりを決める（記録が届く順番や遅れに左右されない）。
    private sealed class LocalSession(string id, string cwd, DateTimeOffset since)
    {
        private JsonLinesTail? _chat;
        private JsonLinesTail? _transcript;

        // いちばん新しい応答が終わった時刻。まだ知らないうちは見張り始めた時刻で、それより前の出来事は古い記録として使わない。
        private DateTimeOffset _finishedAt = since;
        private bool _hasFinished;

        private bool _isWorking;
        private DateTimeOffset _startedAt;

        // chatSessions でも応答中だと分かったか。
        private bool _isConfirmed;

        // transcripts に書かれた、いちばん新しい出来事の時刻と、最後に動きを見つけた時刻。
        private DateTimeOffset _lastActivityAt;
        private DateTimeOffset _lastSeenAt;

        public string Id { get; } = id;

        // 終わったあとに transcripts へ書かれる後始末を、次の指示と取り違えない境目。
        private DateTimeOffset ActivityFloor => _hasFinished ? _finishedAt + ClockTolerance : _finishedAt;

        public void ReadChat(FileInfo file, bool isNewFile, DateTimeOffset now, List<CopilotWatchSignal> signals)
        {
            _chat ??= new JsonLinesTail(file.FullName, isNewFile ? 0 : file.Length);
            var lines = _chat.Read(file.Length, restartWhenRewritten: false, out var rewritten);
            if (lines.Count == 0 && !rewritten)
            {
                return;
            }

            var updates = new List<CopilotChatSessionLog.RequestUpdate>();
            var hasProgress = rewritten;
            foreach (var line in lines)
            {
                hasProgress |= CopilotChatSessionLog.ParseLine(line, updates);
            }

            // まとめ直された記録の「応答待ち」は、いつの指示か分からない（古いまま残ったものもある）。終わりだけを使う。
            if (rewritten
                && CopilotChatSessionLog.FindLastState(file.FullName) is { } last
                && last.State is not (CopilotChatSessionLog.Pending or CopilotChatSessionLog.NeedsInput))
            {
                updates.Add(last);
            }

            foreach (var update in updates)
            {
                if (update.State is CopilotChatSessionLog.Pending or CopilotChatSessionLog.NeedsInput)
                {
                    ApplyPending(update.RequestedAt, now, signals);
                }
                else if (update.State is CopilotChatSessionLog.Complete or CopilotChatSessionLog.Cancelled or CopilotChatSessionLog.Failed)
                {
                    ApplyFinished(update, now, signals);
                }
            }

            if (_isWorking && hasProgress)
            {
                _isConfirmed = true;
                _lastSeenAt = now;
            }

            // 完了を保存したときには、もう次の指示が動いていた（transcripts のほうが早い）。
            if (!_isWorking && _lastActivityAt > ActivityFloor)
            {
                Begin(_lastActivityAt, isConfirmed: false, now, signals);
            }
        }

        public void ReadTranscript(FileInfo file, bool isNewFile, DateTimeOffset now, List<CopilotWatchSignal> signals)
        {
            _transcript ??= new JsonLinesTail(file.FullName, isNewFile ? 0 : file.Length);
            DateTimeOffset? start = null;
            foreach (var line in _transcript.Read(file.Length, restartWhenRewritten: true, out _))
            {
                // 前の応答の最後の数行は、次の指示のときにまとめて書かれる。時刻で古いものを除く。
                if (!CopilotEventLog.TryParse(line.Span, out var entry) || entry.At <= ActivityFloor)
                {
                    continue;
                }

                _lastActivityAt = entry.At > _lastActivityAt ? entry.At : _lastActivityAt;
                _lastSeenAt = now;
                start = entry.Type switch
                {
                    "user.message" => entry.At,
                    "session.start" or "assistant.turn_start" => start ?? entry.At,
                    _ => start
                };
            }

            // 作業中の user.message はサブエージェントへの指示のこともあるため、数え直さない（次の指示は chatSessions で分かる）。
            if (!_isWorking && start is { } startedAt)
            {
                Begin(startedAt, isConfirmed: false, now, signals);
            }
        }

        public void Tick(bool hasChatFile, DateTimeOffset now, TimeSpan paused, List<CopilotWatchSignal> signals)
        {
            if (!_isWorking)
            {
                return;
            }

            _lastSeenAt += paused;
            if (_chat is not null && !hasChatFile)
            {
                Close(now, "session_deleted", signals);
            }
            else if (!_isConfirmed && now - _lastSeenAt > UnconfirmedTimeout)
            {
                Close(now, "unconfirmed", signals);
            }
        }

        public void Close(DateTimeOffset now, string reason, List<CopilotWatchSignal> signals)
        {
            if (!_isWorking)
            {
                return;
            }

            _isWorking = false;
            _finishedAt = _lastActivityAt > _finishedAt ? _lastActivityAt : _finishedAt;
            signals.Add(Interrupt(cwd, Id, now, reason));
        }

        private void ApplyPending(DateTimeOffset? requestedAt, DateTimeOffset now, List<CopilotWatchSignal> signals)
        {
            // 見張る前に送られ、まだ終わりを見ていない指示は、直前の 1 分ほどまでさかのぼって拾う。
            var floor = _finishedAt - (_hasFinished ? ClockTolerance : PendingGrace);
            if (requestedAt <= floor)
            {
                return;
            }

            if (!_isWorking)
            {
                Begin(requestedAt ?? now, isConfirmed: true, now, signals);
            }
            else if (requestedAt is { } at && at > _startedAt + ClockTolerance)
            {
                // 同じ会話での次の指示。時計を数え直す。
                Begin(at, isConfirmed: true, now, signals);
            }
        }

        private void ApplyFinished(CopilotChatSessionLog.RequestUpdate update, DateTimeOffset now, List<CopilotWatchSignal> signals)
        {
            var finishedAt = update.CompletedAt ?? update.RequestedAt ?? now;
            if (finishedAt <= _finishedAt)
            {
                return;
            }

            // 保存の合間に始まって終わった応答。かかった時間を正しく出せるよう、開始を先に知らせる。
            var isCancelled = update.State == CopilotChatSessionLog.Cancelled;
            if (!isCancelled
                && update.RequestedAt is { } requestedAt
                && requestedAt <= finishedAt
                && (!_isWorking || requestedAt > _startedAt + ClockTolerance))
            {
                Begin(requestedAt, isConfirmed: true, now, signals);
            }

            var wasWorking = _isWorking;
            _isWorking = false;
            _finishedAt = finishedAt;
            _hasFinished = true;
            if (!isCancelled)
            {
                signals.Add(Finish(cwd, Id, finishedAt, update.State == CopilotChatSessionLog.Failed ? "failed" : "complete"));
            }
            else if (wasWorking)
            {
                signals.Add(Interrupt(cwd, Id, finishedAt, "cancelled"));
            }
        }

        private void Begin(DateTimeOffset at, bool isConfirmed, DateTimeOffset now, List<CopilotWatchSignal> signals)
        {
            _isWorking = true;
            _isConfirmed = isConfirmed;
            _startedAt = at;
            _lastSeenAt = now;
            signals.Add(Start(cwd, Id, at, isPrompt: true));
        }
    }

    // ② Agent Host（Copilot SDK）の会話 1 つ。
    private sealed class AgentHostSession(string id, string directory, bool existedBefore)
    {
        // 作られた直後は説明書きがまだ無いことがある。見つからないままの古いフォルダは調べ続けない。
        private const int MaxDescribeAttempts = 60;

        private readonly string _eventsPath = Path.Combine(directory, "events.jsonl");
        private readonly int _maxDescribeAttempts = existedBefore ? 1 : MaxDescribeAttempts;
        private int _describeAttempts;
        private bool _isDescribed;
        private bool _isVsCode;
        private JsonLinesTail? _events;
        private bool _wasWatched = existedBefore;
        private DateTimeOffset _lastEventAt;
        private bool _isWorking;
        private bool _isInTurn;
        private bool _requestedTools;

        // 最後の返答が終わった時刻。続きが始まらなければ、応答の完了とする。
        private DateTimeOffset? _settlingAt;

        public string Cwd { get; private set; } = string.Empty;

        /// <returns>VS Code が始めた会話だと分かっているか。</returns>
        public bool TryDescribe()
        {
            if (_isDescribed || _describeAttempts >= _maxDescribeAttempts)
            {
                return _isVsCode;
            }

            _describeAttempts++;
            if (CopilotWorkspaceDescription.TryRead(Path.Combine(directory, "workspace.yaml")) is { } description)
            {
                _isDescribed = true;
                _isVsCode = description.ClientName.StartsWith("vscode", StringComparison.OrdinalIgnoreCase);
                Cwd = description.Cwd;
            }

            return _isVsCode;
        }

        public void Poll(DateTimeOffset now, DateTimeOffset since, List<CopilotWatchSignal> signals)
        {
            var file = new FileInfo(_eventsPath);
            if (file.Exists)
            {
                if (_events is null)
                {
                    _events = new JsonLinesTail(_eventsPath, _wasWatched ? file.Length : 0);
                    _wasWatched = true;
                    _lastEventAt = since > _lastEventAt ? since : _lastEventAt;
                }

                foreach (var line in _events.Read(file.Length, restartWhenRewritten: true, out _))
                {
                    if (CopilotEventLog.TryParse(line.Span, out var entry) && entry.At >= _lastEventAt && !entry.IsSubagent)
                    {
                        _lastEventAt = entry.At;
                        Apply(entry, signals);
                    }
                }
            }

            if (_isWorking && _settlingAt is { } settlingAt && now - settlingAt >= SettleDelay)
            {
                Complete(settlingAt, signals);
            }
        }

        public void Close(DateTimeOffset now, List<CopilotWatchSignal> signals)
        {
            _events = null;
            EndWithoutCompletion(now, "watch_ended", signals);
        }

        private void Apply(CopilotEventLog.Entry entry, List<CopilotWatchSignal> signals)
        {
            switch (entry.Type)
            {
                case "user.message":
                    if (_settlingAt is { } settledAt)
                    {
                        Complete(settledAt, signals);
                    }

                    // 応答の途中に送った追加の指示では数え直さない。
                    if (!_isWorking || !_isInTurn)
                    {
                        Begin(entry.At, isPrompt: true, signals);
                    }

                    break;
                case "assistant.turn_start":
                    _settlingAt = null;
                    _isInTurn = true;
                    _requestedTools = false;
                    if (!_isWorking)
                    {
                        Begin(entry.At, isPrompt: false, signals);
                    }

                    break;
                case "assistant.message":
                    _requestedTools |= entry.RequestsTools;
                    break;
                case "tool.execution_start":
                    _requestedTools = true;
                    break;
                case "assistant.turn_end":
                    // ツールを使った回のあとは、結果を読む次の回が必ず続く。使わなかった回が最後の返答。
                    _isInTurn = false;
                    _settlingAt = _isWorking && !_requestedTools ? entry.At : null;
                    break;
                case "abort":
                    EndWithoutCompletion(entry.At, "abort", signals);
                    break;
                case "session.start" or "session.resume" or "session.shutdown":
                    if (_settlingAt is { } completedAt)
                    {
                        Complete(completedAt, signals);
                    }

                    EndWithoutCompletion(entry.At, entry.Type, signals);
                    break;
            }
        }

        private void Begin(DateTimeOffset at, bool isPrompt, List<CopilotWatchSignal> signals)
        {
            _isWorking = true;
            _settlingAt = null;
            signals.Add(Start(Cwd, id, at, isPrompt));
        }

        private void Complete(DateTimeOffset at, List<CopilotWatchSignal> signals)
        {
            _settlingAt = null;
            _isInTurn = false;
            if (_isWorking)
            {
                _isWorking = false;
                signals.Add(Finish(Cwd, id, at, "complete"));
            }
        }

        private void EndWithoutCompletion(DateTimeOffset at, string reason, List<CopilotWatchSignal> signals)
        {
            _settlingAt = null;
            _isInTurn = false;
            if (_isWorking)
            {
                _isWorking = false;
                signals.Add(Interrupt(Cwd, id, at, reason));
            }
        }
    }
}
