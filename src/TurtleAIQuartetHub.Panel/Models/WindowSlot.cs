using System.ComponentModel;
using System.Collections.ObjectModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using TurtleAIQuartetHub.Panel.Services;

namespace TurtleAIQuartetHub.Panel.Models;

public sealed class WindowSlot : INotifyPropertyChanged
{
    public enum SlotWindowLayerMode
    {
        Topmost,
        Backmost
    }

    private IntPtr _windowHandle;
    private string _path = string.Empty;
    private string _applicationId = AppConfig.VsCodeApplicationId;
    private string _applicationDisplayName = "VS Code";
    private string _applicationShortName = "VS Code";
    private string _applicationAvailabilityText = "未確認";
    private string _applicationToolTip = string.Empty;
    private bool _isApplicationAvailable;
    private string _runtimeSlotName;
    private bool _isVsCodeAvailable;
    private bool _isAntigravityAvailable;
    private string _vsCodeApplicationToolTip = string.Empty;
    private string _antigravityApplicationToolTip = string.Empty;
    private string _panelTitle;
    private string _savedWorkspacePath = string.Empty;
    private bool _savedWorkspaceConfirmed;
    private string _currentWorkspacePath = string.Empty;
    private string _windowTitle = string.Empty;
    private SlotWindowStatus _windowStatus = SlotWindowStatus.Missing;
    private bool _isFocused;
    private SlotWindowLayerMode _windowLayerMode = SlotWindowLayerMode.Topmost;
    private bool _isHidden;
    private int? _monitorOverride;
    private string _displayBadgeText = string.Empty;
    private string? _gitHubResolutionFolder;
    private GitHubRepositoryResolver.Resolution _gitHubResolution;
    private Brush _displayBrush = DefaultDisplayBrush;
    private VscodeLayoutPreference _preferredLayout = VscodeLayoutPreference.Empty;
    private int? _returnStoredIndex;
    private string _returnSectionHeader = string.Empty;
    private int? _returnSectionStartPageIndex;

    // 既定（ベースディスプレイ）の色。テーマのアクセント緑に合わせる。
    private static readonly Brush DefaultDisplayBrush = CreateFrozenBrush("#45D483");

    // 未命名スロットに自動で付く既定タイトルの接頭辞。極小ラベルの判定に使う。
    private const string DefaultTitlePrefix = "スロット";

    public WindowSlot(SlotConfig config)
    {
        Name = config.Name;
        _runtimeSlotName = NormalizeRuntimeSlotName(config.Name, config.Name);
        _path = NormalizeWorkspacePath(config.Path);
        _applicationId = AppConfig.NormalizeApplicationId(config.ApplicationId);
        _panelTitle = GetDefaultPanelTitle();
        WorkspaceApplicationOptions = [];
        IdeApplicationOptions = [];
        CliApplicationOptions = [];
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name { get; }

    public string RuntimeSlotName
    {
        get => string.IsNullOrWhiteSpace(_runtimeSlotName) ? Name : _runtimeSlotName;
        set => SetField(ref _runtimeSlotName, NormalizeRuntimeSlotName(value, Name));
    }

    public ObservableCollection<SlotApplicationOption> WorkspaceApplicationOptions { get; }

    public ObservableCollection<SlotApplicationOption> IdeApplicationOptions { get; }

    public ObservableCollection<SlotApplicationOption> CliApplicationOptions { get; }

    public string Path
    {
        get => _path;
        set
        {
            if (SetField(ref _path, NormalizeWorkspacePath(value)))
            {
                OnPropertyChanged(nameof(EffectivePath));
                OnPropertyChanged(nameof(DisplayPath));
                OnPropertyChanged(nameof(ShortPath));
                OnPropertyChanged(nameof(ExplorerWorkspacePath));
                OnPropertyChanged(nameof(CanOpenWorkspaceFolder));
                OnPropertyChanged(nameof(WorkspaceFolderToolTip));
                OnPropertyChanged(nameof(GitHubWebUrl));
                OnPropertyChanged(nameof(CanOpenGitHub));
                OnPropertyChanged(nameof(GitHubToolTip));
                OnPropertyChanged(nameof(HasPanelContent));
            }
        }
    }

    public string EffectivePath => SavedWorkspaceConfirmed && !string.IsNullOrWhiteSpace(SavedWorkspacePath) ? SavedWorkspacePath : Path;

    public string ApplicationId
    {
        get => _applicationId;
        set
        {
            if (SetField(ref _applicationId, AppConfig.NormalizeApplicationId(value)))
            {
                OnPropertyChanged(nameof(ApplicationBadgeText));
                OnPropertyChanged(nameof(IsVsCodeApplication));
                OnPropertyChanged(nameof(IsAntigravityApplication));
                NotifyCompactIdeToggleChanged();
                OnPropertyChanged(nameof(HasPanelContent));
            }
        }
    }

    public string ApplicationDisplayName
    {
        get => _applicationDisplayName;
        set
        {
            if (SetField(ref _applicationDisplayName, string.IsNullOrWhiteSpace(value) ? ApplicationId : value.Trim()))
            {
                OnPropertyChanged(nameof(ApplicationBadgeText));
                OnPropertyChanged(nameof(StandardCliButtonToolTip));
            }
        }
    }

    public string ApplicationShortName
    {
        get => _applicationShortName;
        set
        {
            if (SetField(ref _applicationShortName, string.IsNullOrWhiteSpace(value) ? ApplicationDisplayName : value.Trim()))
            {
                OnPropertyChanged(nameof(ApplicationBadgeText));
                OnPropertyChanged(nameof(StandardCliButtonText));
            }
        }
    }

    public string ApplicationAvailabilityText
    {
        get => _applicationAvailabilityText;
        set => SetField(ref _applicationAvailabilityText, value ?? string.Empty);
    }

    public string ApplicationToolTip
    {
        get => _applicationToolTip;
        set => SetField(ref _applicationToolTip, value ?? string.Empty);
    }

    public bool IsApplicationAvailable
    {
        get => _isApplicationAvailable;
        set => SetField(ref _isApplicationAvailable, value);
    }

    public string ApplicationBadgeText => string.IsNullOrWhiteSpace(ApplicationShortName) ? ApplicationId : ApplicationShortName;

    public bool IsVsCodeApplication => string.Equals(ApplicationId, AppConfig.VsCodeApplicationId, StringComparison.OrdinalIgnoreCase);

    public bool IsAntigravityApplication => string.Equals(ApplicationId, "antigravity", StringComparison.OrdinalIgnoreCase);

    public bool IsCliApplicationSelected => !IsVsCodeApplication && !IsAntigravityApplication;

    public string StandardCliButtonText
    {
        get
        {
            if (!IsCliApplicationSelected)
            {
                return "CLI";
            }

            if (string.Equals(ApplicationId, "antigravity-cli", StringComparison.OrdinalIgnoreCase))
            {
                return "AG CLI";
            }

            return string.IsNullOrWhiteSpace(ApplicationShortName) ? "CLI" : ApplicationShortName;
        }
    }

    public string StandardCliButtonToolTip => IsCliApplicationSelected
        ? $"選択中: {ApplicationDisplayName}（クリックで CLI 一覧を開く）"
        : "クリックで CLI（Claude / Codex / Antigravity CLI / Grok / Copilot）を選択・起動";

    public string CompactIdeToggleLabel => IsVsCodeApplication ? "V" : IsAntigravityApplication ? "A" : "·";

    public string CompactIdeToggleTargetApplicationId => IsVsCodeApplication
        ? "antigravity"
        : IsAntigravityApplication || IsVsCodeAvailable
            ? AppConfig.VsCodeApplicationId
            : "antigravity";

    public bool IsCompactIdeSelected => IsVsCodeApplication || IsAntigravityApplication;

    public bool CanToggleCompactIde => CompactIdeToggleTargetApplicationId == AppConfig.VsCodeApplicationId
        ? IsVsCodeAvailable
        : IsAntigravityAvailable;

    public string CompactIdeToggleToolTip
    {
        get
        {
            var target = CompactIdeToggleTargetApplicationId == AppConfig.VsCodeApplicationId ? "VS Code" : "Antigravity IDE";
            var selected = IsVsCodeApplication ? "VS Code" : IsAntigravityApplication ? "Antigravity IDE" : "IDE 以外";
            if (!CanToggleCompactIde)
            {
                return $"{target} が未検出のため切り替えできません";
            }

            return WindowStatus == SlotWindowStatus.Missing
                ? $"{selected} を選択中。クリックで起動対象を {target} に変更"
                : $"{selected} を選択中。クリックで {target} に切り替え";
        }
    }

    public bool IsVsCodeAvailable
    {
        get => _isVsCodeAvailable;
        set
        {
            if (SetField(ref _isVsCodeAvailable, value))
            {
                NotifyCompactIdeToggleChanged();
            }
        }
    }

    public bool IsAntigravityAvailable
    {
        get => _isAntigravityAvailable;
        set
        {
            if (SetField(ref _isAntigravityAvailable, value))
            {
                NotifyCompactIdeToggleChanged();
            }
        }
    }

    public string VsCodeApplicationToolTip
    {
        get => _vsCodeApplicationToolTip;
        set => SetField(ref _vsCodeApplicationToolTip, value ?? string.Empty);
    }

    public string AntigravityApplicationToolTip
    {
        get => _antigravityApplicationToolTip;
        set => SetField(ref _antigravityApplicationToolTip, value ?? string.Empty);
    }

    public string DisplayPath
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(CurrentWorkspacePath))
            {
                return CurrentWorkspacePath;
            }

            return WindowHandle != IntPtr.Zero ? Path : EffectivePath;
        }
    }

    public string ShortPath
    {
        get
        {
            var path = DisplayPath;
            if (string.IsNullOrWhiteSpace(path))
            {
                return "-";
            }

            return WorkspacePathDisplay.GetShortPath(path);
        }
    }

    public string ExplorerWorkspacePath => GetExplorerWorkspacePath(DisplayPath);

    public bool CanOpenWorkspaceFolder => !string.IsNullOrWhiteSpace(ExplorerWorkspacePath);

    public string WorkspaceFolderToolTip
    {
        get
        {
            var displayPath = DisplayPath;
            if (string.IsNullOrWhiteSpace(displayPath))
            {
                return "ワークスペースフォルダが未設定です。";
            }

            if (IsRemoteWorkspacePath(displayPath))
            {
                return "SSH などのリモートワークスペースはエクスプローラで開けません。";
            }

            return CanOpenWorkspaceFolder
                ? $"エクスプローラで開く: {ExplorerWorkspacePath}"
                : $"ローカルフォルダが見つかりません: {displayPath}";
        }
    }

    /// <summary>ワークスペースに対応する GitHub リポジトリの Web URL。解決できなければ空文字。</summary>
    public string GitHubWebUrl => ResolveGitHub().WebUrl;

    public bool CanOpenGitHub => ResolveGitHub().IsResolved;

    public string GitHubToolTip => ResolveGitHub().Message;

    public string PanelTitle
    {
        get => _panelTitle;
        set
        {
            var normalizedValue = value ?? string.Empty;
            if (SetField(ref _panelTitle, normalizedValue))
            {
                OnPropertyChanged(nameof(DisplayTitle));
                OnPropertyChanged(nameof(MicroLabel));
                OnPropertyChanged(nameof(HasPanelContent));
            }
        }
    }

    public string DisplayTitle => string.IsNullOrWhiteSpace(PanelTitle) ? GetDefaultPanelTitle() : PanelTitle;

    /// <summary>
    /// 極小モードのセルに出す短縮ラベル。タイトルの先頭 1〜2 文字を取り、A/B/C/D より
    /// 中身で識別できるようにする。タイトル未設定（既定名）のときはスロット名に戻す。
    /// </summary>
    public string MicroLabel => BuildMicroLabel();

    public string DefaultPanelTitle => GetDefaultPanelTitle();

    public string SavedWorkspacePath
    {
        get => _savedWorkspacePath;
        set
        {
            if (SetField(ref _savedWorkspacePath, NormalizeWorkspacePath(value)))
            {
                OnPropertyChanged(nameof(EffectivePath));
                OnPropertyChanged(nameof(DisplayPath));
                OnPropertyChanged(nameof(ShortPath));
                OnPropertyChanged(nameof(ExplorerWorkspacePath));
                OnPropertyChanged(nameof(CanOpenWorkspaceFolder));
                OnPropertyChanged(nameof(WorkspaceFolderToolTip));
                OnPropertyChanged(nameof(GitHubWebUrl));
                OnPropertyChanged(nameof(CanOpenGitHub));
                OnPropertyChanged(nameof(GitHubToolTip));
                OnPropertyChanged(nameof(HasPanelContent));
            }
        }
    }

    public bool SavedWorkspaceConfirmed
    {
        get => _savedWorkspaceConfirmed;
        set
        {
            if (SetField(ref _savedWorkspaceConfirmed, value))
            {
                OnPropertyChanged(nameof(EffectivePath));
                OnPropertyChanged(nameof(DisplayPath));
                OnPropertyChanged(nameof(ShortPath));
                OnPropertyChanged(nameof(ExplorerWorkspacePath));
                OnPropertyChanged(nameof(CanOpenWorkspaceFolder));
                OnPropertyChanged(nameof(WorkspaceFolderToolTip));
                OnPropertyChanged(nameof(GitHubWebUrl));
                OnPropertyChanged(nameof(CanOpenGitHub));
                OnPropertyChanged(nameof(GitHubToolTip));
                OnPropertyChanged(nameof(HasPanelContent));
            }
        }
    }

    public string CurrentWorkspacePath
    {
        get => _currentWorkspacePath;
        set
        {
            if (SetField(ref _currentWorkspacePath, NormalizeWorkspacePath(value)))
            {
                OnPropertyChanged(nameof(DisplayPath));
                OnPropertyChanged(nameof(ShortPath));
                OnPropertyChanged(nameof(ExplorerWorkspacePath));
                OnPropertyChanged(nameof(CanOpenWorkspaceFolder));
                OnPropertyChanged(nameof(WorkspaceFolderToolTip));
                OnPropertyChanged(nameof(GitHubWebUrl));
                OnPropertyChanged(nameof(CanOpenGitHub));
                OnPropertyChanged(nameof(GitHubToolTip));
                OnPropertyChanged(nameof(HasPanelContent));
            }
        }
    }

    public bool IsFocused
    {
        get => _isFocused;
        set
        {
            if (SetField(ref _isFocused, value))
            {
                OnPropertyChanged(nameof(FocusFrameBrush));
            }
        }
    }

    public SlotWindowLayerMode WindowLayerMode
    {
        get => _windowLayerMode;
        set
        {
            if (SetField(ref _windowLayerMode, value))
            {
                OnPropertyChanged(nameof(IsTopmostLayer));
                OnPropertyChanged(nameof(IsBackmostLayer));
            }
        }
    }

    public bool IsTopmostLayer => WindowLayerMode == SlotWindowLayerMode.Topmost;

    public bool IsBackmostLayer => WindowLayerMode == SlotWindowLayerMode.Backmost;

    public bool IsHidden
    {
        get => _isHidden;
        set
        {
            if (SetField(ref _isHidden, value))
            {
                OnPropertyChanged(nameof(WindowStatusText));
            }
        }
    }

    public VscodeLayoutPreference PreferredLayout
    {
        get => _preferredLayout;
        set => _preferredLayout = value ?? VscodeLayoutPreference.Empty;
    }

    /// <summary>
    /// このスロットだけを単独で配置するディスプレイ。null はベースディスプレイに追従する状態。
    /// フォーカスやレイヤーと同じランタイム状態として扱い、保存はしない。全ディスプレイ移動で
    /// ベースが追いついたら（override == ベース）解除して群れに戻す。
    /// </summary>
    public int? MonitorOverride
    {
        get => _monitorOverride;
        set
        {
            if (SetField(ref _monitorOverride, value))
            {
                OnPropertyChanged(nameof(HasMonitorOverride));
            }
        }
    }

    public bool HasMonitorOverride => _monitorOverride.HasValue;

    /// <summary>
    /// 現在の実効ディスプレイをカードに表示する短いバッジ（例: "D2"）。複数モニタかつ
    /// いずれかのパネルが単独移動しているときだけ MainWindow が設定する。それ以外は空。
    /// </summary>
    public string DisplayBadgeText
    {
        get => _displayBadgeText;
        set
        {
            if (SetField(ref _displayBadgeText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasDisplayBadge));
            }
        }
    }

    public bool HasDisplayBadge => !string.IsNullOrEmpty(_displayBadgeText);

    /// <summary>
    /// このスロットの実効ディスプレイを表す色。ベースディスプレイは緑、単独移動先は青/紫/金…と
    /// MainWindow が割り当てる。バッジ文字色とフォーカス枠の色に使う。
    /// </summary>
    public Brush DisplayBrush
    {
        get => _displayBrush;
        set
        {
            var normalized = value ?? DefaultDisplayBrush;
            if (!ReferenceEquals(_displayBrush, normalized))
            {
                _displayBrush = normalized;
                OnPropertyChanged();
                OnPropertyChanged(nameof(FocusFrameBrush));
            }
        }
    }

    /// <summary>フォーカス枠の色。フォーカス中だけ実効ディスプレイ色、それ以外は透明。</summary>
    public Brush FocusFrameBrush => IsFocused ? DisplayBrush : Brushes.Transparent;

    public string WindowStatusText
    {
        get
        {
            if (IsHidden && WindowStatus == SlotWindowStatus.Ready)
            {
                return "非表示";
            }

            return WindowStatus switch
            {
                SlotWindowStatus.Ready => "起動",
                SlotWindowStatus.Launching => "起動中",
                SlotWindowStatus.Missing => "停止中",
                _ => WindowStatus.ToString()
            };
        }
    }

    public bool HasPanelContent => WindowHandle != IntPtr.Zero
        || !string.IsNullOrWhiteSpace(PanelTitle)
        || !string.IsNullOrWhiteSpace(CurrentWorkspacePath)
        || !string.IsNullOrWhiteSpace(SavedWorkspacePath)
        || !string.IsNullOrWhiteSpace(Path);

    public IntPtr WindowHandle
    {
        get => _windowHandle;
        set
        {
            if (_windowHandle == value)
            {
                return;
            }

            _windowHandle = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(DisplayPath));
            OnPropertyChanged(nameof(WindowHandleText));
            OnPropertyChanged(nameof(ShortPath));
            OnPropertyChanged(nameof(ExplorerWorkspacePath));
            OnPropertyChanged(nameof(CanOpenWorkspaceFolder));
            OnPropertyChanged(nameof(WorkspaceFolderToolTip));
            OnPropertyChanged(nameof(GitHubWebUrl));
            OnPropertyChanged(nameof(CanOpenGitHub));
            OnPropertyChanged(nameof(GitHubToolTip));
            OnPropertyChanged(nameof(HasPanelContent));
        }
    }

    public string WindowHandleText => WindowHandle == IntPtr.Zero ? "-" : $"0x{WindowHandle.ToInt64():X}";

    public string WindowTitle
    {
        get => _windowTitle;
        set => SetField(ref _windowTitle, value);
    }

    public SlotWindowStatus WindowStatus
    {
        get => _windowStatus;
        set
        {
            if (SetField(ref _windowStatus, value))
            {
                OnPropertyChanged(nameof(WindowStatusText));
                OnPropertyChanged(nameof(CompactIdeToggleToolTip));
            }
        }
    }

    // AI フックの通知から決まる状態。入れ替え時はワークスペースと一緒に移す（SwapAiActivity）。
    public AiActivityTracker AiTracker { get; private set; } = new();

    public AiActivityState AiActivity => AiTracker.State;

    // 作業中の会話の数。カード枠の緑の光の筋を、会話 1 つにつき 1 本回す（AiCardOrbitGlow.SessionCount）。
    // 完了の青の間も、まだ作業中の会話があればその数だけ回し続ける。
    public int AiWorkingSessionCount => AiTracker.WorkingSessionCount;

    // 作業中の会話が残っているか（停止ボタンを出す・完了の青の間も光の筋を回す）。
    public bool HasAiWorkingSessions => AiTracker.HasWorkingSessions;

    // 時計の表示（例: 「12:05」）。表示だけで、時間で状態を変えることはしない。
    // 作業中は進み続け、完了したら止まった時計（そのタスクにかかった時間）を完了の青と一緒に見せ続ける。
    // フォーカス表示の切り替えで青と一緒に消え、次の指示で 0:00 から数え直す。それ以外は空。
    public string AiElapsedText => AiTracker.State switch
    {
        AiActivityState.Working when AiTracker.WorkingSince is { } since => AiWorkingElapsed.Format(DateTimeOffset.UtcNow - since),
        AiActivityState.Done when AiTracker.CompletedDuration is { } duration => AiWorkingElapsed.Format(duration),
        _ => string.Empty
    };

    public string? AiElapsedToolTip => AiTracker.State switch
    {
        AiActivityState.Working when AiTracker.WorkingSince is { } since => AiTracker.WorkingSessionCount > 1
            ? $"作業中の経過時間（いちばん早く指示を出した会話の {since.ToLocalTime():H:mm} から。作業中の会話 {AiTracker.WorkingSessionCount} 件）。止まっているのに長く続くときは、停止ボタンで表示を止められます。"
            : $"作業中の経過時間（{since.ToLocalTime():H:mm} から）。止まっているのに長く続くときは、停止ボタンで表示を止められます。",
        AiActivityState.Done when AiTracker.CompletedDuration is { } duration && AiTracker.CompletedAt is { } completedAt =>
            $"このタスクにかかった時間 {AiWorkingElapsed.Format(duration)}（{(completedAt - duration).ToLocalTime():H:mm} 開始、{completedAt.ToLocalTime():H:mm} 完了）。フォーカス表示を切り替えると消えます。",
        _ => null
    };

    // 時計を出すか（作業中、または完了してかかった時間が分かっているとき）。
    public bool HasAiElapsed => !string.IsNullOrEmpty(AiElapsedText);

    private string _lastAiElapsedText = string.Empty;

    public string? AiActivityToolTip => AiTracker.State switch
    {
        AiActivityState.Working => string.IsNullOrEmpty(AiElapsedText)
            ? $"{DescribeWorkingSessions()} が作業中"
            : $"{DescribeWorkingSessions()} が作業中（{AiElapsedText}）",
        AiActivityState.Done => AiTracker.CompletedAt is { } completedAt
            ? AiTracker.CompletedDuration is { } duration
                ? $"{GetAiToolDisplayName(AiTracker.LastTool)} の応答が完了（{completedAt.ToLocalTime():M/d H:mm}、かかった時間 {AiWorkingElapsed.Format(duration)}。{AiDoneDismissHint}）"
                : $"{GetAiToolDisplayName(AiTracker.LastTool)} の応答が完了（{completedAt.ToLocalTime():M/d H:mm}。{AiDoneDismissHint}）"
            : $"{GetAiToolDisplayName(AiTracker.LastTool)} の応答が完了（{AiDoneDismissHint}）",
        _ => null
    };

    // 完了の青を確認したあとの案内。同じウィンドウでまだ作業中の会話（別の AI や、同じ AI の別の会話）が
    // 残っているときは、緑の光の筋がその会話の分だけ回り続け、青が消えたあとも緑の作業中が続くことを伝える。
    private string AiDoneDismissHint => AiTracker.HasWorkingSessions
        ? $"このウィンドウではまだ作業中の会話があります（{DescribeWorkingSessions()}。緑の光の筋 1 本が会話 1 つ）。フォーカス表示を切り替えると青だけが消え、作業中の緑の表示は続きます"
        : "フォーカス表示を切り替えると消えます";

    // 作業中の会話を AI ごとにまとめた説明（例:「Claude Code（会話 2 件）・Codex」）。
    private string DescribeWorkingSessions()
    {
        var counts = AiTracker.WorkingToolCounts;
        if (counts.Count == 0)
        {
            return GetAiToolDisplayName(AiTracker.LastTool);
        }

        return string.Join("・", counts.Select(item => item.Count > 1
            ? $"{GetAiToolDisplayName(item.Tool)}（会話 {item.Count} 件）"
            : GetAiToolDisplayName(item.Tool)));
    }

    public void NotifyAiActivityChanged()
    {
        // 状態を先に知らせる（光の筋は「作業中なら最低 1 本」なので、数より先に状態が変わっても途切れない）。
        OnPropertyChanged(nameof(AiActivity));
        OnPropertyChanged(nameof(AiWorkingSessionCount));
        OnPropertyChanged(nameof(HasAiWorkingSessions));
        OnPropertyChanged(nameof(AiActivityToolTip));
        NotifyAiElapsedChanged();
    }

    // 周期更新（約 1 秒ごと）から呼ぶ。表示の文字（秒単位）が変わったときだけ知らせる。
    public void RefreshAiElapsed()
    {
        if (!string.Equals(_lastAiElapsedText, AiElapsedText, StringComparison.Ordinal))
        {
            NotifyAiElapsedChanged();
            OnPropertyChanged(nameof(AiActivityToolTip));
        }
    }

    private void NotifyAiElapsedChanged()
    {
        _lastAiElapsedText = AiElapsedText;
        OnPropertyChanged(nameof(AiElapsedText));
        OnPropertyChanged(nameof(HasAiElapsed));
        OnPropertyChanged(nameof(AiElapsedToolTip));
    }

    // 再起動前に保存した完了を戻したときのワークスペース。ウィンドウが別のフォルダを開いていたら捨てるために使う。
    private string? _restoredAiCompletionWorkspacePath;

    // 保存するための、まだ見ていない完了。完了でなければ null。
    public (string Tool, DateTimeOffset CompletedAt, TimeSpan? Duration, string WorkspacePath)? GetPendingAiCompletion()
    {
        return AiTracker.State == AiActivityState.Done && AiTracker.CompletedAt is { } completedAt
            ? (AiTracker.LastTool, completedAt, AiTracker.CompletedDuration, EffectivePath)
            : null;
    }

    // カルテットハブの再起動前の完了（青）を戻す。ウィンドウがもう無ければ、周期更新の ClearWindow で消える。
    public bool RestoreAiCompletion(string tool, DateTimeOffset completedAt, string? workspacePath, TimeSpan? duration = null)
    {
        if (!AiTracker.RestoreCompletion(tool, completedAt, duration))
        {
            return false;
        }

        _restoredAiCompletionWorkspacePath = workspacePath;
        NotifyAiActivityChanged();
        return true;
    }

    // 周期更新でウィンドウの今のワークスペースが分かったときに呼ぶ。戻した完了が別のフォルダのものなら捨てる。
    public bool DiscardRestoredAiCompletionIfWorkspaceChanged(string currentWorkspacePath)
    {
        if (_restoredAiCompletionWorkspacePath is null)
        {
            return false;
        }

        if (AiTracker.State != AiActivityState.Done)
        {
            _restoredAiCompletionWorkspacePath = null;
            return false;
        }

        if (string.IsNullOrWhiteSpace(currentWorkspacePath)
            || string.IsNullOrWhiteSpace(_restoredAiCompletionWorkspacePath)
            || AiActivitySlotMatcher.IsSameWorkspace(currentWorkspacePath, _restoredAiCompletionWorkspacePath))
        {
            return false;
        }

        _restoredAiCompletionWorkspacePath = null;
        if (AiTracker.Reset())
        {
            NotifyAiActivityChanged();
        }

        return true;
    }

    // カードの停止ボタン。作業中の表示だけを止める（AI の処理は止めない）。
    public bool StopAiWorking()
    {
        if (!AiTracker.StopWorking())
        {
            return false;
        }

        NotifyAiActivityChanged();
        return true;
    }

    public static void SwapAiActivity(WindowSlot source, WindowSlot target)
    {
        (source.AiTracker, target.AiTracker) = (target.AiTracker, source.AiTracker);
        (source._restoredAiCompletionWorkspacePath, target._restoredAiCompletionWorkspacePath) =
            (target._restoredAiCompletionWorkspacePath, source._restoredAiCompletionWorkspacePath);
        source.NotifyAiActivityChanged();
        target.NotifyAiActivityChanged();
    }

    private static string GetAiToolDisplayName(string tool) => tool switch
    {
        "claude" => "Claude Code",
        "codex" => "Codex",
        "copilot" => "GitHub Copilot",
        "grok" => "Grok",
        "antigravity" => "Antigravity",
        "" => "AI",
        _ => tool
    };

    public void ClearWindow()
    {
        if (AiTracker.Reset())
        {
            NotifyAiActivityChanged();
        }

        WindowHandle = IntPtr.Zero;
        CurrentWorkspacePath = string.Empty;
        WindowTitle = string.Empty;
        WindowStatus = SlotWindowStatus.Missing;
        IsFocused = false;
        WindowLayerMode = SlotWindowLayerMode.Topmost;
        MonitorOverride = null;
        DisplayBadgeText = string.Empty;
    }

    public void ApplyAssignedPanel(string? panelTitle, string? workspacePath)
    {
        ApplyAssignedPanel(panelTitle, workspacePath, ApplicationId);
    }

    public void ApplyAssignedPanel(string? panelTitle, string? workspacePath, string? applicationId)
    {
        var normalizedPath = NormalizeWorkspacePath(workspacePath);
        PanelTitle = panelTitle ?? string.Empty;
        Path = normalizedPath;
        ApplicationId = applicationId ?? AppConfig.VsCodeApplicationId;
        SavedWorkspacePath = normalizedPath;
        SavedWorkspaceConfirmed = !string.IsNullOrWhiteSpace(normalizedPath);
        CurrentWorkspacePath = string.Empty;
    }

    public void ClearAssignedPanel()
    {
        PanelTitle = string.Empty;
        Path = string.Empty;
        SavedWorkspacePath = string.Empty;
        SavedWorkspaceConfirmed = false;
        CurrentWorkspacePath = string.Empty;
        ClearStoredReturnTarget();
    }

    /// <summary>控えから呼び出されたときの元の控え番号（1〜50）。未記憶なら null。</summary>
    public int? ReturnStoredIndex
    {
        get => _returnStoredIndex;
        set
        {
            var normalized = value is > 0 ? value : null;
            if (SetField(ref _returnStoredIndex, normalized))
            {
                OnPropertyChanged(nameof(HasStoredReturnTarget));
                OnPropertyChanged(nameof(StoreSlotToolTip));
            }
        }
    }

    /// <summary>控えから呼び出されたときに属していた区切り領域の名前。名前なし・未記憶なら空文字。</summary>
    public string ReturnSectionHeader
    {
        get => _returnSectionHeader;
        set
        {
            var normalized = (value ?? string.Empty).Trim();
            if (SetField(ref _returnSectionHeader, normalized))
            {
                OnPropertyChanged(nameof(HasStoredReturnTarget));
                OnPropertyChanged(nameof(StoreSlotToolTip));
            }
        }
    }

    /// <summary>控えから呼び出されたときに属していた区切り領域の先頭行番号（1〜10）。未記憶なら null。</summary>
    public int? ReturnSectionStartPageIndex
    {
        get => _returnSectionStartPageIndex;
        set
        {
            var normalized = value is > 0 ? value : null;
            if (SetField(ref _returnSectionStartPageIndex, normalized))
            {
                OnPropertyChanged(nameof(HasStoredReturnTarget));
                OnPropertyChanged(nameof(StoreSlotToolTip));
            }
        }
    }

    public bool HasStoredReturnTarget =>
        _returnStoredIndex.HasValue
        || !string.IsNullOrEmpty(_returnSectionHeader)
        || _returnSectionStartPageIndex.HasValue;

    public string StoreSlotToolTip
    {
        get
        {
            if (!HasStoredReturnTarget)
            {
                return "ウィンドウを閉じて、このパネルの内容を控えに移します。";
            }

            if (!string.IsNullOrEmpty(_returnSectionHeader))
            {
                return _returnStoredIndex is { } index
                    ? $"ウィンドウを閉じて控えへ移します（戻り先: 「{_returnSectionHeader}」の {index} 番付近）。"
                    : $"ウィンドウを閉じて控えへ移します（戻り先: 「{_returnSectionHeader}」領域）。";
            }

            return _returnStoredIndex is { } storedIndex
                ? $"ウィンドウを閉じて控えへ移します（戻り先: 控え {storedIndex} 番付近）。"
                : "ウィンドウを閉じて、元の控え領域へ移します。";
        }
    }

    public void SetStoredReturnTarget(int? storedIndex, string? sectionHeader, int? sectionStartPageIndex)
    {
        ReturnStoredIndex = storedIndex;
        ReturnSectionHeader = sectionHeader ?? string.Empty;
        ReturnSectionStartPageIndex = sectionStartPageIndex;
    }

    public void ClearStoredReturnTarget()
    {
        ReturnStoredIndex = null;
        ReturnSectionHeader = string.Empty;
        ReturnSectionStartPageIndex = null;
    }

    private string GetDefaultPanelTitle()
    {
        return string.IsNullOrWhiteSpace(Name) ? "未設定" : $"スロット {Name}";
    }

    private string BuildMicroLabel()
    {
        // 既定タイトル("スロット A" / 新規時の "スロットA"、重複時は "スロットA 2" など)は
        // どれも先頭 2 文字が "スロ" になり識別に使えない。実質未設定として扱い、
        // 従来どおりスロット名(A/B/C/D)を出す。
        if (string.IsNullOrWhiteSpace(PanelTitle)
            || PanelTitle.TrimStart().StartsWith(DefaultTitlePrefix, StringComparison.Ordinal))
        {
            return Name;
        }

        var title = PanelTitle.Trim();

        // 記号始まり（"[wip] foo" など）は中身に届かないので、最初の英数字/文字まで送る。
        var start = 0;
        while (start < title.Length && !char.IsLetterOrDigit(title[start]))
        {
            start++;
        }

        if (start >= title.Length)
        {
            return Name;
        }

        // サロゲートペア（絵文字など）は 1 文字として扱い、途中で割らない。
        var label = string.Empty;
        var index = start;
        var taken = 0;
        while (index < title.Length && taken < 2)
        {
            var length = char.IsHighSurrogate(title[index]) && index + 1 < title.Length ? 2 : 1;
            label += title.Substring(index, length);
            index += length;
            taken++;
        }

        return label.Length == 0 ? Name : label;
    }

    private static readonly char[] MicroSmartTokenSeparators = ['-', '_', ' ', '\t', '/', '\\', '・', ':', '.', '（', '(', '【', '['];

    /// <summary>
    /// 極小表示（円形オービット・ダイヤル）の各扇へ収める識別短縮ラベルを 4 スロットまとめて算出する。
    /// 複数スロット間で先頭語（例: "AI-"）や先頭 2 文字が重複している場合は共通接頭辞を自動スキップし、
    /// 見分けやすい特徴語（例: "Usage" / "Agent"）を最大 4〜5 文字で返す。未命名スロットは空文字を返す。
    /// </summary>
    public static IReadOnlyDictionary<string, string> BuildMicroSmartLabels(IReadOnlyList<WindowSlot> slots)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (slots is null || slots.Count == 0)
        {
            return result;
        }

        var cleanedBySlot = new List<(WindowSlot Slot, string Clean, string[] Tokens)>(slots.Count);
        foreach (var slot in slots)
        {
            if (slot is null)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(slot.PanelTitle)
                || slot.PanelTitle.TrimStart().StartsWith(DefaultTitlePrefix, StringComparison.Ordinal))
            {
                result[slot.Name] = string.Empty;
                continue;
            }

            var clean = StripLeadingNonLetterOrDigit(slot.PanelTitle.Trim());
            if (clean.Length == 0)
            {
                result[slot.Name] = string.Empty;
                continue;
            }

            var tokens = clean
                .Split(MicroSmartTokenSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(token => token.Length > 0)
                .ToArray();
            cleanedBySlot.Add((slot, clean, tokens));
        }

        // 先頭トークンが複数スロットで被っているものを検出する（例: "AI-Usage" と "AI-Agent" の "AI"）。
        var firstTokenCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in cleanedBySlot)
        {
            if (item.Tokens.Length >= 2)
            {
                var head = item.Tokens[0];
                firstTokenCounts[head] = firstTokenCounts.TryGetValue(head, out var count) ? count + 1 : 1;
            }
        }

        // 区切り文字がない日本語タイトル等でも先頭 2 文字が複数スロットで重複している場合を検出する。
        var firstTwoCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in cleanedBySlot)
        {
            var two = TakeDisplayChars(item.Clean, 2);
            if (two.Length >= 2)
            {
                firstTwoCounts[two] = firstTwoCounts.TryGetValue(two, out var count) ? count + 1 : 1;
            }
        }

        foreach (var item in cleanedBySlot)
        {
            var candidate = item.Clean;

            if (item.Tokens.Length >= 2
                && firstTokenCounts.TryGetValue(item.Tokens[0], out var tokenDup)
                && tokenDup >= 2)
            {
                candidate = item.Tokens[1];
            }
            else if (item.Tokens.Length >= 1 && item.Tokens[0].Length >= 2)
            {
                var two = TakeDisplayChars(item.Clean, 2);
                if (firstTwoCounts.TryGetValue(two, out var prefixDup) && prefixDup >= 2)
                {
                    // 共通の先頭文字数を他の重複スロットと比較して飛ばし、違いが始まる位置を優先する。
                    var sharedPrefixLen = FindSharedPrefixLengthWithPeers(item.Clean, cleanedBySlot);
                    if (sharedPrefixLen > 0 && sharedPrefixLen < item.Clean.Length)
                    {
                        var tail = StripLeadingNonLetterOrDigit(item.Clean[sharedPrefixLen..]);
                        if (tail.Length > 0)
                        {
                            candidate = tail;
                        }
                    }
                }
                else
                {
                    candidate = item.Tokens[0];
                }
            }

            // 扇の中にすっきり収まるよう、全角を含む場合は 4 文字、ASCII 中心なら 6 文字までにする。
            var maxChars = ContainsWideCharacter(candidate) ? 4 : 6;
            result[item.Slot.Name] = TakeDisplayChars(candidate, maxChars);
        }

        return result;
    }

    private static int FindSharedPrefixLengthWithPeers(
        string current,
        List<(WindowSlot Slot, string Clean, string[] Tokens)> peers)
    {
        var best = 0;
        foreach (var peer in peers)
        {
            if (string.Equals(peer.Clean, current, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var len = 0;
            var limit = Math.Min(current.Length, peer.Clean.Length);
            while (len < limit && char.ToUpperInvariant(current[len]) == char.ToUpperInvariant(peer.Clean[len]))
            {
                len++;
            }

            if (len >= 2 && len > best)
            {
                best = len;
            }
        }

        return best;
    }

    private static string StripLeadingNonLetterOrDigit(string text)
    {
        var start = 0;
        while (start < text.Length && !char.IsLetterOrDigit(text[start]))
        {
            start++;
        }

        return start < text.Length ? text[start..] : string.Empty;
    }

    private static bool ContainsWideCharacter(string text)
    {
        foreach (var ch in text)
        {
            if (ch > 0x7F)
            {
                return true;
            }
        }

        return false;
    }

    private static string TakeDisplayChars(string text, int maxChars)
    {
        var output = string.Empty;
        var index = 0;
        var taken = 0;
        while (index < text.Length && taken < maxChars)
        {
            var length = char.IsHighSurrogate(text[index]) && index + 1 < text.Length ? 2 : 1;
            output += text.Substring(index, length);
            index += length;
            taken++;
        }

        return output;
    }

    private static string NormalizeWorkspacePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var path = value.Trim();
        if (path.Length >= 3 && path[0] == '/' && char.IsLetter(path[1]) && path[2] == ':')
        {
            path = path[1..];
        }

        if (path.Length >= 2 && char.IsLetter(path[0]) && path[1] == ':')
        {
            path = path.Replace('/', System.IO.Path.DirectorySeparatorChar);
            if (path.Length == 2)
            {
                path += System.IO.Path.DirectorySeparatorChar;
            }
        }

        return path;
    }

    // 同じフォルダについてはボタンの有効判定とツールチップで結果を使い回す。
    // フォルダが変われば（パス変更の通知で再評価され）解決し直す。
    public void RefreshWorkspaceLinks()
    {
        _gitHubResolutionFolder = null;
        OnPropertyChanged(nameof(ExplorerWorkspacePath));
        OnPropertyChanged(nameof(CanOpenWorkspaceFolder));
        OnPropertyChanged(nameof(WorkspaceFolderToolTip));
        OnPropertyChanged(nameof(GitHubWebUrl));
        OnPropertyChanged(nameof(CanOpenGitHub));
        OnPropertyChanged(nameof(GitHubToolTip));
    }

    private GitHubRepositoryResolver.Resolution ResolveGitHub()
    {
        var folder = ExplorerWorkspacePath;
        if (_gitHubResolutionFolder is not null && string.Equals(_gitHubResolutionFolder, folder, StringComparison.OrdinalIgnoreCase))
        {
            return _gitHubResolution;
        }

        _gitHubResolution = string.IsNullOrEmpty(folder)
            ? new GitHubRepositoryResolver.Resolution(string.Empty, "ローカルのワークスペースフォルダが無いため、GitHub を特定できません。")
            : GitHubRepositoryResolver.Resolve(folder);
        _gitHubResolutionFolder = folder;
        return _gitHubResolution;
    }

    internal static string GetExplorerWorkspacePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var path = value.Trim();
        if (IsRemoteWorkspacePath(path))
        {
            return string.Empty;
        }

        path = Environment.ExpandEnvironmentVariables(GetLocalPathFromFileUriOrPath(path));

        try
        {
            if (Directory.Exists(path))
            {
                return System.IO.Path.GetFullPath(path);
            }

            if (File.Exists(path))
            {
                return System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path)) ?? string.Empty;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return string.Empty;
        }

        return string.Empty;
    }

    private static string GetLocalPathFromFileUriOrPath(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri is null || !uri.IsFile)
        {
            return value;
        }

        var localPath = uri.LocalPath;
        if (localPath.Length >= 3 && localPath[0] == '/' && char.IsLetter(localPath[1]) && localPath[2] == ':')
        {
            localPath = localPath[1..];
        }

        return localPath.Replace('/', System.IO.Path.DirectorySeparatorChar);
    }

    private static bool IsRemoteWorkspacePath(string value)
    {
        var path = value.Trim();
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || IsWindowsPath(path))
        {
            return false;
        }

        if (Uri.TryCreate(path, UriKind.Absolute, out var uri)
            && uri is not null
            && !string.IsNullOrWhiteSpace(uri.Scheme))
        {
            return !uri.IsFile;
        }

        return TryReadUriScheme(path, out var scheme)
            && !string.Equals(scheme, "file", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryReadUriScheme(string value, out string scheme)
    {
        scheme = string.Empty;
        var schemeSeparatorIndex = value.IndexOf("://", StringComparison.Ordinal);
        if (schemeSeparatorIndex <= 0)
        {
            return false;
        }

        var candidate = value[..schemeSeparatorIndex];
        if (!IsValidUriScheme(candidate))
        {
            return false;
        }

        scheme = candidate;
        return true;
    }

    private static bool IsValidUriScheme(string scheme)
    {
        if (string.IsNullOrWhiteSpace(scheme) || !char.IsLetter(scheme[0]))
        {
            return false;
        }

        for (var index = 1; index < scheme.Length; index++)
        {
            var character = scheme[index];
            if (!char.IsLetterOrDigit(character)
                && character != '+'
                && character != '-'
                && character != '.')
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsWindowsPath(string value)
    {
        return value.Length >= 3
            && char.IsLetter(value[0])
            && value[1] == ':'
            && (value[2] == '\\' || value[2] == '/');
    }

    private static Brush CreateFrozenBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    private static string NormalizeRuntimeSlotName(string? value, string fallback)
    {
        var normalized = string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
        return string.IsNullOrWhiteSpace(normalized) ? "slot" : normalized;
    }

    private void NotifyCompactIdeToggleChanged()
    {
        OnPropertyChanged(nameof(CompactIdeToggleLabel));
        OnPropertyChanged(nameof(CompactIdeToggleTargetApplicationId));
        OnPropertyChanged(nameof(IsCompactIdeSelected));
        OnPropertyChanged(nameof(CanToggleCompactIde));
        OnPropertyChanged(nameof(CompactIdeToggleToolTip));
        OnPropertyChanged(nameof(IsCliApplicationSelected));
        OnPropertyChanged(nameof(StandardCliButtonText));
        OnPropertyChanged(nameof(StandardCliButtonToolTip));
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
