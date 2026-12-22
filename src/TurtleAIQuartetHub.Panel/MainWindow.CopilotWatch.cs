using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Threading;
using TurtleAIQuartetHub.Panel.Models;
using TurtleAIQuartetHub.Panel.Services;

namespace TurtleAIQuartetHub.Panel;

// VS Code の GitHub Copilot でフックが使えない環境のための、つなぎの表示（歯車設定「AI の作業通知」。既定はオフ）。
// オンのときだけ、VS Code と Copilot が残す会話の記録を 2 秒ごとに見て（CopilotActivityWatcher）、フックと同じ
// 作業中・完了を表示する。フックの知らせが届いた会話には使わない（フックが基本）。
public partial class MainWindow
{
    // フックの知らせが届いた Copilot の会話。監視の側では知らせない。
    private readonly ConcurrentDictionary<string, byte> _hookedCopilotSessions = new(StringComparer.OrdinalIgnoreCase);
    private DispatcherTimer? _copilotWatchTimer;
    private CopilotActivityWatcher? _copilotWatcher;
    private bool _isPollingCopilotWatch;
    private int _copilotWatchedSlotCount;
    private string _copilotWatchLastDetection = string.Empty;

    // 設定に合わせて監視を始める・やめる。
    private void ApplyCopilotWatchSetting()
    {
        if (_statusStore.Config.WatchCopilotWithoutHooks == _copilotWatcher is not null)
        {
            return;
        }

        if (_copilotWatcher is { } watcher)
        {
            _copilotWatchTimer?.Stop();
            _copilotWatcher = null;
            DiagnosticLog.Write(LogLevel.Info, "Copilot watch: stopped.");

            // 読み取りの途中なら、その結果を適用したあとに片付ける（CopilotWatchTimer_Tick）。
            if (!_isPollingCopilotWatch)
            {
                ApplyCopilotWatchSignals(watcher.Stop(DateTimeOffset.UtcNow));
            }

            return;
        }

        _copilotWatchedSlotCount = 0;
        _copilotWatchLastDetection = string.Empty;
        _copilotWatcher = new CopilotActivityWatcher(CopilotActivityWatcher.ResolveCopilotHome(), _hookedCopilotSessions);
        if (_copilotWatchTimer is null)
        {
            _copilotWatchTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = CopilotActivityWatcher.PollInterval };
            _copilotWatchTimer.Tick += CopilotWatchTimer_Tick;
        }

        _copilotWatchTimer.Start();
        DiagnosticLog.Write(LogLevel.Info, "Copilot watch: started.");
    }

    private async void CopilotWatchTimer_Tick(object? sender, EventArgs e)
    {
        if (_copilotWatcher is not { } watcher || _isPollingCopilotWatch)
        {
            return;
        }

        _isPollingCopilotWatch = true;
        try
        {
            var config = _statusStore.Config;
            var slots = _statusStore.Slots
                .Where(slot => slot.WindowHandle != IntPtr.Zero && slot.IsVsCodeApplication)
                .Select(slot => (slot.RuntimeSlotName, Paths: GetAiActivityMatchPaths(slot).ToList()))
                .ToList();
            var (signals, watchedSlots) = await Task.Run(() =>
            {
                var targets = new List<CopilotWatchTarget>();
                var watched = 0;
                foreach (var (slotName, paths) in slots)
                {
                    var slotTargets = paths
                        .Select(path => new CopilotWatchTarget(path, VscodeWorkspaceState.FindStorageDirectories(slotName, path, config)))
                        .ToList();
                    targets.AddRange(slotTargets);
                    watched += slotTargets.Any(target => target.StorageDirectories.Count > 0) ? 1 : 0;
                }

                return (watcher.Poll(targets, DateTimeOffset.UtcNow), watched);
            });

            _copilotWatchedSlotCount = watchedSlots;
            ApplyCopilotWatchSignals(signals);
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write(ex);
        }
        finally
        {
            _isPollingCopilotWatch = false;
        }

        // 読み取っている間にオフにされた。
        if (!ReferenceEquals(watcher, _copilotWatcher))
        {
            ApplyCopilotWatchSignals(watcher.Stop(DateTimeOffset.UtcNow));
        }

        if (SettingsOverlay.Visibility == Visibility.Visible)
        {
            RefreshCopilotWatchStatus();
        }
    }

    private void ApplyCopilotWatchSignals(IReadOnlyList<CopilotWatchSignal> signals)
    {
        foreach (var (hookEvent, at) in signals)
        {
            // 読み取っている間にフックの知らせが届いた会話は、フックに任せる。
            if (_hookedCopilotSessions.ContainsKey(hookEvent.SessionId))
            {
                continue;
            }

            // その会話を作業中として表示しているスロットがあれば、そのスロットへ（控えとの入れ替えで場所が変わっても追える）。
            IReadOnlyList<WindowSlot> targets = _statusStore.Slots
                .Where(slot => slot.AiTracker.IsWorking(hookEvent.Tool, hookEvent.SessionId))
                .ToList();
            if (targets.Count == 0)
            {
                if (hookEvent.Kind == AiHookEventKind.Interrupt)
                {
                    continue;
                }

                targets = AiActivitySlotMatcher.FindTargets(
                    _statusStore.Slots.Where(slot => slot.WindowHandle != IntPtr.Zero && slot.IsVsCodeApplication),
                    GetAiActivityMatchPaths,
                    hookEvent.Cwd);
            }

            if (targets.Count == 0)
            {
                continue;
            }

            ApplyAiEvent(hookEvent, at, targets);
            var slotNames = string.Join("・", targets.Select(slot => slot.Name));
            _copilotWatchLastDetection = $"{at.ToLocalTime():HH:mm:ss} {slotNames} の{DescribeCopilotWatchKind(hookEvent.Kind)}";
            DiagnosticLog.Write(
                LogLevel.Info,
                $"Copilot watch: {DescribeAiHookEvent(hookEvent)} at={at.ToLocalTime():HH:mm:ss} -> {string.Join(",", targets.Select(slot => $"{slot.Name}:{slot.AiActivity}"))}");
        }
    }

    private static string DescribeCopilotWatchKind(AiHookEventKind kind) => kind switch
    {
        AiHookEventKind.Start => "作業開始",
        AiHookEventKind.Stop => "完了",
        _ => "中断"
    };

    private void RefreshCopilotWatchStatus()
    {
        var isOn = _statusStore.Config.WatchCopilotWithoutHooks;
        CopilotWatchCheckBox.IsChecked = isOn;
        CopilotWatchStatusText.Visibility = isOn ? Visibility.Visible : Visibility.Collapsed;
        CopilotWatchStatusText.Text = _copilotWatchedSlotCount == 0
            ? "見張っているスロット：なし（VS Code を開くと始まります。リモートのフォルダは対象外です）"
            : $"見張っているスロット：{_copilotWatchedSlotCount} 個　最後の検出：{(_copilotWatchLastDetection.Length == 0 ? "まだありません" : _copilotWatchLastDetection)}";
    }

    private void CopilotWatchCheckBox_Click(object sender, RoutedEventArgs e)
    {
        _statusStore.Config.WatchCopilotWithoutHooks = CopilotWatchCheckBox.IsChecked == true;
        try
        {
            _statusStore.Config.SaveToUserConfig();
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write(ex);
        }

        ApplyCopilotWatchSetting();
        RefreshCopilotWatchStatus();
    }
}
