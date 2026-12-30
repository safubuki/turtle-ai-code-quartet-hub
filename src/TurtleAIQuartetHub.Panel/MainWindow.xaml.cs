using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using TurtleAIQuartetHub.Panel.Models;
using TurtleAIQuartetHub.Panel.Services;

namespace TurtleAIQuartetHub.Panel;

public partial class MainWindow : Window
{
    private const double CompactWindowMinHeight = 136;
    // 縮小表示の右側「前」「背」ボタン列（ボタン幅 24 + 隙間 3 = 27 DIP）を廃止して下段へ移設した分だけ横幅を詰める（430 - 27 = 403）。
    private const double CompactWindowMinWidth = 403;
    private const double CompactWindowWidthScale = 0.64;
    private const double CompactPanelBorderThickness = 1.75;
    private const double MicroWindowSize = 116;
    private const double ExitConfirmViewportWidth = 430;
    private const double ExitConfirmViewportHeight = 250;
    // 標準=フル 4 タイル、縮小=極細横長バー、極小=円形オービット・ダイヤル（すべて画面形状を表す絶対シルエットのベクター描画）。
    // ボタンには「次に遷移するモード」の絶対アイコンを表示する。
    private const double StoredOverviewGap = 6;
    private const double StoredOverviewSlideDistance = 40;
    private const double StoredOverviewItemRise = 10;
    private static readonly Duration StoredOverviewOpenDuration = new(TimeSpan.FromMilliseconds(320));
    private static readonly Duration StoredOverviewItemDuration = new(TimeSpan.FromMilliseconds(260));
    private static readonly TimeSpan StoredOverviewItemFirstDelay = TimeSpan.FromMilliseconds(70);
    private static readonly TimeSpan StoredOverviewItemStagger = TimeSpan.FromMilliseconds(35);
    // 開いておきたい控え一覧を、最小化からの復帰や表示モードの切り替えのあとに一拍おいて引き出し直す。
    private static readonly TimeSpan StoredOverviewAutoOpenDelay = TimeSpan.FromMilliseconds(150);
    private static readonly Duration StoredOverviewCloseDuration = new(TimeSpan.FromMilliseconds(140));
    private static readonly TimeSpan PanelFrontRestoreDelay = TimeSpan.FromMilliseconds(80);
    private static readonly TimeSpan FocusSwitchArrangeDelay = TimeSpan.FromMilliseconds(420);
    private static readonly TimeSpan FocusedSlotReassertDelay = TimeSpan.FromMilliseconds(220);
    private static readonly TimeSpan FocusedSlotReassertInputSuppressWindow = TimeSpan.FromMilliseconds(900);
    private static readonly TimeSpan DragDropFocusSuppressWindow = TimeSpan.FromMilliseconds(700);
    private static readonly TimeSpan InteractiveRefreshSuppressWindow = TimeSpan.FromMilliseconds(450);
    private static readonly TimeSpan LaunchAllSlotPaceDelay = TimeSpan.FromMilliseconds(450);
    private static readonly TimeSpan[] ImmediateArrangeSettleDelays =
    [
        TimeSpan.FromMilliseconds(40),
        TimeSpan.FromMilliseconds(110),
        TimeSpan.FromMilliseconds(220),
        TimeSpan.FromMilliseconds(420),
        TimeSpan.FromMilliseconds(720)
    ];
    // 最大化アニメーションと背面整列が完了した後だけ Z 順を読み取り確認する。
    // 正常時は一切 SetWindowPos せず、外部ウィンドウごとの非同期処理が遅れて
    // 4 面を前へ出した場合だけ補正する。
    private static readonly TimeSpan[] FocusedZOrderVerificationDelays =
    [
        TimeSpan.FromMilliseconds(40),
        TimeSpan.FromMilliseconds(100),
        TimeSpan.FromMilliseconds(220)
    ];
    private static readonly TimeSpan[] PostLaunchArrangeRetryDelays =
    [
        TimeSpan.FromMilliseconds(1500),
        TimeSpan.FromMilliseconds(3000),
        TimeSpan.FromMilliseconds(5000),
        TimeSpan.FromMilliseconds(8000),
        TimeSpan.FromMilliseconds(12000),
        TimeSpan.FromMilliseconds(20000),
        TimeSpan.FromMilliseconds(30000)
    ];
    private readonly WindowEnumerator _windowEnumerator = new();
    private readonly WindowArranger _windowArranger = new();
    private readonly WindowFocusSynchronizer _windowFocusSynchronizer;
    private readonly HashSet<IntPtr> _externalFocusTileHandles = [];
    private readonly HashSet<int> _externalFocusChangedMonitors = [];
    private int _panelFocusRequestsInFlight;
    private readonly ManagedWindowCloseService _managedWindowCloseService;
    private readonly FocusNameOverlay _focusNameOverlay;
    private readonly FocusSwitchShieldWindow _focusSwitchShieldWindow;
    private readonly LaunchStagingOverlay _launchStagingOverlay;
    private readonly VscodeLauncher _vscodeLauncher;
    private readonly ApplicationLauncher _applicationLauncher;
    private readonly StatusStore _statusStore;
    private readonly SystemMonitorService _systemMonitorService = new();
    private readonly DispatcherTimer _refreshTimer;
    private readonly DispatcherTimer _systemMonitorTimer;
    private readonly CancellationTokenSource _refreshCancellation = new();
    private CancellationTokenSource? _folderSizeCalculationCancellation;
    private IReadOnlyList<FolderUsageItem> _currentFolderUsageItems = [];
    private readonly HashSet<string> _expandedSystemMonitorFolderGroups = [];
    private readonly DiskCleanupService _diskCleanupService = new();
    private CancellationTokenSource? _diskCleanupScanCancellation;
    private DiskCleanupScanResult? _diskCleanupScan;
    private IReadOnlyList<DiskCleanupCandidate> _pendingDiskCleanup = [];
    private string? _lastDiskCleanupResultText;
    private bool _isDiskCleanupRunning;
    private WindowSlot.SlotWindowLayerMode _managedWindowLayerMode = WindowSlot.SlotWindowLayerMode.Topmost;
    private int? _activeMonitorIndex;
    private bool _isBusy;
    private bool _isRefreshInFlight;
    private bool _areWindowsHidden;
    private DisplayMode _displayMode = DisplayMode.Standard;
    // 控え一覧を開いておきたいか（開閉ボタンで切り替える）。最小化や表示モードの切り替えで一度閉じても、復帰時に開き直す。
    private bool _isStoredOverviewWanted;
    // 縮小表示の控え一覧は、最初は前半の行だけを出す。後半は一覧下のボタンで下に伸ばして出す（このセッション中は覚えておく）。
    private const int CompactOverviewVisibleRows = 5;
    private const double CompactOverviewFallbackRowHeightDip = 55.0;
    private const double StoredOverviewWheelStepDip = 55.0;
    private bool _isCompactOverviewExpanded;
    private double _standardWindowWidth;
    private double _standardWindowHeight;
    private double _standardWindowMinWidth;
    private double _standardWindowMinHeight;
    private WindowSlot? _overlayShownForSlot;
    private WindowSlot? _pendingSlotInfoClear;
    private StoredPanelSlot? _pendingStoredPanelDeletion;
    private Action? _pendingReservedSlotConfirmAction;
    private bool _isStoredFolderDialogOpen;
    private StoredPanelSlot? _selectedOverviewStoredPanel;
    private bool _suppressSlotCardMouseUpAfterPickerDismiss;
    private bool _suppressNextOverviewTileClick;
    private bool _isStoredOverviewClosing;
    private bool _storedOverviewPrefersLeft;
    private bool _isStoredOverviewOnLeft;
    private DispatcherTimer? _storedOverviewAutoOpenTimer;
    // 非表示（一括最小化）に入る直前のフォーカス（ディスプレイごとに 1 つ）を覚え、表示時に復帰する。
    private readonly List<WindowSlot> _hiddenFocusedSlots = [];
    private Point _dragStartPoint;
    private StoredPanelSlot? _dropTargetOverviewStoredPanel;
    private FrameworkElement? _highlightedSlotCard;
    private Control? _highlightedStoredPanelTab;
    private TextBox? _pressedInlineTitle;
    private DispatcherTimer? _inlineTitleClickTimer;
    private bool _slotCardDragStartedOnInteractiveChild;
    private Point _settingsPanelDragStartPoint;
    private FrameworkElement? _settingsPanelDragGrip;
    private bool _isCardDragDropInProgress;
    private CancellationTokenSource? _panelFrontRestoreCancellation;
    private CancellationTokenSource? _focusSwitchArrangeCancellation;
    private long _focusTransitionVersion;
    private CancellationTokenSource? _focusedZOrderVerificationCancellation;
    private CancellationTokenSource? _focusedSlotReassertCancellation;
    private CancellationTokenSource? _panelLocateCancellation;
    private CancellationTokenSource? _postLaunchArrangeCancellation;
    private bool _isReassertingFocusedSlot;
    private bool _isWindowMoveOrResizeActive;
    private bool _wasMinimized;
    private DateTimeOffset _suppressFocusedSlotReassertUntil = DateTimeOffset.MinValue;
    private DateTimeOffset _suppressSlotFocusFromDragUntil = DateTimeOffset.MinValue;
    private DateTimeOffset _suppressPeriodicRefreshUntil = DateTimeOffset.MinValue;
    private bool _closeConfirmed;
    private bool _externalExitRequested;
    private string _closeRequestSource = "Alt+F4 またはシステムメニュー";
    private WindowArranger.WindowBounds? _boundsBeforeExitConfirm;
    private double _minWidthBeforeExitConfirm;
    private double _minHeightBeforeExitConfirm;
    private AppExitConfirmWindow? _standaloneExitConfirmWindow;
    private AppExitConfirmWindow? _standaloneCloseAllConfirmWindow;

    public MainWindow()
    {
        InitializeComponent();

        var config = AppConfig.Load();
        _statusStore = new StatusStore(config);
        _windowFocusSynchronizer = new WindowFocusSynchronizer(
            _windowArranger.GetWindowState, GetSlotMonitorIndex, _windowArranger.IsAbove);
        _managedWindowCloseService = new ManagedWindowCloseService(_windowEnumerator, _windowArranger);
        _vscodeLauncher = new VscodeLauncher(_windowEnumerator);
        _applicationLauncher = new ApplicationLauncher(_windowEnumerator, _vscodeLauncher);
        DataContext = _statusStore;

        // フォーカスしたスロット名を対象ディスプレイ中央へ数秒だけ出すオーバーレイ。
        // 各スロットの IsFocused 変化を購読し、true で表示・false で即消しを一元化する
        //（個々のフォーカス制御経路に手を入れずに済む）。
        _focusNameOverlay = new FocusNameOverlay(_windowArranger);
        _focusSwitchShieldWindow = new FocusSwitchShieldWindow(_windowArranger);
        _launchStagingOverlay = new LaunchStagingOverlay(_windowArranger);
        ContentRendered += (_, _) => BeginStartupRevealIfArmed();
        foreach (var slot in _statusStore.Slots)
        {
            slot.PropertyChanged += Slot_PropertyChanged;
        }

        _refreshTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(config.StatusRefreshIntervalMilliseconds)
        };
        _refreshTimer.Tick += RefreshTimer_Tick;
        RefreshOwnedAiNotifyHookFiles();

        _systemMonitorTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(1500)
        };
        _systemMonitorTimer.Tick += SystemMonitorTimer_Tick;
        Activated += MainWindow_Activated;
        Deactivated += MainWindow_Deactivated;
        StateChanged += MainWindow_StateChanged;
        // 押される前に、吸い込まれる先（タスクバーのこのアプリのボタン）の位置を先読みしておく。
        MinimizeButton.MouseEnter += (_, _) => PrefetchTaskbarButtonRect();
        SizeChanged += MainWindow_SizeChanged;
        LocationChanged += MainWindow_LocationChanged;

        Loaded += async (_, _) =>
        {
            Topmost = true;
            EnsureStandardWindowFitsContent();
            RememberStandardWindowMetrics();
            UpdateDisplayModeChrome();
            // 起動アニメーション再生中に重い外部プロセス列挙や定期リフレッシュが UI スレッドと
            // 競合してコマ落ちしないよう、起動演出が収束してから初期更新とタイマーを始める。
            await WaitForStartupRevealIfActiveAsync();
            if (!_refreshCancellation.IsCancellationRequested)
            {
                _refreshTimer.Start();
                ApplyCopilotWatchSetting();
            }

            await RefreshSlotsAsync(allowDuringBusy: true);
            ApplyManagedWindowLayers();
            UpdateStoredOverviewToggleButton();
            UpdateCompactPanelFrame();
            RefreshAuxiliaryUi();
            RefreshLaunchButtonAvailability();
            ScheduleUnusedUserDataReclaim();
            StartTitleBarIndicators();
            WarmUpTaskbarButtonLocator();
            _ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                if (!_refreshCancellation.IsCancellationRequested)
                {
                    _focusNameOverlay.WarmUp();
                }
            }));
        };
    }

    private async void LaunchButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        await LaunchAllMissingAsync();
    }

    private async void AuxiliaryApplicationButton_Click(object sender, RoutedEventArgs e)
    {
        CloseStandardAiAppsPopup();
        if (_isBusy || sender is not FrameworkElement { Tag: LauncherApplication application })
        {
            return;
        }

        await OpenAuxiliaryApplicationAsync(application);
    }

    private void StandardAiAppsPickerButton_Click(object sender, RoutedEventArgs e)
    {
        if (e.RoutedEvent is not null)
        {
            e.Handled = true;
        }

        if (_isBusy)
        {
            return;
        }

        if (StandardAiAppsPopup.IsOpen)
        {
            CloseStandardAiAppsPopup();
            return;
        }

        CloseSlotCliPickerPopupOnly();
        StandardAiAppsPopup.PlacementTarget = StandardAiAppsPickerButton;
        StandardAiAppsPopup.IsOpen = true;
    }

    private void CloseStandardAiAppsPopup()
    {
        if (StandardAiAppsPopup is not null && StandardAiAppsPopup.IsOpen)
        {
            StandardAiAppsPopup.IsOpen = false;
        }
    }

    private void StandardPickerPopup_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && IsAnyStandardPickerPopupOpen())
        {
            CloseSlotCliPickerPopup();
            e.Handled = true;
        }
    }

    private bool IsAnyStandardPickerPopupOpen()
    {
        return (SlotCliPickerPopup is not null && SlotCliPickerPopup.IsOpen)
            || (StandardAiAppsPopup is not null && StandardAiAppsPopup.IsOpen);
    }

    private static Button? FindAncestorSlotCliPickerButton(DependencyObject? source)
    {
        var current = source;
        while (current is not null)
        {
            if (current is Button { Name: "SlotCliPickerButton" } button)
            {
                return button;
            }

            current = GetUiParent(current);
        }

        return null;
    }

    private async Task OpenAuxiliaryApplicationAsync(LauncherApplication application)
    {
        if (!application.IsAvailable)
        {
            _statusStore.Message = application.ToolTip;
            return;
        }

        await RunBusyAsync(async () =>
        {
            _statusStore.Message = $"{application.DisplayName} を起動しています...";
            var result = await _applicationLauncher.LaunchSingleWindowApplicationAsync(
                application,
                _statusStore.Config,
                CancellationToken.None);
            _statusStore.Message = result.Message;
        });
    }

    private async Task LaunchAllMissingAsync()
    {
        if (_isBusy)
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            // 非表示中にLaunchが押された場合は非表示状態を解除
            if (_areWindowsHidden)
            {
                _areWindowsHidden = false;
                _hiddenFocusedSlots.Clear();
                UpdateVisibilityButtonVisual();
                foreach (var slot in _statusStore.Slots)
                {
                    slot.IsHidden = false;
                }
            }

            _statusStore.LoadSavedSettings();
            await RefreshSlotsAsync(allowDuringBusy: true);

            var missingSlots = _statusStore.Slots
                .Where(slot => slot.WindowStatus == SlotWindowStatus.Missing)
                .ToList();
            if (missingSlots.Count == 0)
            {
                var arrangedOnly = ArrangeSlotsOnActiveMonitor();
                _statusStore.ClearFocusedSlot();
                _statusStore.Message = arrangedOnly > 0
                    ? $"{arrangedOnly}個の管理中ウィンドウを2x2に配置しました。"
                    : "一括起動の対象スロットがありません。";
                return;
            }

            var launchTargets = new List<(WindowSlot Slot, LauncherApplication Application)>();
            var unavailableSlots = new List<string>();
            foreach (var slot in missingSlots)
            {
                var application = _statusStore.FindApplication(slot.ApplicationId);
                if (application is null
                    || !application.IsWorkspaceApplication
                    || !_applicationLauncher.CanLaunchWorkspaceApplication(application, _statusStore.Config))
                {
                    unavailableSlots.Add($"{slot.Name}:{application?.DisplayName ?? slot.ApplicationId}");
                    continue;
                }

                if (!slot.HasPanelContent)
                {
                    slot.PanelTitle = _statusStore.MakeUniqueTitle($"スロット{slot.Name}", slot);
                }

                launchTargets.Add((slot, application));
            }

            if (launchTargets.Count == 0)
            {
                _statusStore.Message = unavailableSlots.Count > 0
                    ? $"選択アプリが未検出のため起動できません: {string.Join(", ", unavailableSlots)}"
                    : "一括起動できるスロットがありません。";
                return;
            }

            _statusStore.Message = $"未起動スロットを選択アプリで起動しています... {BuildLaunchPlanSummary(launchTargets)}";
            var launchedAssignments = await ExecuteStagedLaunchAsync(
                launchTargets,
                clearFocusAfterArrange: true,
                preserveExistingFocus: false);

            var skippedMessage = unavailableSlots.Count > 0
                ? $" 未検出でスキップ: {string.Join(", ", unavailableSlots)}"
                : string.Empty;
            var readyLaunchTargetCount = launchTargets.Count(target => target.Slot.WindowStatus == SlotWindowStatus.Ready);
            if (readyLaunchTargetCount > 0)
            {
                _statusStore.Message = $"{readyLaunchTargetCount}個のスロットを選択アプリで起動して2x2に配置しました。{skippedMessage}";
            }
            else
            {
                var arranged = ArrangeSlotsOnActiveMonitor();
                _statusStore.ClearFocusedSlot();
                _statusStore.Message = arranged > 0
                    ? $"{arranged}個の管理中ウィンドウを2x2に配置しました。{skippedMessage}"
                    : $"新しい管理中ウィンドウは見つかりませんでした。{skippedMessage}";
            }
        });
    }

    private static string BuildLaunchPlanSummary(IEnumerable<(WindowSlot Slot, LauncherApplication Application)> launchTargets)
    {
        return string.Join(
            " / ",
            launchTargets
                .GroupBy(item => item.Application.DisplayName)
                .Select(group => $"{group.Key} {group.Count()}個"));
    }

    private static string QuoteExplorerArgument(string path)
    {
        return $"\"{path.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
    }

    private bool EnsureWorkspaceApplicationAvailable(LauncherApplication? application)
    {
        if (application is not null && _applicationLauncher.CanLaunchWorkspaceApplication(application, _statusStore.Config))
        {
            return true;
        }

        var appName = application?.DisplayName ?? "アプリケーション";
        var message = application?.ToolTip
            ?? $"{appName} が見つかりません。設定で実行ファイルまたはコマンドを指定してください。";
        _statusStore.Message = message;
        return false;
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e)
    {
        // タスクバーへスッと吸い込まれる演出付きで最小化する（MainWindow.MinimizeAnimation.cs）。
        RequestPanelMinimize();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        CancelScheduledPanelFrontRestore();
        CancelScheduledFocusedSlotReassert();
        CancelScheduledPostLaunchArrange();
        _closeRequestSource = "タイトルバーの閉じるボタン";
        ShowAppExitConfirmDialog();
    }

    private bool IsExitConfirmDialogOpen =>
        AppExitConfirmOverlay.Visibility == Visibility.Visible
        || _standaloneExitConfirmWindow is not null;

    private void ShowAppExitConfirmDialog()
    {
        DiagnosticLog.Write(LogLevel.Info, $"Panel close requested via {_closeRequestSource}; awaiting confirmation.");
        CloseStoredOverview(animate: false);

        // 縮小表示・極小表示では本体 MainWindow を引き伸ばしたり極小ダイヤルの裏から四角い枠を
        // 露出させたりせず、「アプリを終了しますか？」のカード単体だけを表示する。
        if (!IsStandardMode)
        {
            ShowStandaloneExitConfirmDialog();
            return;
        }

        EnsureExitConfirmViewport();
        AppExitConfirmOverlay.Visibility = Visibility.Visible;
        BringPanelToFrontImmediate();
        CancelAppExitButton.Focus();
    }

    private void ShowStandaloneExitConfirmDialog()
    {
        if (_standaloneExitConfirmWindow is { } existing)
        {
            existing.FocusDefaultButton();
            return;
        }

        var (anchorRectPx, workAreaPx) = GetExitConfirmAnchorAndWorkArea();
        var dialog = new AppExitConfirmWindow(
            anchorRectPx,
            workAreaPx,
            onConfirmed: () =>
            {
                _standaloneExitConfirmWindow = null;
                ConfirmAppExitAndCloseAsync();
            },
            onCanceled: () =>
            {
                _standaloneExitConfirmWindow = null;
                _closeRequestSource = "Alt+F4 またはシステムメニュー";
                DiagnosticLog.Write(LogLevel.Info, "Panel close canceled by user.");
                ScheduleFocusedSlotReassert();
                if (IsStoredPanelsAreaOpen)
                {
                    ScheduleStoredOverviewAutoOpen();
                }
            });
        _standaloneExitConfirmWindow = dialog;
        dialog.Show();
    }

    private (Rect AnchorScreenRectPx, WindowArranger.WindowBounds? WorkAreaPx) GetExitConfirmAnchorAndWorkArea()
    {
        Rect anchorRectPx;
        if (IsMicroDialActive && _microDialWindow is { } dial)
        {
            anchorRectPx = dial.GetCoreScreenRect();
        }
        else if (PanelFrameBorder.ActualWidth > 0 && PanelFrameBorder.ActualHeight > 0 && IsVisible)
        {
            anchorRectPx = GetPanelScreenRect();
        }
        else
        {
            var bounds = GetCurrentWindowBounds();
            anchorRectPx = new Rect(bounds.Left, bounds.Top, Math.Max(1, bounds.Width), Math.Max(1, bounds.Height));
        }

        var handle = GetActivePresentationPanelHandle();
        WindowArranger.WindowBounds? workArea = handle != IntPtr.Zero
            && _windowArranger.TryGetMonitorWorkAreaForWindow(handle, out var area)
            ? area
            : null;
        return (anchorRectPx, workArea);
    }

    private void CloseStandaloneExitConfirmDialog()
    {
        if (_standaloneExitConfirmWindow is not { } dialog)
        {
            return;
        }

        _standaloneExitConfirmWindow = null;
        dialog.CloseSilently();
    }

    private void HideAppExitConfirmDialog()
    {
        CloseStandaloneExitConfirmDialog();
        AppExitConfirmOverlay.Visibility = Visibility.Collapsed;
        RestoreBoundsAfterExitConfirm();
        _closeRequestSource = "Alt+F4 またはシステムメニュー";
        ResumeMicroDialAfterMainOverlay();
        if (IsStoredPanelsAreaOpen)
        {
            ScheduleStoredOverviewAutoOpen();
        }
    }

    private void EnsureExitConfirmViewport()
    {
        if (_boundsBeforeExitConfirm.HasValue)
        {
            return;
        }

        var panelHandle = new WindowInteropHelper(this).Handle;
        var scale = GetCurrentDpiScale(panelHandle);
        var currentBounds = GetCurrentWindowBounds();
        var requiredWidth = ExitConfirmViewportWidth * scale;
        var requiredHeight = ExitConfirmViewportHeight * scale;
        if (currentBounds.Width >= requiredWidth && currentBounds.Height >= requiredHeight)
        {
            return;
        }

        _boundsBeforeExitConfirm = currentBounds;
        _minWidthBeforeExitConfirm = MinWidth;
        _minHeightBeforeExitConfirm = MinHeight;

        var targetWidth = Math.Max(currentBounds.Width, requiredWidth);
        var targetHeight = Math.Max(currentBounds.Height, requiredHeight);
        var targetLeft = currentBounds.Left + (currentBounds.Width - targetWidth) / 2;
        var targetTop = currentBounds.Top + (currentBounds.Height - targetHeight) / 2;

        if (panelHandle != IntPtr.Zero
            && _windowArranger.TryGetMonitorWorkAreaForWindow(panelHandle, out var workArea))
        {
            targetWidth = Math.Min(targetWidth, workArea.Width);
            targetHeight = Math.Min(targetHeight, workArea.Height);
            targetLeft = ClampToWorkArea(targetLeft, workArea.Left, workArea.Width, targetWidth);
            targetTop = ClampToWorkArea(targetTop, workArea.Top, workArea.Height, targetHeight);
        }

        MinWidth = Math.Min(ExitConfirmViewportWidth, targetWidth / scale);
        MinHeight = Math.Min(ExitConfirmViewportHeight, targetHeight / scale);
        SetWindowBounds(targetLeft, targetTop, targetWidth, targetHeight);
    }

    private void RestoreBoundsAfterExitConfirm()
    {
        if (_boundsBeforeExitConfirm is not { } originalBounds)
        {
            return;
        }

        MinWidth = _minWidthBeforeExitConfirm;
        MinHeight = _minHeightBeforeExitConfirm;
        _boundsBeforeExitConfirm = null;
        SetWindowBounds(
            originalBounds.Left,
            originalBounds.Top,
            originalBounds.Width,
            originalBounds.Height);
    }

    private void CancelAppExitButton_Click(object sender, RoutedEventArgs e)
    {
        HideAppExitConfirmDialog();
        DiagnosticLog.Write(LogLevel.Info, "Panel close canceled by user.");
        ScheduleFocusedSlotReassert();
    }

    private void ConfirmAppExitButton_Click(object sender, RoutedEventArgs e)
    {
        ConfirmAppExitAndCloseAsync();
    }

    private async void ConfirmAppExitAndCloseAsync()
    {
        _closeConfirmed = true;
        CloseStandaloneExitConfirmDialog();
        AppExitConfirmOverlay.Visibility = Visibility.Collapsed;
        RestoreBoundsAfterExitConfirm();
        DiagnosticLog.Write(LogLevel.Info, "Panel close confirmed by user.");
        await ClosePanelWithVanishAnimationAsync();
    }

    private void RequestExternalExit()
    {
        if (_externalExitRequested)
        {
            return;
        }

        _externalExitRequested = true;
        _closeConfirmed = true;
        CloseStandaloneExitConfirmDialog();
        AppExitConfirmOverlay.Visibility = Visibility.Collapsed;
        RestoreBoundsAfterExitConfirm();
        DiagnosticLog.Write(LogLevel.Info, "Panel close requested by external command (--exit).");
        Close();
    }

    public void ExecuteExternalCommand(string[]? args)
    {
        // AI フックの通知はパネルを前面に出さず、表示だけを更新する。
        if (args is { Length: > 0 } && string.Equals(args[0], AiHookEventParser.CommandName, StringComparison.OrdinalIgnoreCase))
        {
            HandleAiHookEvent(args);
            return;
        }

        // 昇格プロセス専用。既存インスタンスへ転送されてもパネルを前面化したり終了したりしない。
        if (VscodeProcessRecoveryElevation.IsElevatedRequest(args)) return;

        // 配布ビルドスクリプト等からの外部終了要求は確認ダイアログを出さずに安全終了する。
        if (SingleInstanceCoordinator.IsExitCommand(args))
        {
            RequestExternalExit();
            return;
        }

        _ = ExecuteExternalCommandAsync(args ?? []);
    }

    private async Task ExecuteExternalCommandAsync(string[] args)
    {
        ActivatePanelWindow();
        await RefreshSlotsAsync(allowDuringBusy: true);

        if (args.Length == 0)
        {
            RefreshAuxiliaryUi();
            return;
        }

        if (!string.Equals(args[0], "--activate", StringComparison.OrdinalIgnoreCase))
        {
            SuppressFocusedSlotReassertForPanelInput();
        }

        switch (args[0].ToLowerInvariant())
        {
            case "--activate":
                break;

            case "--locate":
                await LocatePanelAsync();
                break;

            case "--slot-toggle" when args.Length >= 2:
            {
                var slot = _statusStore.FindSlot(args[1]);
                if (slot is not null)
                {
                    HandleCompactSlotToggle(slot);
                }

                break;
            }

            case "--mode" when args.Length >= 2:
            {
                var targetMode = args[1].ToLowerInvariant() switch
                {
                    "compact" => DisplayMode.Compact,
                    "micro" => DisplayMode.Micro,
                    _ => DisplayMode.Standard
                };
                SetDisplayMode(targetMode);
                break;
            }

            case "--launch-all":
                await LaunchAllMissingAsync();
                break;

            case "--launch-app" when args.Length >= 2:
            {
                var application = _statusStore.FindApplication(args[1]);
                if (application is not null)
                {
                    await OpenAuxiliaryApplicationAsync(application);
                }

                break;
            }

            case "--layer" when args.Length >= 2 && string.Equals(args[1], "top", StringComparison.OrdinalIgnoreCase):
                PinAllTopButton_Click(this, new RoutedEventArgs(Button.ClickEvent, this));
                break;

            case "--layer" when args.Length >= 2 && string.Equals(args[1], "back", StringComparison.OrdinalIgnoreCase):
                SendAllBackButton_Click(this, new RoutedEventArgs(Button.ClickEvent, this));
                break;
        }

        RefreshAuxiliaryUi();
    }

    private void DisplayModeButton_Click(object sender, RoutedEventArgs e)
    {
        SuppressFocusedSlotReassertForPanelInput();
        SetDisplayMode(GetNextDisplayMode(_displayMode));
        ActivatePanelWindow();
    }

    private void StandardJumpButton_Click(object sender, RoutedEventArgs e)
    {
        SuppressFocusedSlotReassertForPanelInput();
        SetDisplayMode(DisplayMode.Standard);
        ActivatePanelWindow();
    }

    private void CompactJumpButton_Click(object sender, RoutedEventArgs e)
    {
        SuppressFocusedSlotReassertForPanelInput();
        SetDisplayMode(DisplayMode.Compact);
        ActivatePanelWindow();
    }

    private void MicroJumpButton_Click(object sender, RoutedEventArgs e)
    {
        SuppressFocusedSlotReassertForPanelInput();
        SetDisplayMode(DisplayMode.Micro);
        ActivatePanelWindow();
    }

    private static DisplayMode GetNextDisplayMode(DisplayMode current)
    {
        return current switch
        {
            DisplayMode.Standard => DisplayMode.Compact,
            DisplayMode.Compact => DisplayMode.Micro,
            DisplayMode.Micro => DisplayMode.Standard,
            _ => DisplayMode.Standard
        };
    }

    private void HelpButton_Click(object sender, RoutedEventArgs e)
    {
        HelpOverlay.Visibility = Visibility.Visible;
        CloseHelpDialogButton.Focus();
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        HideAiHookGuide(restoreFocus: false);
        AiNotifyDetailsExpander.IsExpanded = false;
        AiNotifyActionStatusText.Visibility = Visibility.Collapsed;
        AiNotifyActionStatusText.Text = string.Empty;
        PanelStateActionStatusText.Visibility = Visibility.Collapsed;
        PanelStateActionStatusText.Text = string.Empty;
        _statusStore.ResetApplicationPathSettings();
        SettingsConfigPathText.Text = AppConfig.GetUserConfigPath();
        RefreshAiNotifySettingsStatus();
        _ = RefreshCodexHookTrustAsync();
        RefreshCopilotWatchStatus();
        VscodeSettingsActionStatusText.Visibility = Visibility.Collapsed;
        RefreshVscodeSettingsOverview();
        SettingsOverlay.Visibility = Visibility.Visible;
        CloseSettingsDialogButton.Focus();
    }

    private void CloseSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        HideSettingsDialog();
    }

    private void SaveApplicationPathSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        _statusStore.SaveApplicationPathSettings();
        SettingsConfigPathText.Text = AppConfig.GetUserConfigPath();
        _statusStore.Message = $"アプリケーションパス設定を保存しました: {AppConfig.GetUserConfigPath()}";
        RefreshAuxiliaryUi();
    }

    private void SelectOpenNetworkButton_Click(object sender, RoutedEventArgs e)
    {
        _statusStore.VsCodeUseHttpProxy = false;
    }

    private void SelectProxyNetworkButton_Click(object sender, RoutedEventArgs e)
    {
        _statusStore.VsCodeUseHttpProxy = true;
    }

    private void ApplyVsCodeNetworkSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        ShowVscodeSettingsResult(_statusStore.ApplyVsCodeNetworkSettings());
    }

    private void ReloadApplicationDetectionButton_Click(object sender, RoutedEventArgs e)
    {
        _statusStore.ReloadApplicationsFromConfig();
        RefreshAuxiliaryUi();

        var available = _statusStore.Applications.Where(app => app.IsAvailable).ToList();
        var unavailable = _statusStore.Applications.Where(app => !app.IsAvailable).ToList();

        _statusStore.Message = $"再検出しました（起動可 {available.Count} / 未検出 {unavailable.Count}）。";

        string detail;
        if (_statusStore.Applications.Count == 0)
        {
            detail = "検出対象のアプリケーションがありません。設定でアプリやパスを登録してください。";
        }
        else
        {
            var lines = new List<string>
            {
                $"起動可 {available.Count} 件 / 未検出 {unavailable.Count} 件"
            };
            if (available.Count > 0)
            {
                lines.Add("");
                lines.Add("◯ 起動可:");
                lines.AddRange(available.Select(app => $"　・{app.DisplayName}"));
            }

            if (unavailable.Count > 0)
            {
                lines.Add("");
                lines.Add("× 未検出（設定でパス／コマンドを指定してください）:");
                lines.AddRange(unavailable.Select(app => $"　・{app.DisplayName}（{app.StatusText}）"));
            }

            detail = string.Join(Environment.NewLine, lines);
        }

        ShowMaintenanceResult("再検出が完了しました", detail);
    }

    private void RepairPanelStateButton_Click(object sender, RoutedEventArgs e)
    {
        var result = _statusStore.RepairPanelState();
        _statusStore.Message = result.Summary;
        RefreshAuxiliaryUi();

        string title;
        string detail;
        if (!result.HasChanges)
        {
            title = "不整合は見つかりませんでした";
            detail = "スロットと保存パネルの保存情報を点検しましたが、修正が必要な不整合はありませんでした。";
        }
        else
        {
            title = $"{result.TotalChanges} 件の不整合を修正しました";
            detail = string.Join(
                Environment.NewLine,
                $"・スロット表示の補正: {result.NormalizedVisible} 件",
                $"・保存パネルの補正: {result.NormalizedStored} 件",
                $"・不完全な保存パネルの削除: {result.ClearedIncomplete} 件",
                $"・重複した保存パネルの削除: {result.ClearedDuplicates} 件");
        }

        ShowMaintenanceResult(title, detail);
    }

    private void ShowMaintenanceResult(string title, string detail)
    {
        MaintenanceResultTitleText.Text = title;
        MaintenanceResultDetailText.Text = detail;
        MaintenanceResultOverlay.Visibility = Visibility.Visible;
    }

    private void CloseMaintenanceResultButton_Click(object sender, RoutedEventArgs e)
    {
        MaintenanceResultOverlay.Visibility = Visibility.Collapsed;
    }

    private void ShowTodayLogButton_Click(object sender, RoutedEventArgs e)
    {
        LoadTodayLogIntoView();
        LogOverlay.Visibility = Visibility.Visible;
    }

    private void ReloadLogButton_Click(object sender, RoutedEventArgs e)
    {
        LoadTodayLogIntoView();
    }

    // 表示中の本日分ログをクリップボードへコピーする。リモートではクリップボード操作が
    // 一時的に失敗することがあるため、例外はログして握り、アプリは落とさない。
    private void CopyLogButton_Click(object sender, RoutedEventArgs e)
    {
        var text = LogContentTextBox.Text;
        if (string.IsNullOrEmpty(text))
        {
            _statusStore.Message = "コピーするログがありません。";
            return;
        }

        try
        {
            Clipboard.SetText(text);
            _statusStore.Message = "本日分のログをコピーしました。";
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            DiagnosticLog.Write(ex);
            _statusStore.Message = "クリップボードへコピーできませんでした。";
        }
    }

    private void CloseLogButton_Click(object sender, RoutedEventArgs e)
    {
        LogOverlay.Visibility = Visibility.Collapsed;
    }

    // panel.log を OS の関連付けで開く。関連付けが無い／リモートで開けない環境では
    // 保存フォルダをエクスプローラーで開く（さらに失敗してもメッセージだけ出してアプリは継続）。
    private void OpenLogFileButton_Click(object sender, RoutedEventArgs e)
    {
        var logPath = DiagnosticLog.FilePath;
        try
        {
            if (System.IO.File.Exists(logPath))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = logPath,
                    UseShellExecute = true
                });
                _statusStore.Message = $"ログを開きました: {logPath}";
                return;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            DiagnosticLog.Write(ex);
        }

        TryOpenLogFolder(logPath);
    }

    private void TryOpenLogFolder(string logPath)
    {
        var folder = System.IO.Path.GetDirectoryName(logPath);
        if (string.IsNullOrWhiteSpace(folder))
        {
            _statusStore.Message = "ログの保存場所を特定できませんでした。";
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = QuoteExplorerArgument(folder),
                UseShellExecute = false
            });
            _statusStore.Message = $"ログの保存フォルダを開きました: {folder}";
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            DiagnosticLog.Write(ex);
            _statusStore.Message = $"ログを開けませんでした。場所: {logPath}";
        }
    }

    // 本日分のログをオーバーレイの TextBox へ読み込む。末尾（最新）が見えるようキャレットを末尾へ。
    // 行数が多いと TextBox が重くなるうえ縦に伸びやすいので、直近 MaxDisplayedLogLines 行だけ表示する。
    private const int MaxDisplayedLogLines = 500;

    private void LoadTodayLogIntoView()
    {
        LogFilePathText.Text = DiagnosticLog.FilePath;
        var lines = DiagnosticLog.ReadTodayLines();
        if (lines.Count == 0)
        {
            LogContentTextBox.Text = "本日のログはまだありません。";
            LogContentTextBox.CaretIndex = 0;
            return;
        }

        var truncated = lines.Count > MaxDisplayedLogLines;
        var shown = truncated ? lines.Skip(lines.Count - MaxDisplayedLogLines).ToList() : lines;
        var body = string.Join(Environment.NewLine, shown);
        LogContentTextBox.Text = truncated
            ? $"（古い {lines.Count - MaxDisplayedLogLines} 行は省略。直近 {MaxDisplayedLogLines} 行を表示。全文は「ファイルを開く」から確認できます）"
                + Environment.NewLine + Environment.NewLine + body
            : body;
        LogContentTextBox.CaretIndex = LogContentTextBox.Text.Length;
        LogContentTextBox.ScrollToEnd();
    }

    private void CloseHelpButton_Click(object sender, RoutedEventArgs e)
    {
        HideHelpDialog();
    }

    private void HideHelpDialog()
    {
        HelpOverlay.Visibility = Visibility.Collapsed;
    }

    private void HideSettingsDialog()
    {
        HideAiHookGuide(restoreFocus: false);
        HideAiHookSettingsPreviewDialog();
        HideAiNotifyAnalysisDialog();
        SettingsOverlay.Visibility = Visibility.Collapsed;
    }

    private void SystemMonitorButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        SuppressFocusedSlotReassertForPanelInput();
        OpenSystemMonitorDialog();
    }

    private void RefreshSystemMonitorButton_Click(object sender, RoutedEventArgs e)
    {
        SuppressFocusedSlotReassertForPanelInput();
        RefreshSystemMonitorAll(forceFolderRecalculation: true);
    }

    private void CloseSystemMonitorButton_Click(object sender, RoutedEventArgs e)
    {
        HideSystemMonitorDialog();
    }

    private void SystemMonitorOpenFolderButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement { Tag: string targetPath } || string.IsNullOrWhiteSpace(targetPath))
        {
            return;
        }

        if (!System.IO.Directory.Exists(targetPath))
        {
            _statusStore.Message = $"フォルダが見つかりません: {targetPath}";
            return;
        }

        _statusStore.Message = TryOpenFolderInExplorer(targetPath)
            ? $"フォルダを開きました: {targetPath}"
            : $"フォルダを開けませんでした: {targetPath}";
    }

    private void SystemMonitorTimer_Tick(object? sender, EventArgs e)
    {
        if (SystemMonitorOverlay.Visibility != Visibility.Visible)
        {
            _systemMonitorTimer.Stop();
            return;
        }

        UpdateSystemMonitorFastMetrics();
    }

    private void OpenSystemMonitorDialog()
    {
        _expandedSystemMonitorFolderGroups.Clear();
        SystemMonitorOverlay.Visibility = Visibility.Visible;
        RefreshSystemMonitorAll(forceFolderRecalculation: true);
        StartDiskCleanupScan();
        _systemMonitorTimer.Start();
        CloseSystemMonitorDialogButton.Focus();
    }

    private void HideSystemMonitorDialog()
    {
        HideVscodeProcessRecoveryConfirmDialog();
        _systemMonitorTimer.Stop();
        CancelFolderSizeCalculation();
        HideDataFolderAnalysisDialog();
        HideDiskCleanupDialog();
        CancelDiskCleanupScan();
        SystemMonitorOverlay.Visibility = Visibility.Collapsed;
    }

    private void CancelFolderSizeCalculation()
    {
        _folderSizeCalculationCancellation?.Cancel();
        _folderSizeCalculationCancellation?.Dispose();
        _folderSizeCalculationCancellation = null;
    }

    private void RefreshSystemMonitorAll(bool forceFolderRecalculation)
    {
        UpdateSystemMonitorFastMetrics();
        if (forceFolderRecalculation)
        {
            StartFolderUsageCalculation();
        }
    }

    private void UpdateSystemMonitorFastMetrics()
    {
        try
        {
            var activeWindowCount = _statusStore.Slots.Count(slot => slot.WindowHandle != IntPtr.Zero);
            var snapshot = _systemMonitorService.CaptureSystemResources(activeWindowCount);
            SystemMonitorMemoryPercentText.Text = snapshot.MemoryUsagePercentText;
            SystemMonitorMemoryPercentText.Foreground = snapshot.MemoryBarBrush;
            SystemMonitorMemoryProgressBar.Value = snapshot.MemoryUsagePercent;
            SystemMonitorMemoryProgressBar.Foreground = snapshot.MemoryBarBrush;
            SystemMonitorMemorySummaryText.Text = $"{snapshot.MemoryDetailText}（{snapshot.MemoryAvailableText}）";

            SystemMonitorCpuPercentText.Text = snapshot.CpuUsageText;
            SystemMonitorCpuPercentText.Foreground = snapshot.CpuBarBrush;
            SystemMonitorCpuProgressBar.Value = snapshot.CpuUsagePercent;
            SystemMonitorCpuProgressBar.Foreground = snapshot.CpuBarBrush;
            SystemMonitorCpuSummaryText.Text = snapshot.CpuDetailText;

            var pagefileAssessment = UpdatePagefileSummary(snapshot.MemoryUsagePercent);

            var drives = _systemMonitorService.GetDriveUsages();
            SystemMonitorDrivesItemsControl.ItemsSource = drives;
            SystemMonitorStatusText.Text = $"メモリ・CPU・各ドライブ・各フォルダの使用状況（更新: {DateTime.Now:HH:mm:ss}）";
            ApplySystemHealth(SystemMonitorService.EvaluateHealth(
                snapshot.CpuUsagePercent,
                snapshot.MemoryUsagePercent,
                drives,
                pagefileAssessment));
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write(ex);
        }
    }

    // メモリ使用量カードの下に pagefile.sys のディスク使用量を 1 行で出す。
    // 警告文は同じ更新で取得した物理メモリ使用率で判定し、緑の間は表示しない。
    private PagefileAssessment UpdatePagefileSummary(double memoryUsagePercent)
    {
        var snapshot = _systemMonitorService.CapturePagefile();
        var assessment = SystemMonitorService.AssessPagefile(snapshot, memoryUsagePercent);
        var growthText = snapshot.GrowthSinceHubStartBytes is long growth && growth > 0
            ? $"ハブ起動後 +{SystemMonitorService.FormatBytes(growth)}"
            : "増加なし";
        SystemMonitorPagefileText.Text = snapshot.Settings.Mode == PagefileManagementMode.None
            ? "ページファイル なし"
            : $"ページファイル {SystemMonitorService.FormatBytes(snapshot.PagefileAllocatedBytes)}（{growthText}）";

        var headroomBytes = snapshot.CommitLimitBytes > snapshot.CommittedBytes
            ? (long)(snapshot.CommitLimitBytes - snapshot.CommittedBytes)
            : 0L;
        SystemMonitorPagefileText.ToolTip =
            "pagefile.sys がディスク上で使っている容量です。設定と使用状況に応じて Windows が拡張する場合があります。"
            + $"{Environment.NewLine}設定: {SystemMonitorService.DescribePagefileSettings(snapshot.Settings)}"
            + $"{Environment.NewLine}メモリ確保量（コミット）{SystemMonitorService.FormatBytes((long)snapshot.CommittedBytes)} / 上限 {SystemMonitorService.FormatBytes((long)snapshot.CommitLimitBytes)}（上限まで {SystemMonitorService.FormatBytes(headroomBytes)}）"
            + $"{Environment.NewLine}コミットは物理メモリ使用量とは別の値です。警告色は物理メモリ使用率に合わせています。";

        var showWarning = assessment.Level != PagefileAssessmentLevel.Normal;
        SystemMonitorPagefileWarningText.Visibility = showWarning ? Visibility.Visible : Visibility.Collapsed;
        SystemMonitorPagefileWarningText.Text = showWarning ? assessment.HintText : string.Empty;
        SystemMonitorPagefileWarningText.Foreground = SystemMonitorService.GetAssessmentBrush(assessment.Level);
        return assessment;
    }

    private void StartFolderUsageCalculation()
    {
        CancelFolderSizeCalculation();

        var items = _systemMonitorService.BuildFolderUsageItems(
            _statusStore.Slots,
            _statusStore.StoredPanels,
            _statusStore.Config);
        _currentFolderUsageItems = items;
        SystemMonitorFoldersItemsControl.ItemsSource = CreateGroupedFolderUsageView(items);

        var targets = items.Where(item => item.IsCalculating && !string.IsNullOrWhiteSpace(item.FolderPath)).ToList();
        if (targets.Count == 0)
        {
            SystemMonitorFolderStatusText.Text = "計測対象のフォルダはありません";
            return;
        }

        SystemMonitorFolderStatusText.Text = $"計測中 (0/{targets.Count})...";
        var cancellation = new CancellationTokenSource();
        _folderSizeCalculationCancellation = cancellation;
        var token = cancellation.Token;

        _ = CalculateAsync();

        async Task CalculateAsync()
        {
            var completed = 0;
            var unavailable = 0;
            try
            {
                await SystemMonitorService.MeasureFolderUsagesAsync(targets, async (item, result) =>
                {
                    await Dispatcher.InvokeAsync(() =>
                    {
                        if (token.IsCancellationRequested || !ReferenceEquals(_currentFolderUsageItems, items))
                        {
                            return;
                        }

                        if (result.SizeBytes is long sizeBytes)
                        {
                            if (result.DriveTotalBytes is long driveTotal)
                            {
                                item.ApplyDriveUsage(sizeBytes, driveTotal, SystemMonitorService.FormatBytes(sizeBytes));
                            }
                            else
                            {
                                item.ApplyMeasuredSize(sizeBytes, result.FileCount, SystemMonitorService.FormatBytes(sizeBytes));
                            }
                        }
                        else
                        {
                            item.ApplyUnavailable(result.UnavailableReason ?? "計測不可");
                            unavailable++;
                        }

                        SystemMonitorService.UpdateRelativeFolderRatios(items);
                        completed++;
                        var totalBytes = SystemMonitorService.SumWithoutNestedDuplicates(items);
                        SystemMonitorFolderStatusText.Text = completed < targets.Count
                            ? $"計測中 ({completed}/{targets.Count})..."
                            : unavailable > 0
                                ? $"完了 {completed} 件（スキップ・計測不可 {unavailable} 件）"
                                : $"全 {completed} 件 計測完了（フォルダ計 {SystemMonitorService.FormatBytes(totalBytes)}）";
                    }, DispatcherPriority.Background);
                }, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // 閉じる/再計測によるキャンセル。古い結果を新しい一覧へ反映しない。
            }
            catch (Exception ex)
            {
                DiagnosticLog.Write(ex);
                if (!token.IsCancellationRequested && ReferenceEquals(_currentFolderUsageItems, items))
                {
                    foreach (var item in targets.Where(item => item.IsCalculating))
                    {
                        item.ApplyUnavailable("計測不可");
                    }

                    SystemMonitorFolderStatusText.Text = "計測終了（一部を取得できませんでした）";
                }
            }
        }
    }

    // 一覧は表 → 控え → アプリ → AI エージェントの順に作られるため、その出現順のまま枠でまとめる。
    private static System.ComponentModel.ICollectionView CreateGroupedFolderUsageView(IReadOnlyList<FolderUsageItem> items)
    {
        var view = new System.Windows.Data.ListCollectionView(items.ToList());
        view.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(FolderUsageItem.GroupTitle)));
        return view;
    }

    private void SystemMonitorFolderExpander_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is Expander { Tag: string group } expander)
        {
            expander.IsExpanded = _expandedSystemMonitorFolderGroups.Contains(group);
        }
    }

    private void SystemMonitorFolderExpander_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is not Expander { Tag: string group } expander || !ReferenceEquals(e.OriginalSource, expander))
        {
            return;
        }

        if (expander.IsExpanded)
        {
            _expandedSystemMonitorFolderGroups.Add(group);
        }
        else
        {
            _expandedSystemMonitorFolderGroups.Remove(group);
        }
        e.Handled = true;
    }

    private void OpenDiskCleanupButton_Click(object sender, RoutedEventArgs e)
    {
        SuppressFocusedSlotReassertForPanelInput();
        _lastDiskCleanupResultText = null;
        DiskCleanupOverlay.Visibility = Visibility.Visible;
        if (_diskCleanupScan is not null)
        {
            ApplyDiskCleanupScan(_diskCleanupScan);
        }

        // 一覧を開いた時点の状態（Copilot CLI の起動有無など）で選び直せるよう再スキャンする。
        StartDiskCleanupScan();
        CloseDiskCleanupDialogButton.Focus();
    }

    private void RescanDiskCleanupButton_Click(object sender, RoutedEventArgs e)
    {
        SuppressFocusedSlotReassertForPanelInput();
        _lastDiskCleanupResultText = null;
        StartDiskCleanupScan();
    }

    private void CloseDiskCleanupButton_Click(object sender, RoutedEventArgs e)
    {
        HideDiskCleanupDialog();
    }

    private void DiskCleanupCandidateCheckBox_Click(object sender, RoutedEventArgs e)
    {
        UpdateDiskCleanupSelection();
    }

    private void DeleteDiskCleanupButton_Click(object sender, RoutedEventArgs e)
    {
        SuppressFocusedSlotReassertForPanelInput();
        var selected = GetSelectedDiskCleanupCandidates();
        if (selected.Count == 0 || _isDiskCleanupRunning)
        {
            return;
        }

        _pendingDiskCleanup = selected;
        var totalBytes = selected.Sum(candidate => candidate.SizeBytes);
        DiskCleanupConfirmMessageText.Text = $"{selected.Count} 件・{SystemMonitorService.FormatBytes(totalBytes)} を削除して空き容量に戻します。";
        DiskCleanupConfirmDetailText.Text = string.Join(
            Environment.NewLine,
            selected.Select(candidate =>
                $"[{candidate.SafetyText}] {GetDiskCleanupCategoryLabel(candidate.Category)}: {candidate.Title}（{candidate.SizeText}）"));
        DiskCleanupConfirmOverlay.Visibility = Visibility.Visible;
        CancelDiskCleanupConfirmButton.Focus();
    }

    private void CancelDiskCleanupConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        HideDiskCleanupConfirmDialog();
    }

    private async void ConfirmDiskCleanupButton_Click(object sender, RoutedEventArgs e)
    {
        var targets = _pendingDiskCleanup;
        HideDiskCleanupConfirmDialog();
        if (targets.Count == 0)
        {
            return;
        }

        await RunDiskCleanupAsync(targets);
    }

    private void HideDiskCleanupDialog()
    {
        HideDiskCleanupConfirmDialog();
        DiskCleanupOverlay.Visibility = Visibility.Collapsed;
    }

    private void HideDiskCleanupConfirmDialog()
    {
        _pendingDiskCleanup = [];
        DiskCleanupConfirmOverlay.Visibility = Visibility.Collapsed;
    }

    private void CancelDiskCleanupScan()
    {
        _diskCleanupScanCancellation?.Cancel();
        _diskCleanupScanCancellation?.Dispose();
        _diskCleanupScanCancellation = null;
    }

    private void StartDiskCleanupScan()
    {
        CancelDiskCleanupScan();
        var cancellation = new CancellationTokenSource();
        _diskCleanupScanCancellation = cancellation;
        var token = cancellation.Token;

        DiskCleanupEntrySummaryText.Text = "削除できる候補を確認しています...";
        DiskCleanupStatusText.Text = "削除できる候補を確認しています...";
        RescanDiskCleanupButton.IsEnabled = false;
        _ = ScanAsync();

        async Task ScanAsync()
        {
            try
            {
                var result = await Task.Run(() => _diskCleanupService.Scan(token), token);
                if (token.IsCancellationRequested)
                {
                    return;
                }

                _diskCleanupScan = result;
                ApplyDiskCleanupScan(result);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // 閉じる/再スキャンによるキャンセル。
            }
            catch (Exception ex)
            {
                DiagnosticLog.Write(ex);
                if (!token.IsCancellationRequested)
                {
                    DiskCleanupEntrySummaryText.Text = "削除できる候補を確認できませんでした。";
                    DiskCleanupStatusText.Text = "削除できる候補を確認できませんでした。再スキャンしてください。";
                }
            }
            finally
            {
                if (!token.IsCancellationRequested)
                {
                    RescanDiskCleanupButton.IsEnabled = !_isDiskCleanupRunning;
                }
            }
        }
    }

    private void ApplyDiskCleanupScan(DiskCleanupScanResult result)
    {
        var deletableBytes = result.DeletableBytes;
        DiskCleanupEntrySummaryText.Text = deletableBytes > 0
            ? $"削除できる候補: {SystemMonitorService.FormatBytes(deletableBytes)}（うち「安全」{SystemMonitorService.FormatBytes(result.SafeBytes)}）。\nCopilot CLI の旧バージョンと Temp の古いインストーラーです。"
            : "現在、削除できる候補はありません。";

        DiskCleanupCopilotItemsControl.ItemsSource = result.CopilotCandidates;
        DiskCleanupTempItemsControl.ItemsSource = result.TempCandidates;
        DiskCleanupCopilotSummaryText.Text = result.HasCopilotPackageRoot
            ? FormatDiskCleanupGroupSummary(result.CopilotCandidates)
            : "Copilot CLI のデータなし";
        DiskCleanupTempSummaryText.Text = result.TempCandidates.Count > 0
            ? FormatDiskCleanupGroupSummary(result.TempCandidates)
            : "対象なし";
        DiskCleanupCopilotNoteText.Text = result.IsCopilotRunning
            ? "Copilot CLI の実行中は旧バージョンも保持します（実行中のセッションが使っている可能性があるため）。すべての Copilot CLI を終了してから「再スキャン」すると削除できます。"
            : "自動更新のたびに約 200 MB の旧版が %USERPROFILE%\\.copilot\\pkg に残ります。最新版は残し、設定やセッション履歴には触れません。";
        DiskCleanupCopilotNoteText.Foreground = result.IsCopilotRunning
            ? SystemMonitorService.GetAssessmentBrush(PagefileAssessmentLevel.Warning)
            : (Brush)FindResource("MutedTextBrush");

        var scanText = deletableBytes > 0
            ? $"削除できる候補 {SystemMonitorService.FormatBytes(deletableBytes)}（確認: {DateTime.Now:HH:mm:ss}）"
            : $"削除できる候補はありません（確認: {DateTime.Now:HH:mm:ss}）";
        DiskCleanupStatusText.Text = string.IsNullOrWhiteSpace(_lastDiskCleanupResultText)
            ? scanText
            : $"{_lastDiskCleanupResultText} {scanText}";
        UpdateDiskCleanupSelection();
    }

    private static string FormatDiskCleanupGroupSummary(IReadOnlyList<DiskCleanupCandidate> candidates)
    {
        var deletable = candidates.Where(candidate => candidate.CanDelete).ToList();
        return deletable.Count > 0
            ? $"削除可 {deletable.Count} 件 / {SystemMonitorService.FormatBytes(deletable.Sum(candidate => candidate.SizeBytes))}"
            : "削除できる項目なし";
    }

    private static string GetDiskCleanupCategoryLabel(DiskCleanupCategory category) => category switch
    {
        DiskCleanupCategory.CopilotCliVersion => "Copilot CLI",
        _ => "Temp"
    };

    private List<DiskCleanupCandidate> GetSelectedDiskCleanupCandidates()
    {
        return _diskCleanupScan?.All
            .Where(candidate => candidate.IsSelected && candidate.CanDelete)
            .ToList() ?? [];
    }

    private void UpdateDiskCleanupSelection()
    {
        var selected = GetSelectedDiskCleanupCandidates();
        var totalBytes = selected.Sum(candidate => candidate.SizeBytes);
        DiskCleanupSelectionText.Text = selected.Count > 0
            ? $"選択中: {selected.Count} 件 / {SystemMonitorService.FormatBytes(totalBytes)}"
            : "選択中: 0 件";
        DeleteDiskCleanupButton.IsEnabled = selected.Count > 0 && !_isDiskCleanupRunning;
    }

    private async Task RunDiskCleanupAsync(IReadOnlyList<DiskCleanupCandidate> targets)
    {
        if (_isDiskCleanupRunning)
        {
            return;
        }

        _isDiskCleanupRunning = true;
        DeleteDiskCleanupButton.IsEnabled = false;
        RescanDiskCleanupButton.IsEnabled = false;
        DiskCleanupStatusText.Text = $"{targets.Count} 件を削除しています...";
        try
        {
            var result = await Task.Run(() => _diskCleanupService.Delete(targets));
            var reclaimedText = SystemMonitorService.FormatBytes(result.ReclaimedBytes);
            _lastDiskCleanupResultText = result.SkippedCount > 0
                ? $"{reclaimedText} を削除しました（使用中などで {result.SkippedCount} 件をスキップ）。"
                : $"{reclaimedText} を削除しました（{result.DeletedCount} 件）。";
            DiagnosticLog.Write(
                $"Disk cleanup finished: deleted={result.DeletedCount}, skipped={result.SkippedCount}, reclaimed={result.ReclaimedBytes} bytes.");
            _statusStore.Message = $"ディスク整理: {_lastDiskCleanupResultText}";
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write(ex);
            _lastDiskCleanupResultText = "削除中にエラーが発生しました。一部の項目が残っている可能性があります。";
        }
        finally
        {
            _isDiskCleanupRunning = false;
        }

        // 空いた容量をドライブ・フォルダ表示にも反映する。
        if (SystemMonitorOverlay.Visibility == Visibility.Visible)
        {
            RefreshSystemMonitorAll(forceFolderRecalculation: true);
        }

        StartDiskCleanupScan();
    }

    private void CompactSlotButton_Click(object sender, RoutedEventArgs e)
    {
        if (_suppressSlotCardMouseUpAfterPickerDismiss)
        {
            _suppressSlotCardMouseUpAfterPickerDismiss = false;
            return;
        }

        if (_isBusy || IsSlotFocusSuppressedByDrag() || sender is not FrameworkElement { Tag: WindowSlot slot })
        {
            return;
        }

        if (IsStoredAssignArmed)
        {
            ShowSelectedStoredPanelInSlot(slot);
            return;
        }

        HandleCompactSlotToggle(slot);
    }

    /// <summary>
    /// 縮小モードのカード内にある起動/終了トグル。カード本体の Button に Click が
    /// バブリングしてフォーカス切替まで走るのを防ぐため、ここで Handled にしてから
    /// 標準モードと同じ SlotMainActionButton_Click に委譲する。
    /// </summary>
    private void CompactSlotPowerButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;

        if (_isBusy || sender is not FrameworkElement { Tag: WindowSlot })
        {
            return;
        }

        SlotMainActionButton_Click(sender, e);
    }

    private async void CompactSlotIdeToggleButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;

        if (_isBusy || sender is not Button { Tag: WindowSlot slot })
        {
            return;
        }

        await SelectSlotWorkspaceApplicationAsync(slot, slot.CompactIdeToggleTargetApplicationId);
    }

    private void MicroSlotButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || IsSlotFocusSuppressedByDrag() || sender is not FrameworkElement { Tag: WindowSlot slot })
        {
            return;
        }

        HandleCompactSlotToggle(slot);
    }

    private void MicroVisibilityButton_Click(object sender, RoutedEventArgs e)
    {
        ToggleVisibilityButton_Click(sender, e);
    }

    private void CompactVisibilityButton_Click(object sender, RoutedEventArgs e)
    {
        ToggleVisibilityButton_Click(sender, e);
    }

    private void HandleCompactSlotToggle(WindowSlot slot)
    {
        ActivatePanelWindow();

        if (slot.IsFocused)
        {
            ToggleSlotFocus(slot);
            return;
        }

        ToggleSlotFocus(slot);
    }

    private void SaveSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        _statusStore.SaveCurrentSettings();
        _statusStore.Message = "設定を保存しました。";
        PanelStateActionStatusText.Text = "スロットと控えを保存しました。";
        PanelStateActionStatusText.Visibility = Visibility.Visible;
    }

    private async void LoadSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        PanelStateActionStatusText.Text = "保存ファイルを読み込んでいます。";
        PanelStateActionStatusText.Visibility = Visibility.Visible;
        _statusStore.LoadSavedSettings();
        await RefreshSlotsAsync(allowDuringBusy: true);
        _statusStore.Message = "設定を読み込みました。";
        PanelStateActionStatusText.Text = "保存済みのスロットと控えを読み込みました。";
    }

    private void CloseAllButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        SuppressFocusedSlotReassertForPanelInput();

        var closeTargets = CountCloseAllTargets();
        if (closeTargets == 0)
        {
            _statusStore.Message = "閉じる管理中ウィンドウがありません。";
            RefreshAuxiliaryUi();
            return;
        }

        CloseAllConfirmCountText.Text = $"{closeTargets}個の管理中ウィンドウを閉じます。";
        CloseAllConfirmOverlay.Visibility = Visibility.Visible;
        CancelCloseAllButton.Focus();
    }

    private int CountCloseAllTargets() => _statusStore.Slots.Count(slot => slot.WindowHandle != IntPtr.Zero);

    // 極小表示・縮小表示（中央「非／表」ボタンの右クリックメニュー）からの「すべて閉じる」。
    // 極小表示では本体が cloak 中、縮小表示では本体がスリム寸法で標準の CloseAllConfirmOverlay が収まらないため、
    // 終了確認と同じ単独カードで確認する。
    private void RequestCloseAllFromMicroDial()
    {
        if (_isBusy)
        {
            return;
        }

        SuppressFocusedSlotReassertForPanelInput();
        var closeTargets = CountCloseAllTargets();
        if (closeTargets == 0)
        {
            _statusStore.Message = "閉じる管理中ウィンドウがありません。";
            RefreshAuxiliaryUi();
            return;
        }

        if (_standaloneCloseAllConfirmWindow is { } existing)
        {
            existing.FocusDefaultButton();
            return;
        }

        var (anchorRectPx, workAreaPx) = GetExitConfirmAnchorAndWorkArea();
        var dialog = new AppExitConfirmWindow(
            anchorRectPx,
            workAreaPx,
            onConfirmed: async () =>
            {
                _standaloneCloseAllConfirmWindow = null;
                await CloseAllManagedWindowsAsync();
            },
            onCanceled: () =>
            {
                _standaloneCloseAllConfirmWindow = null;
                ScheduleFocusedSlotReassert();
            },
            AppExitConfirmWindow.ConfirmCardContent.CloseAll(closeTargets));
        _standaloneCloseAllConfirmWindow = dialog;
        dialog.Show();
    }

    private void CloseStandaloneCloseAllConfirmDialog()
    {
        if (_standaloneCloseAllConfirmWindow is not { } dialog)
        {
            return;
        }

        _standaloneCloseAllConfirmWindow = null;
        dialog.CloseSilently();
    }

    private async void ConfirmCloseAllButton_Click(object sender, RoutedEventArgs e)
    {
        HideCloseAllConfirmDialog();
        await CloseAllManagedWindowsAsync();
    }

    private void CancelCloseAllButton_Click(object sender, RoutedEventArgs e)
    {
        HideCloseAllConfirmDialog();
    }

    private async Task CloseAllManagedWindowsAsync()
    {
        if (_isBusy)
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            var closeTargets = _statusStore.Slots
                .Where(slot => slot.WindowHandle != IntPtr.Zero)
                .ToList();
            if (closeTargets.Count == 0)
            {
                _statusStore.Message = "閉じる管理中ウィンドウがありません。";
                RefreshAuxiliaryUi();
                return;
            }

            var results = await ExecuteStagedCloseAsync(
                closeTargets,
                saveSettingsBeforeClose: true,
                clearAllFocus: true);

            var closed = results.Count(item => item.Result.Succeeded);
            var notClosed = closeTargets.Count - closed;
            _statusStore.Message = notClosed == 0
                ? $"{closed}個の管理中ウィンドウを閉じて設定を保存しました。"
                : $"{closed}個を閉じました。{notClosed}個は終了を確認できなかったため管理を継続します。";
            RefreshAuxiliaryUi();
        });
    }

    private void SlotCard_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_suppressSlotCardMouseUpAfterPickerDismiss)
        {
            _suppressSlotCardMouseUpAfterPickerDismiss = false;
            e.Handled = true;
            return;
        }

        if (sender is not FrameworkElement { Tag: WindowSlot slot })
        {
            return;
        }

        if (IsSlotFocusSuppressedByDrag())
        {
            e.Handled = true;
            return;
        }

        if (IsInteractiveCardChild(e.OriginalSource as DependencyObject, sender as DependencyObject))
        {
            return;
        }

        ToggleSlotFocus(slot);
    }

    private void SlotCard_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = e.GetPosition(null);
        _slotCardDragStartedOnInteractiveChild = IsInteractiveCardChild(
            e.OriginalSource as DependencyObject,
            sender as DependencyObject);
    }

    private void SlotCard_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_isBusy || e.LeftButton != MouseButtonState.Pressed || IsSlotFocusSuppressedByDrag())
        {
            return;
        }

        if (_slotCardDragStartedOnInteractiveChild
            || IsInteractiveCardChild(e.OriginalSource as DependencyObject, sender as DependencyObject))
        {
            return;
        }

        var diff = _dragStartPoint - e.GetPosition(null);
        if (Math.Abs(diff.X) <= SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(diff.Y) <= SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        if (sender is not FrameworkElement { Tag: WindowSlot slot })
        {
            return;
        }

        var dragData = new DataObject("WindowSlot", slot);
        BeginCardDragDrop();
        try
        {
            DragDrop.DoDragDrop((DependencyObject)sender, dragData, DragDropEffects.Move);
        }
        finally
        {
            EndCardDragDrop();
        }

        e.Handled = true;
    }

    private void SlotCard_DragEnter(object sender, DragEventArgs e)
    {
        if (!CanDropOnSlotCard(sender, e))
        {
            ClearAllCardDragDropHighlights();
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        SetSlotCardDropHighlight(sender, true);
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
    }

    private void SlotCard_DragLeave(object sender, DragEventArgs e)
    {
        // Preview で受けているので、カードの中の子要素の間を移るときにも来る。外へ出たときだけ光を消す。
        if (IsDragPointInside(sender, e))
        {
            return;
        }

        SetSlotCardDropHighlight(sender, false);
    }

    private void SlotCard_DragOver(object sender, DragEventArgs e)
    {
        var canDrop = CanDropOnSlotCard(sender, e);
        e.Effects = canDrop
            ? DragDropEffects.Move
            : DragDropEffects.None;
        if (canDrop)
        {
            SetSlotCardDropHighlight(sender, true);
        }
        else
        {
            ClearAllCardDragDropHighlights();
        }

        e.Handled = true;
    }

    // スロット同士の入れ替えに加えて、控えカード（控え一覧のタイル）をスロットへ落とした
    // 場合も受け付ける。後者は A〜D ボタンを押したのと同じ「控えを表示」になる。
    private bool CanDropOnSlotCard(object sender, DragEventArgs e)
    {
        if (_isBusy || (sender as FrameworkElement)?.Tag is not WindowSlot targetSlot)
        {
            return false;
        }

        if (e.Data.GetData("StoredPanelSlot") is StoredPanelSlot storedPanel)
        {
            return storedPanel.HasContent;
        }

        return e.Data.GetData("WindowSlot") is WindowSlot sourceSlot && !ReferenceEquals(sourceSlot, targetSlot);
    }

    private async void SlotCard_Drop(object sender, DragEventArgs e)
    {
        ClearAllCardDragDropHighlights();

        if (!_isBusy
            && e.Data.GetData("StoredPanelSlot") is StoredPanelSlot droppedStoredPanel
            && (sender as FrameworkElement)?.Tag is WindowSlot storedDropTarget)
        {
            e.Handled = true;
            await ShowStoredPanelFromOverviewAsync(droppedStoredPanel, storedDropTarget);
            return;
        }

        if (_isBusy || !e.Data.GetDataPresent("WindowSlot"))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var sourceSlot = e.Data.GetData("WindowSlot") as WindowSlot;
        var targetSlot = (sender as FrameworkElement)?.Tag as WindowSlot;

        if (sourceSlot is null || targetSlot is null || ReferenceEquals(sourceSlot, targetSlot))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        _statusStore.SwapSlotContents(sourceSlot, targetSlot);
        UpdateDisplayBadges();
        _statusStore.Message = $"スロット{sourceSlot.Name}とスロット{targetSlot.Name}のカードを入れ替えました。";
        RefreshAuxiliaryUi();
        e.Handled = true;

        if (_areWindowsHidden)
        {
            return;
        }

        try
        {
            await ArrangeSlotsAfterPanelStateChangeWithSettlingAsync();
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write(ex);
        }
    }

    private void SetSlotCardDropHighlight(object sender, bool isHighlighted)
    {
        if (sender is not FrameworkElement element)
        {
            return;
        }

        if (isHighlighted)
        {
            // 同時に 2 枚以上が光らないよう、別の要素に付いているドロップ枠を先にすべて消す。
            if (!ReferenceEquals(_highlightedSlotCard, element))
            {
                ClearAllCardDragDropHighlights();
            }
            else
            {
                ClearStoredOverviewTileDropHighlight();
                ClearTrackedStoredPanelTabDropHighlight();
            }

            _highlightedSlotCard = element;
        }
        else if (ReferenceEquals(_highlightedSlotCard, element))
        {
            _highlightedSlotCard = null;
        }

        ApplySlotCardDropHighlightVisual(element, isHighlighted);
    }

    private void ApplySlotCardDropHighlightVisual(FrameworkElement element, bool isHighlighted)
    {
        if (element is Border border)
        {
            // フォーカス枠の Binding を維持したまま、ドラッグ中だけ色を変える。
            var brush = isHighlighted
                ? (Brush)FindResource("AccentBrush")
                : (border.Tag as WindowSlot)?.FocusFrameBrush ?? Brushes.Transparent;
            border.SetCurrentValue(Border.BorderBrushProperty, brush);
        }
        else if (element is Button button)
        {
            // 縮小・極小カードは Button テンプレート内部に枠があるため、外側に光彩を出す。
            if (isHighlighted)
            {
                button.Effect = new DropShadowEffect
                {
                    Color = Color.FromRgb(69, 212, 131),
                    BlurRadius = 14,
                    ShadowDepth = 0,
                    Opacity = 0.8
                };
            }
            else
            {
                button.ClearValue(UIElement.EffectProperty);
            }
        }
    }

    private void StoredPanelCard_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = e.GetPosition(null);
    }

    private void StoredPanelCard_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || IsSlotFocusSuppressedByDrag())
        {
            return;
        }

        if (IsInteractiveCardChild(e.OriginalSource as DependencyObject))
        {
            return;
        }

        var diff = _dragStartPoint - e.GetPosition(null);
        if (Math.Abs(diff.X) <= SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(diff.Y) <= SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        if (sender is not FrameworkElement { Tag: StoredPanelSlot storedPanel } || !storedPanel.HasContent)
        {
            return;
        }

        var dragData = new DataObject("StoredPanelSlot", storedPanel);
        BeginCardDragDrop();
        try
        {
            DragDrop.DoDragDrop((DependencyObject)sender, dragData, DragDropEffects.Move);
        }
        finally
        {
            EndCardDragDrop();
        }

        e.Handled = true;
    }

    private void BeginCardDragDrop()
    {
        CancelInlineTitleClick();
        ClearAllCardDragDropHighlights();
        _isCardDragDropInProgress = true;
        _suppressSlotFocusFromDragUntil = DateTimeOffset.UtcNow + DragDropFocusSuppressWindow;
        SuppressFocusedSlotReassertForPanelInput();
    }

    private void EndCardDragDrop()
    {
        ClearAllCardDragDropHighlights();
        _isCardDragDropInProgress = false;
        _suppressSlotFocusFromDragUntil = DateTimeOffset.UtcNow + DragDropFocusSuppressWindow;
    }

    private void ClearAllCardDragDropHighlights()
    {
        ClearStoredOverviewTileDropHighlight();
        ClearSlotCardDropHighlight();
        ClearTrackedStoredPanelTabDropHighlight();
    }

    private void ClearStoredOverviewTileDropHighlight()
    {
        if (_dropTargetOverviewStoredPanel is not { } storedPanel)
        {
            return;
        }

        _dropTargetOverviewStoredPanel = null;
        storedPanel.IsDropTarget = false;
    }

    private void ClearSlotCardDropHighlight()
    {
        if (_highlightedSlotCard is not { } element)
        {
            return;
        }

        _highlightedSlotCard = null;
        ApplySlotCardDropHighlightVisual(element, isHighlighted: false);
    }

    private void ClearTrackedStoredPanelTabDropHighlight()
    {
        if (_highlightedStoredPanelTab is not { } control)
        {
            return;
        }

        _highlightedStoredPanelTab = null;
        ClearStoredPanelTabDragHighlight(control);
    }

    private bool IsSlotFocusSuppressedByDrag()
    {
        return _isCardDragDropInProgress
            || DateTimeOffset.UtcNow < _suppressSlotFocusFromDragUntil;
    }

    private void StoredPanelTab_DragEnter(object sender, DragEventArgs e)
    {
        if (sender is not FrameworkElement element || !e.Data.GetDataPresent("StoredPanelSlot"))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var sourcePanel = e.Data.GetData("StoredPanelSlot") as StoredPanelSlot;
        var targetPage = element.DataContext as StoredPanelPage;
        if (sourcePanel is null || targetPage is null || targetPage.Slots.Contains(sourcePanel))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        _statusStore.SelectStoredPanelPage(targetPage);
        ClearAllCardDragDropHighlights();
        if (sender is Control control)
        {
            control.BorderBrush = (SolidColorBrush)FindResource("AccentBrush");
            control.Background = (SolidColorBrush)FindResource("AccentDarkBrush");
            _highlightedStoredPanelTab = control;
        }

        e.Handled = true;
    }

    private void StoredPanelTab_DragLeave(object sender, DragEventArgs e)
    {
        if (ReferenceEquals(_highlightedStoredPanelTab, sender))
        {
            _highlightedStoredPanelTab = null;
        }

        ClearStoredPanelTabDragHighlight(sender);
    }

    private void StoredPanelTab_DragOver(object sender, DragEventArgs e)
    {
        var sourcePanel = e.Data.GetData("StoredPanelSlot") as StoredPanelSlot;
        var targetPage = (sender as FrameworkElement)?.DataContext as StoredPanelPage;
        e.Effects = sourcePanel is not null
            && targetPage is not null
            && !targetPage.Slots.Contains(sourcePanel)
            ? DragDropEffects.Move
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void StoredPanelTab_Drop(object sender, DragEventArgs e)
    {
        ClearAllCardDragDropHighlights();
        ClearStoredPanelTabDragHighlight(sender);

        var sourcePanel = e.Data.GetData("StoredPanelSlot") as StoredPanelSlot;
        var targetPage = (sender as FrameworkElement)?.DataContext as StoredPanelPage;
        if (sourcePanel is null || targetPage is null)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        _statusStore.SelectStoredPanelPage(targetPage);
        var sourceLabel = sourcePanel.Label;
        if (_statusStore.TryMoveStoredPanelToPage(sourcePanel, targetPage, out var targetPanel, out var swapped)
            && targetPanel is not null)
        {
            var destinationLabel = _statusStore.FormatStoredDestinationLabel(targetPanel);
            _statusStore.Message = swapped
                ? $"{sourceLabel}を{destinationLabel}へ移動し、元の内容と入れ替えました。"
                : $"{sourceLabel}を{destinationLabel}へ移動しました。";
            RefreshAuxiliaryUi();
        }

        e.Handled = true;
    }

    // 控え一覧の区切り線をダブルクリックしたら、その場で名前を編集する。
    private void StoredOverviewDivider_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2
            || _isBusy
            || (sender as FrameworkElement)?.DataContext is not StoredPanelPage page
            || FindAncestorOrSelf<TextBox>(e.OriginalSource as DependencyObject) is { IsVisible: true })
        {
            return;
        }

        BeginStoredPanelPageHeaderEdit(page);
        e.Handled = true;
    }

    // 区切り線の名前の変更（区切り線が無ければ、名前付きで引く）。入力は本体パネルのダイアログで行う。
    private void BeginStoredPanelPageHeaderEdit(StoredPanelPage page)
    {
        ShowStoredDividerRenameDialog(page);
    }

    private static void ClearStoredPanelTabDragHighlight(object sender)
    {
        if (sender is not Control control)
        {
            return;
        }

        control.ClearValue(Control.BackgroundProperty);
        control.ClearValue(Control.BorderBrushProperty);
    }

    private async void ToggleSlotFocus(WindowSlot slot)
    {
        ReconcileExternalWindowFocus();
        _windowFocusSynchronizer.Observe(_statusStore.Slots);
        _externalFocusTileHandles.Clear();
        _externalFocusChangedMonitors.Clear();
        // 直前のフォーカス切替が予約した遅延整列を破棄してから新しい操作を始める。
        // 破棄しないと、古い整列が新フォーカスの 1 面表示を 4 面へ戻し、別スロットの 1 面だけが
        // 背面に残る不整合表示（1 面が背面・4 面が前面）になる。
        CancelFocusSwitchArrange();
        var focusTransitionVersion = ++_focusTransitionVersion;

        // フォーカスはディスプレイごとに 1 つ。対象スロットの実効ディスプレイに絞って操作する。
        var monitor = GetSlotMonitorIndex(slot);
        var previouslyFocusedOnDisplay = GetFocusedSlotOnMonitor(monitor);

        if (slot.IsFocused)
        {
            // フォーカス中スロットが管理外アプリ（チャットツール等）の背面に隠れているときの
            // クリックは「解除」ではなく「前面に呼び戻したい」意図とみなし、フォーカスを
            // 保ったまま前面化する（タスクバーのボタンと同じ状態依存動作）。
            // 前面に見えている状態でのクリックは従来どおりフォーカス解除。
            if (!_areWindowsHidden
                && slot.WindowHandle != IntPtr.Zero
                && _windowArranger.IsObscuredByExternalWindow(slot.WindowHandle, GetManagedWindowHandles()))
            {
                SetManagedWindowLayerState(WindowSlot.SlotWindowLayerMode.Topmost);
                PrepareFocusTransitionBackdrop(slot, arrangeOtherSlotsFirst: false);
                await FocusFromPanelAsync(slot.WindowHandle, monitor);
                if (focusTransitionVersion != _focusTransitionVersion)
                {
                    return;
                }

                // フォアグラウンドロック等で HWND_TOP だけではブラウザより上へ出られなかった場合は
                // 一時 Topmost → NoTopmost で確実に前面突破する。
                if (_windowArranger.IsObscuredByExternalWindow(slot.WindowHandle, GetManagedWindowHandles()))
                {
                    _windowArranger.BringToFrontOnce(slot.WindowHandle);
                }
                else
                {
                    _windowArranger.BringToFrontWithoutTopmost(slot.WindowHandle);
                }
                // 既に 1 面フォーカス中のカードが外部ウィンドウに隠れていた場合も、
                // パネルでカードをクリックして前面へ呼び戻した時点で完了通知を確認済みとみなす。
                AcknowledgeAiActivityOnFocusChange(slot);
                BringPanelToFrontImmediate();
                SchedulePanelToFront();
                RefreshAuxiliaryUi();
                return;
            }

            // このディスプレイのフォーカスだけ解除し、その面を 4 面へ戻す。他ディスプレイは維持。
            if (!_areWindowsHidden)
            {
                SetManagedWindowLayerState(WindowSlot.SlotWindowLayerMode.Topmost);
                CapturePreferredLayout(slot);
                PrepareFocusTransitionBackdrop(slot, arrangeOtherSlotsFirst: true);
                ClearFocusedSlotForDisplay(monitor);
                var arranged = ArrangeSlotsOnActiveMonitor(false, applyLayersAfterArrange: false);
                // ブラウザ等の外部ウィンドウやタスクバープレビューがフォアグラウンドを握ったままでも
                // 4 画面が確実に手前へ出てくるよう、代表スロットへフォアグラウンドを譲渡する。
                if (slot.WindowHandle != IntPtr.Zero)
                {
                    _windowArranger.TryActivateForegroundWindow(slot.WindowHandle);
                }
                // 他ディスプレイのフォーカスは Arrange でタイル対象外だが、レイヤー再適用で前後が
                // 乱れ得るので前面に立て直す。
                if (FocusedSlots().Any())
                {
                    ReassertAllFocusedSlots();
                }

                SchedulePanelToFront();
                ScheduleFocusTransitionLayerFinalize();
                _statusStore.Message = arranged == 0
                    ? "4分割表示に戻せる管理中ウィンドウがありません。"
                    : $"{arranged}個の管理中ウィンドウを4分割表示に戻しました。";
            }
            else
            {
                ClearFocusedSlotForDisplay(monitor);
                _statusStore.Message = "フォーカスを解除しました。";
            }

            RefreshAuxiliaryUi();
            return;
        }

        if (_areWindowsHidden)
        {
            foreach (var s in _statusStore.Slots)
            {
                _windowArranger.Restore(s.WindowHandle);
            }

            RestoreHiddenWindowState();
        }

        if (previouslyFocusedOnDisplay is not null)
        {
            CapturePreferredLayout(previouslyFocusedOnDisplay);
        }

        EnsurePreferredLayout(slot);
        SetManagedWindowLayerState(WindowSlot.SlotWindowLayerMode.Topmost);
        PrepareFocusTransitionBackdrop(slot, arrangeOtherSlotsFirst: false);
        // 単独移動中ならその実効ディスプレイで最大化する。未移動なら従来どおりベース面で最大化。
        var focusActivated = await FocusFromPanelAsync(slot.WindowHandle, monitor);
        if (focusTransitionVersion != _focusTransitionVersion)
        {
            return;
        }

        if (focusActivated)
        {
            // ブラウザ等の外部ウィンドウが依然として上に被っていれば、一時 Topmost→NoTopmost で確実に前面突破する。
            if (slot.WindowHandle != IntPtr.Zero
                && _windowArranger.IsObscuredByExternalWindow(slot.WindowHandle, GetManagedWindowHandles()))
            {
                _windowArranger.BringToFrontOnce(slot.WindowHandle);
            }

            // 新フォーカスを最大化する間、他スロットのタイルと前フォーカスの最大化はそのまま残して
            // 画面を覆わせておく。ここで他スロットを背面（HWND_BOTTOM）へ送ると、最大化アニメが
            // 画面を覆い切るまでの間、タイルの位置に管理外ウィンドウ（ブラウザ等）が透けて見える。
            // 背面送り・前フォーカスの復元・整列はすべてアニメ完了後に覆いの下で行う。
            SetFocusedSlotForDisplay(slot);
            _windowFocusSynchronizer.ObserveWindow(slot.WindowHandle);
            SchedulePanelToFront();
            _statusStore.Message = $"スロット{slot.Name}をフォーカス表示しました。";
            RefreshAuxiliaryUi();

            // 遅延中に別スロットへフォーカスが切り替わったら、この後片付けは古い要求なので破棄する。
            var cancellation = new CancellationTokenSource();
            _focusSwitchArrangeCancellation = cancellation;
            try
            {
                await Task.Delay(FocusSwitchArrangeDelay, cancellation.Token);

                // 遅延後に対象スロットがフォーカスから外れていれば、別操作が後勝ちしているので何もしない。
                if (!ReconcileExternalWindowFocus()
                    && !cancellation.IsCancellationRequested
                    && slot.WindowHandle != IntPtr.Zero
                    && slot.IsFocused)
                {
                    // 最大化が完全に落ち着いてから、フォーカス対象を前面の盾に保ったまま
                    // 覆いの下で旧フォーカスを quadrant へ静かに戻す。ここで他スロットを HWND_BOTTOM
                    // へ送ると、隣接セルや 3 枚起動時に管理外ウィンドウの白い背景が露出しやすい。
                    await ArrangeSlotsExceptBehindFocusAsync(slot, cancellation.Token);
                    if (!cancellation.IsCancellationRequested
                        && slot.WindowHandle != IntPtr.Zero
                        && slot.IsFocused)
                    {
                        EnsureFocusedSlotAboveTiles(slot);
                        ScheduleFocusedZOrderVerification(slot);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            finally
            {
                if (ReferenceEquals(_focusSwitchArrangeCancellation, cancellation))
                {
                    _focusSwitchArrangeCancellation = null;
                }

                cancellation.Dispose();
            }
            return;
        }

        _statusStore.Message = $"スロット{slot.Name}の{slot.ApplicationDisplayName}ウィンドウが見つかりません。";
        RefreshAuxiliaryUi();
    }

    private async Task<bool> FocusFromPanelAsync(IntPtr handle, int monitor)
    {
        _panelFocusRequestsInFlight++;
        try
        {
            return await _windowArranger.FocusMaximizedOnMonitorAsync(handle, monitor);
        }
        finally
        {
            _panelFocusRequestsInFlight--;
        }
    }

    private void PinAllTopButton_Click(object sender, RoutedEventArgs e)
    {
        SuppressFocusedSlotReassertForPanelInput();
        if (_areWindowsHidden)
        {
            SetManagedWindowLayerState(WindowSlot.SlotWindowLayerMode.Topmost);
            _statusStore.Message = "最前面に設定しました（表示時に反映されます）。";
            return;
        }

        // フォーカスモード中: フォーカスを維持したまま全スロットのレイヤーだけ変更。
        // FocusMaximized (SetForegroundWindow) は呼ばない。呼ぶとパネルと管理中ウィンドウの
        // アクティベーション争奪で無限ループしてハングする。
        ApplyLayerPreservingFocusMode(WindowSlot.SlotWindowLayerMode.Topmost, bringToFrontOnce: true);
        _statusStore.Message = "管理中ウィンドウを最前面にしました。";
    }

    private void SendAllBackButton_Click(object sender, RoutedEventArgs e)
    {
        SuppressFocusedSlotReassertForPanelInput();
        if (_areWindowsHidden)
        {
            SetManagedWindowLayerState(WindowSlot.SlotWindowLayerMode.Backmost);
            _statusStore.Message = "最背面に設定しました（表示時に反映されます）。";
            return;
        }

        // フォーカスモード中: フォーカスを維持したまま全スロットのレイヤーだけ変更。
        ApplyLayerPreservingFocusMode(WindowSlot.SlotWindowLayerMode.Backmost);
        _statusStore.Message = "管理中ウィンドウを最背面にしました。";
    }

    private void ExitFocusedModeForGlobalLayerChange()
    {
        if (!_statusStore.Slots.Any(slot => slot.IsFocused))
        {
            return;
        }

        CaptureFocusedLayout();
        _statusStore.ClearFocusedSlot();
        ArrangeSlotsOnActiveMonitor(false);
    }

    /// <summary>
    /// フォーカスモード中でも安全にレイヤーを変更する。
    /// 指定した前後位置へ移し、フォーカス中の対象を同面のタイルより手前に保つ。
    /// FocusMaximized (SetForegroundWindow) を呼ばないため、パネルと管理中ウィンドウ間の
    /// アクティベーション争奪による無限ループが発生しない。
    /// 4面表示・1面フォーカス表示のどちらでも動作する。
    /// </summary>
    private void ApplyLayerPreservingFocusMode(
        WindowSlot.SlotWindowLayerMode layerMode,
        bool bringToFrontOnce = false)
    {
        SetManagedWindowLayerState(layerMode);

        // まず非フォーカスの全スロットへレイヤーを適用する。これでフォーカスの無いディスプレイの
        // ウィンドウも確実に前面/背面化され、複数ディスプレイで最前面/最背面が機能する。
        // ただしフォーカスのある面で最小化中の窓（ウィンドウの最小化ボタンで閉じた旧フォーカス等）は
        // 戻さない。前面化は最小化窓を SW_RESTORE で戻すため、最大化中に最小化された窓は最大化で
        // 復元され、同期処理が手動最大化と判定してフォーカスを奪ってしまう（2026-11-30 不具合）。
        var focusedMonitors = FocusedSlots().Select(GetSlotMonitorIndex).ToHashSet();
        foreach (var slot in _statusStore.Slots)
        {
            if (slot.IsFocused
                || (focusedMonitors.Contains(GetSlotMonitorIndex(slot))
                    && _windowArranger.IsMinimized(slot.WindowHandle)))
            {
                continue;
            }

            ApplyLayerToSlot(slot, layerMode, false, bringToFrontOnce);
        }

        // 次に、フォーカスを持つ各ディスプレイで、フォーカスと同面の前後関係を保ち直す。
        foreach (var focusedSlot in FocusedSlots().ToList())
        {
            EnsureFocusedSlotAboveTiles(focusedSlot, bringToFrontOnce);
        }

        BringPanelToFrontImmediate();
        if (FocusedSlots().Any())
        {
            ScheduleFocusedZOrderVerification();
        }
    }

    private async void ToggleVisibilityButton_Click(object sender, RoutedEventArgs e)
    {
        SuppressFocusedSlotReassertForPanelInput();
        if (_areWindowsHidden)
        {
            RestoreHiddenWindows();

            if (TryRestoreHiddenFocusedSlot(out var restoredFocusedSlot))
            {
                _statusStore.Message = $"スロット{restoredFocusedSlot.Name}をフォーカス表示に戻しました。";
                RefreshAuxiliaryUi();
                return;
            }

            // 非表示中にディスプレイ切替した場合はここで別ディスプレイへ移動するため、
            // 移動先 DPI/解像度に合わせて遅延付きで再補正し、サイズくずれを防ぐ。
            var arranged = await ArrangeSlotsOnActiveMonitorWithSettlingAsync();
            if (_managedWindowLayerMode == WindowSlot.SlotWindowLayerMode.Topmost)
            {
                EnsureManagedTilesAboveExternalWindows();
            }
            _statusStore.Message = arranged > 0
                ? $"{arranged}個の管理中ウィンドウを表示しました。"
                : "表示できる管理中ウィンドウがありません。";
        }
        else
        {
            // フォーカスモード中の場合、先にフォーカスを解除してから最小化する。
            // ClearFocusedSlot を最小化の後に呼ぶと、最小化中にパネルがアクティブになり
            // ReassertFocusedSlotIfNeeded が走って FocusMaximized でウィンドウが復元され、無限ループになる。
            _hiddenFocusedSlots.Clear();
            _hiddenFocusedSlots.AddRange(_statusStore.Slots.Where(slot => slot.IsFocused && slot.WindowHandle != IntPtr.Zero));
            CaptureFocusedLayout();
            _statusStore.ClearFocusedSlot();

            var minimized = 0;
            foreach (var slot in _statusStore.Slots)
            {
                if (_windowArranger.Minimize(slot.WindowHandle))
                {
                    minimized++;
                    slot.IsHidden = true;
                }
            }

            if (minimized > 0)
            {
                _areWindowsHidden = true;
                UpdateVisibilityButtonVisual();
                _statusStore.Message = $"{minimized}個の管理中ウィンドウを非表示にしました。";
            }
            else
            {
                _hiddenFocusedSlots.Clear();
                _statusStore.Message = "非表示にできる管理中ウィンドウがありません。";
            }
        }

        RefreshAuxiliaryUi();
    }

    private async void ToggleMonitorButton_Click(object sender, RoutedEventArgs e)
    {
        SuppressFocusedSlotReassertForPanelInput();
        var monitorCount = _windowArranger.GetMonitorCount();
        if (monitorCount <= 1)
        {
            _statusStore.Message = "利用可能なディスプレイが1枚のため切り替えできません。";
            return;
        }

        var nextMonitorIndex = (GetActiveMonitorIndex() + 1) % monitorCount;
        _activeMonitorIndex = nextMonitorIndex;
        // ベースが進んだことで、その面へ単独移動していたスロットは「単独」ではなくなる。
        // override == 新ベースのスロットは解除し、以降は群れ（全移動の対象）として扱う。
        // これにより「2 に単独移動 → 全移動でベースが 1→2 → そのスロットは 2 に留まりつつ合流」
        // が成立する。単独移動が 2→1 に押し戻されるスワップは起こさない。
        CollapseMonitorOverridesMatchingBase();

        if (_areWindowsHidden)
        {
            UpdateDisplayBadges();
            _statusStore.Message = $"配置先を{_windowArranger.GetMonitorLabel(nextMonitorIndex)}に切り替えました（表示時に反映されます）。";
            return;
        }

        // フォーカスモード中の場合、先にフォーカスを解除してからArrangeする。
        // ClearFocusedSlot を後に呼ぶと、Arrange 中にパネルがアクティブ化して
        // ReassertFocusedSlotIfNeeded が走り、無限ループでハングする。
        // ただし単独移動中（override あり）のスロットはベース移動の影響を受けず
        // ディスプレイが変わらないため、その面のフォーカス（1 面表示）は維持し、
        // 配置後に立て直す。解除するのはベースに追従して移動するスロットだけ。
        foreach (var focusedSlot in FocusedSlots().ToList())
        {
            if (focusedSlot.MonitorOverride.HasValue)
            {
                continue;
            }

            CapturePreferredLayout(focusedSlot);
            focusedSlot.IsFocused = false;
        }

        // ディスプレイ間で DPI や解像度が異なる場合、単発の配置では移動直後に
        // WM_DPICHANGED が届いて各ウィンドウのサイズが上書きされ 2x2 がくずれる。
        // 起動時と同じ遅延付き再配置を使い、移動先ディスプレイの作業領域に合わせて
        // NeedsArrange でズレを検出したときだけ静かに再補正する。
        int arranged;
        if (FocusedSlots().Any())
        {
            // フォーカスが残る場合は settling 中も CanReapplyPostLaunchArrangement に
            // ブロックされないフォーカス対応版で配置し、各面の 1 面表示を立て直す。
            arranged = ArrangeSlotsOnActiveMonitor(false);
            ReassertAllFocusedSlots();
            SchedulePanelToFront();
            await SettleArrangementPreservingFocusAsync();
        }
        else
        {
            arranged = await ArrangeSlotsOnActiveMonitorWithSettlingAsync();
        }

        UpdateDisplayBadges();
        // 単独移動中のスロットはその面に留まるため「全部が移動した」とは限らない。
        _statusStore.Message = arranged > 0
            ? $"管理中ウィンドウを{_windowArranger.GetMonitorLabel(nextMonitorIndex)}基準に移動しました。"
            : $"次回の配置先を{_windowArranger.GetMonitorLabel(nextMonitorIndex)}に切り替えました。";
    }

    private async void MoveSlotToNextDisplayButton_Click(object sender, RoutedEventArgs e)
    {
        if (e.RoutedEvent is not null)
        {
            e.Handled = true;
        }
        if (sender is not FrameworkElement { Tag: WindowSlot slot })
        {
            return;
        }

        SuppressFocusedSlotReassertForPanelInput();

        var monitorCount = _windowArranger.GetMonitorCount();
        if (monitorCount <= 1)
        {
            _statusStore.Message = "利用可能なディスプレイが1枚のため切り替えできません。";
            return;
        }

        if (slot.WindowHandle == IntPtr.Zero)
        {
            _statusStore.Message = $"スロット{slot.Name}に移動できる管理中ウィンドウがありません。";
            return;
        }

        // 実効ディスプレイ（override ?? ベース）を次へ巡回。次がベースに一致したら override を
        // 解除して群れに戻す。2 枚なら「ベース ⇄ もう一方」のトグルになる。
        var baseIndex = NormalizeMonitorIndex(GetActiveMonitorIndex(), monitorCount);
        var current = NormalizeMonitorIndex(slot.MonitorOverride ?? baseIndex, monitorCount);
        var next = (current + 1) % monitorCount;
        slot.MonitorOverride = next == baseIndex ? null : next;
        UpdateDisplayBadges();

        if (_areWindowsHidden)
        {
            _statusStore.Message = $"スロット{slot.Name}の配置先を{_windowArranger.GetMonitorLabel(next)}に切り替えました（表示時に反映されます）。";
            return;
        }

        var destMonitor = GetSlotMonitorIndex(slot);

        if (slot.IsFocused)
        {
            // 移動するパネルは移動元でフォーカス（1 面）中。移動元の 1 面はこのパネルが去るので解ける。
            var destExistingFocus = GetFocusedSlotOnMonitor(destMonitor, except: slot);
            if (destExistingFocus is not null)
            {
                // 移動先が既にフォーカスを持つ → 移動先優先。移動したパネルはフォーカス解除し、
                // 移動先では非フォーカス（最大化中フォーカスの背面）になる。移動先のフォーカスは維持。
                slot.IsFocused = false;
                _statusStore.Message = $"スロット{slot.Name}を{_windowArranger.GetMonitorLabel(next)}へ移動しました（移動先のフォーカスを優先）。";
            }
            else
            {
                // 移動先にフォーカスが無い → フォーカスを引き継いで移動先で最大化する。
                SetFocusedSlotForDisplay(slot);
                _statusStore.Message = $"フォーカス中のスロット{slot.Name}を{_windowArranger.GetMonitorLabel(next)}へ移動しました。";
            }
        }
        else
        {
            _statusStore.Message = $"スロット{slot.Name}を{_windowArranger.GetMonitorLabel(next)}に移動しました。";
        }

        // まず移動先のフォーカスを先行して最大化する。await（settle 遅延）を挟む前に確定させることで、
        // 「移動先で 4 面のまま少し残ってから 1 面へ遷移」する見た目のラグを抑える。
        ReassertAllFocusedSlots();

        // 現在のフォーカス状態に合わせて全体を整える:
        //   非フォーカスは各実効ディスプレイの象限へタイル（Arrange は IsFocused をスキップ。
        //   フォーカスが去った移動元が 4 面へ戻るのもここで反映される）。
        //   DPI/解像度差は settling 付き再配置で吸収する（フォーカスがある面は最大化が吸収）。
        if (FocusedSlots().Any())
        {
            // フォーカスを保ったまま配置し、フォーカス対応の settling で DPI 差を補正する
            // （ArrangeSlotsOnActiveMonitorWithSettlingAsync の settling はフォーカス中に走らない）。
            ArrangeSlotsOnActiveMonitor(false);
            ReassertAllFocusedSlots();
            await SettleArrangementPreservingFocusAsync();
        }
        else
        {
            await ArrangeSlotsOnActiveMonitorWithSettlingAsync(false);
        }

        BringPanelToFrontImmediate();
        SchedulePanelToFront();
        UpdateDisplayBadges();
        RefreshAuxiliaryUi();
    }

    private async void CloseSlotButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || sender is not FrameworkElement { Tag: WindowSlot slot })
        {
            return;
        }

        await CloseSlotAsync(slot);
    }

    private async Task CloseSlotAsync(WindowSlot slot)
    {
        await RunBusyAsync(async () =>
        {
            if (slot.WindowHandle == IntPtr.Zero)
            {
                _statusStore.Message = $"スロット{slot.Name}を閉じました。";
                RefreshAuxiliaryUi();
                return;
            }

            var results = await ExecuteStagedCloseAsync(
                new[] { slot },
                saveSettingsBeforeClose: false,
                clearAllFocus: false);
            var result = results.Count > 0
                ? results[0].Result
                : new ManagedWindowCloseResult(ManagedWindowCloseStatus.AlreadyClosed);

            _statusStore.Message = result.Succeeded
                ? $"スロット{slot.Name}を閉じました。"
                : BuildCloseFailureMessage(slot, result);
            RefreshAuxiliaryUi();
        });
    }

    private const string PullRequestInboxUrl = "https://github.com/pulls/inbox";

    private void OpenSlotGitHubButton_Click(object sender, RoutedEventArgs e)
    {
        // カードの 1 面フォーカス切り替えへ伝播させない。
        if (e.RoutedEvent is not null)
        {
            e.Handled = true;
        }
        if (_isBusy || sender is not FrameworkElement { Tag: WindowSlot slot })
        {
            return;
        }

        OpenSlotGitHubPage(slot, GitHubRepositorySection.Code);
    }

    private void OpenSlotGitHubPage(WindowSlot slot, GitHubRepositorySection section)
    {
        if (_isBusy)
        {
            return;
        }

        // 開いたブラウザが 1 面フォーカス中のスロット裏へ押し戻されないよう再主張を一時抑止する。
        SuppressFocusedSlotReassertForPanelInput();
        var targetUrl = GitHubRepositoryResolver.BuildSectionUrl(slot.GitHubWebUrl, section);
        if (string.IsNullOrEmpty(targetUrl))
        {
            _statusStore.Message = slot.GitHubToolTip;
            return;
        }

        if (OpenInBrowser(targetUrl))
        {
            _statusStore.Message = $"スロット {slot.Name} の GitHub を開きました: {targetUrl}";
        }
    }

    private void PullRequestInboxButton_Click(object sender, RoutedEventArgs e)
    {
        SuppressFocusedSlotReassertForPanelInput();
        if (OpenInBrowser(PullRequestInboxUrl))
        {
            MarkPullRequestsSeen();
            _statusStore.Message = "GitHub の Pull Request 受信箱を開きました。";
        }
    }

    private void DownloadsFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        SuppressFocusedSlotReassertForPanelInput();
        var downloadsPath = DownloadsFolderResolver.Resolve();
        if (string.IsNullOrWhiteSpace(downloadsPath) || !System.IO.Directory.Exists(downloadsPath))
        {
            _statusStore.Message = string.IsNullOrWhiteSpace(downloadsPath)
                ? "ダウンロードフォルダの場所を特定できませんでした。"
                : $"ダウンロードフォルダが見つかりません: {downloadsPath}";
            return;
        }

        if (TryOpenFolderInExplorer(downloadsPath))
        {
            _statusStore.Message = $"ダウンロードフォルダを開きました: {downloadsPath}";
        }
        else
        {
            _statusStore.Message = $"ダウンロードフォルダを開けませんでした: {downloadsPath}";
        }
    }

    private bool TryOpenFolderInExplorer(string folderPath)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = QuoteExplorerArgument(folderPath),
                UseShellExecute = false
            });
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            DiagnosticLog.Write(ex);
            return false;
        }
    }

    private bool OpenInBrowser(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            DiagnosticLog.Write(ex);
            _statusStore.Message = $"ブラウザを開けませんでした: {url}";
            return false;
        }
    }

    private void OpenSlotWorkspaceFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (e.RoutedEvent is not null)
        {
            e.Handled = true;
        }
        if (_isBusy || sender is not FrameworkElement { Tag: WindowSlot slot })
        {
            return;
        }

        SuppressFocusedSlotReassertForPanelInput();
        var explorerPath = slot.ExplorerWorkspacePath;
        if (string.IsNullOrWhiteSpace(explorerPath))
        {
            _statusStore.Message = slot.WorkspaceFolderToolTip;
            return;
        }

        _statusStore.Message = TryOpenFolderInExplorer(explorerPath)
            ? $"スロット {slot.Name} のフォルダを開きました: {explorerPath}"
            : $"フォルダを開けませんでした: {explorerPath}";
    }

    private void ClearSlotPanelInfoButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || sender is not FrameworkElement { Tag: WindowSlot slot } || !slot.HasPanelContent)
        {
            return;
        }

        SuppressFocusedSlotReassertForPanelInput();
        _pendingSlotInfoClear = slot;
        ClearSlotInfoMessageText.Text = $"スロット{slot.Name}の登録内容をクリアして空のパネルに戻します。";
        var detail = string.IsNullOrWhiteSpace(slot.PanelTitle)
            ? slot.ShortPath
            : slot.PanelTitle;
        ClearSlotInfoDetailText.Text = string.IsNullOrWhiteSpace(detail) || detail == "-"
            ? "この操作は取り消せません。"
            : detail;
        ClearSlotInfoPathText.Text = string.IsNullOrWhiteSpace(slot.Path)
            ? "保存済みパスはありません。"
            : slot.Path;

        SuspendMicroDialForMainOverlay(expandForModal: true);
        ClearSlotInfoOverlay.Visibility = Visibility.Visible;
        Activate();
        CancelClearSlotInfoButton.Focus();
    }

    private async void ConfirmClearSlotInfoButton_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingSlotInfoClear is null)
        {
            HideClearSlotInfoDialog();
            return;
        }

        var slot = _pendingSlotInfoClear;
        HideClearSlotInfoDialog();
        await ClearSlotPanelInfoAsync(slot);
    }

    private void CancelClearSlotInfoButton_Click(object sender, RoutedEventArgs e)
    {
        HideClearSlotInfoDialog();
    }

    private async Task ClearSlotPanelInfoAsync(WindowSlot slot)
    {
        if (_isBusy)
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            var hadWindow = slot.WindowHandle != IntPtr.Zero;
            if (hadWindow)
            {
                var result = await CloseTrackedSlotWindowAsync(slot);
                if (!result.Succeeded)
                {
                    _statusStore.Message = BuildCloseFailureMessage(
                        slot,
                        result,
                        "パネル情報はクリアしていません。");
                    return;
                }
            }

            var slotName = slot.Name;
            _statusStore.ClearFocusedSlot();
            _statusStore.ClearSlotPanelInfo(slot);
            RefreshHiddenWindowsState();
            if (!_areWindowsHidden)
            {
                ArrangeSlotsAfterPanelStateChange();
            }

            _statusStore.Message = hadWindow
                ? $"スロット{slotName}のウィンドウを閉じ、パネル情報をクリアしました。"
                : $"スロット{slotName}のパネル情報をクリアしました。";
            RefreshAuxiliaryUi();
        });
    }

    private async void SlotMainActionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        if (sender is not FrameworkElement { Tag: WindowSlot slot })
        {
            return;
        }

        if (slot.WindowStatus == SlotWindowStatus.Ready)
        {
            await CloseSlotAsync(slot);
            return;
        }

        if (slot.WindowStatus != SlotWindowStatus.Missing)
        {
            return;
        }

        var application = _statusStore.FindApplication(slot.ApplicationId);
        if (application is null || !application.IsWorkspaceApplication || !EnsureWorkspaceApplicationAvailable(application))
        {
            return;
        }

        // 新規: 空きスロットにデフォルト名を設定
        if (!slot.HasPanelContent)
        {
            var defaultTitle = $"スロット{slot.Name}";
            slot.PanelTitle = _statusStore.MakeUniqueTitle(defaultTitle, slot);
        }

        if (application is not null)
        {
            _statusStore.SetSlotApplication(slot, application);
        }

        // 起動 / 新規: 個別にワークスペースアプリを起動
        await LaunchSlotApplicationAsync(slot, application!);
    }

    private async Task LaunchSlotApplicationAsync(WindowSlot slot, LauncherApplication application)
    {
        await RunBusyAsync(async () =>
        {
            if (_areWindowsHidden)
            {
                _areWindowsHidden = false;
                _hiddenFocusedSlots.Clear();
                UpdateVisibilityButtonVisual();
                foreach (var s in _statusStore.Slots)
                {
                    s.IsHidden = false;
                }
            }

            _statusStore.Message = $"スロット{slot.Name}の{application.DisplayName}を起動しています...";
            var assignments = await ExecuteStagedLaunchAsync(
                new[] { (slot, application) },
                clearFocusAfterArrange: false,
                preserveExistingFocus: true);

            var failureHint = application.IsVsCode ? _applicationLauncher.LastVsCodeLaunchHint : null;
            _statusStore.Message = assignments.Count > 0
                ? $"スロット{slot.Name}の{application.DisplayName}を起動しました。"
                : string.IsNullOrWhiteSpace(failureHint)
                    ? $"スロット{slot.Name}の{application.DisplayName}ウィンドウの起動を確認できませんでした。"
                    : $"スロット{slot.Name}の{application.DisplayName}を起動できませんでした。{failureHint}";
        });
    }

    private void SlotCliPickerButton_Click(object sender, RoutedEventArgs e)
    {
        if (e.RoutedEvent is not null)
        {
            e.Handled = true;
        }

        if (_isBusy || sender is not Button { Tag: WindowSlot slot } button)
        {
            return;
        }

        if (SlotCliPickerPopup.IsOpen && ReferenceEquals(SlotCliPickerPopup.PlacementTarget, button))
        {
            CloseSlotCliPickerPopupOnly();
            return;
        }

        CloseStandardAiAppsPopup();
        SlotCliPickerTitleText.Text = $"スロット {slot.Name} の CLI を選択";
        SlotCliPickerItemsControl.ItemsSource = slot.CliApplicationOptions;
        SlotCliPickerPopup.PlacementTarget = button;
        SlotCliPickerPopup.HorizontalOffset = Math.Min(0, button.ActualWidth - 216);
        SlotCliPickerPopup.IsOpen = true;
    }

    private void CloseSlotCliPickerPopupOnly()
    {
        if (SlotCliPickerPopup is not null && SlotCliPickerPopup.IsOpen)
        {
            SlotCliPickerPopup.IsOpen = false;
        }
    }

    private void CloseSlotCliPickerPopup()
    {
        CloseSlotCliPickerPopupOnly();
        CloseStandardAiAppsPopup();
    }

    private async void SlotApplicationSwitchButton_Click(object sender, RoutedEventArgs e)
    {
        CloseSlotCliPickerPopup();
        if (_isBusy)
        {
            return;
        }

        if (sender is not Button { Tag: SlotApplicationOption option })
        {
            return;
        }

        await SelectSlotWorkspaceApplicationAsync(option.Slot, option.ApplicationId);
    }

    private async Task SelectSlotWorkspaceApplicationAsync(WindowSlot slot, string applicationId)
    {
        var application = _statusStore.FindApplication(applicationId);
        if (application is null || !application.IsWorkspaceApplication)
        {
            return;
        }

        if (!EnsureWorkspaceApplicationAvailable(application))
        {
            return;
        }

        if (slot.WindowStatus == SlotWindowStatus.Missing)
        {
            _statusStore.SetSlotApplication(slot, application);
            _statusStore.Message = $"スロット{slot.Name}の起動対象を {application.DisplayName} にしました。";
            RefreshLaunchButtonAvailability();
            RefreshAuxiliaryUi();
            return;
        }

        await SwitchSlotWorkspaceApplicationAsync(slot, application);
    }

    private async Task SwitchSlotWorkspaceApplicationAsync(WindowSlot slot, LauncherApplication application)
    {
        await RunBusyAsync(async () =>
        {
            var wasSameApplication = string.Equals(slot.ApplicationId, application.Id, StringComparison.OrdinalIgnoreCase);
            if (slot.WindowStatus == SlotWindowStatus.Ready && wasSameApplication)
            {
                ToggleSlotFocus(slot);
                return;
            }

            if (!await CloseSlotWindowForReplacementAsync(slot))
            {
                return;
            }

            if (!slot.HasPanelContent)
            {
                slot.PanelTitle = _statusStore.MakeUniqueTitle($"スロット{slot.Name}", slot);
            }

            _statusStore.SetSlotApplication(slot, application);
            _statusStore.Message = $"スロット{slot.Name}を{application.DisplayName}で開いています...";
            var assignments = await ExecuteStagedLaunchAsync(
                new[] { (slot, application) },
                clearFocusAfterArrange: false,
                preserveExistingFocus: true);

            var failureHint = application.IsVsCode ? _applicationLauncher.LastVsCodeLaunchHint : null;
            _statusStore.Message = assignments.Count > 0
                ? $"スロット{slot.Name}を{application.DisplayName}で開きました。"
                : string.IsNullOrWhiteSpace(failureHint)
                    ? $"スロット{slot.Name}の{application.DisplayName}ウィンドウの起動を確認できませんでした。"
                    : $"スロット{slot.Name}の{application.DisplayName}を起動できませんでした。{failureHint}";
        });
    }

    private async Task<bool> CloseSlotWindowForReplacementAsync(WindowSlot slot)
    {
        var result = await CloseTrackedSlotWindowAsync(slot);
        if (!result.Succeeded)
        {
            _statusStore.Message = BuildCloseFailureMessage(
                slot,
                result,
                "新しいアプリへの切り替えを中止しました。");
            return false;
        }

        return true;
    }

    private async Task<ManagedWindowCloseResult> CloseTrackedSlotWindowAsync(WindowSlot slot)
    {
        var currentHandle = slot.WindowHandle;
        if (currentHandle == IntPtr.Zero)
        {
            return new ManagedWindowCloseResult(ManagedWindowCloseStatus.AlreadyClosed);
        }

        _statusStore.CaptureWorkspacePath(slot);

        // 対象があるディスプレイのフォーカスだけ解除し、他ディスプレイの 1 面表示は保つ。
        ClearFocusedSlotForDisplay(GetSlotMonitorIndex(slot));
        _windowArranger.ReleaseTopmost(currentHandle);

        var result = await _managedWindowCloseService.CloseAndWaitAsync(currentHandle);
        if (!result.Succeeded)
        {
            DiagnosticLog.Write(
                LogLevel.Warn,
                $"Managed window close did not complete for slot {slot.Name}: "
                + $"application={slot.ApplicationId}, handle=0x{currentHandle.ToInt64():X}, status={result.Status}.");
            return result;
        }

        // 待機中に別処理が新しい HWND を割り当てた場合は、その割り当てを消さない。
        if (slot.WindowHandle == currentHandle)
        {
            slot.IsHidden = false;
            _statusStore.ClearWindow(slot);
        }

        RefreshHiddenWindowsState();
        return result;
    }

    private void RefreshHiddenWindowsState()
    {
        _areWindowsHidden = _statusStore.Slots.Any(item => item.WindowHandle != IntPtr.Zero && item.IsHidden);
        if (!_areWindowsHidden)
        {
            _hiddenFocusedSlots.Clear();
        }
    }

    private static string BuildCloseFailureMessage(
        WindowSlot slot,
        ManagedWindowCloseResult result,
        string? followUp = null)
    {
        var reason = result.Status == ManagedWindowCloseStatus.RequestFailed
            ? "終了要求を送信できませんでした。"
            : $"{ManagedWindowCloseService.DefaultTimeout.TotalSeconds:0}秒以内にウィンドウの終了を確認できませんでした。";
        var suffix = string.IsNullOrWhiteSpace(followUp) ? "管理を継続します。" : followUp;
        return $"スロット{slot.Name}の{slot.ApplicationDisplayName}を閉じられませんでした。{reason}{suffix}";
    }

    private async void StoreSlotButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        if (sender is not FrameworkElement { Tag: WindowSlot slot })
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            if (slot.WindowHandle != IntPtr.Zero)
            {
                var result = await CloseTrackedSlotWindowAsync(slot);
                if (!result.Succeeded)
                {
                    _statusStore.Message = BuildCloseFailureMessage(
                        slot,
                        result,
                        "控えへの移動を中止しました。");
                    return;
                }
            }

            if (!_statusStore.TryStoreSlotInBack(slot, out var storedPanel))
            {
                _statusStore.Message = _statusStore.StoredPanels.All(item => item.HasContent)
                    ? "控えが満杯のため保存できません。控え一覧で不要な控えをクリアしてください。"
                    : $"スロット{slot.Name}に控え保存できるワークスペースがありません。";
                return;
            }

            if (!_areWindowsHidden)
            {
                // 他ディスプレイのフォーカス（1 面表示）を保ったまま再配置する。
                ArrangeSlotsAfterPanelStateChange();
            }

            _statusStore.Message = $"スロット{slot.Name}を{_statusStore.FormatStoredDestinationLabel(storedPanel!)}へ控え保存しました。";
            RefreshAuxiliaryUi();
        });
    }

    private async Task ShowStoredPanelAsync(StoredPanelSlot storedPanel, WindowSlot targetSlot)
    {
        if (_isBusy)
        {
            return;
        }

        if (!storedPanel.HasContent)
        {
            _statusStore.Message = $"{storedPanel.Label} は空です。";
            return;
        }

        var application = _statusStore.FindApplication(storedPanel.ApplicationId);
        if (application is null || !application.IsWorkspaceApplication || !EnsureWorkspaceApplicationAvailable(application))
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            if (!await CloseSlotWindowForReplacementAsync(targetSlot))
            {
                return;
            }

            ClearFocusedSlotForDisplay(GetSlotMonitorIndex(targetSlot));
            if (!_statusStore.TryShowStoredPanel(storedPanel, targetSlot, out var swappedVisiblePanel, out var returnedStoredPanel))
            {
                _statusStore.Message = $"{storedPanel.Label} をスロット{targetSlot.Name}へ表示できませんでした。";
                return;
            }

            if (application is not null)
            {
                _statusStore.SetSlotApplication(targetSlot, application);
            }

            var assignments = await ExecuteStagedLaunchAsync(
                new[] { (targetSlot, application!) },
                clearFocusAfterArrange: false,
                preserveExistingFocus: true,
                suppressStagingOverlay: _areWindowsHidden);

            if (_areWindowsHidden)
            {
                // 非表示中は起動したウィンドウも最小化して非表示を維持
                foreach (var assignment in assignments)
                {
                    _windowArranger.Minimize(assignment.Slot.WindowHandle);
                    assignment.Slot.IsHidden = true;
                }
            }

            _statusStore.Message = assignments.Count > 0
                ? swappedVisiblePanel && returnedStoredPanel is not null
                    ? $"{storedPanel.Label}をスロット{targetSlot.Name}へ表示し、元の内容は{_statusStore.FormatStoredDestinationLabel(returnedStoredPanel)}へ戻しました。"
                    : $"{storedPanel.Label}をスロット{targetSlot.Name}へ表示しました。"
                : $"{storedPanel.Label}の設定をスロット{targetSlot.Name}へ移しましたが、{application!.DisplayName}ウィンドウの起動は確認できませんでした。";
        });
    }

    // 空きの控えには新規登録、登録済みの控えはフォルダだけ差し替える（名前と選択アプリは残す）。
    private void SelectStoredPanelFolder(StoredPanelSlot storedPanel)
    {
        // ダイアログを開いている間も控え一覧は操作できるため、もう一度選ばれても二重には開かない。
        if (_isStoredFolderDialogOpen)
        {
            _statusStore.Message = "フォルダ選択のダイアログがすでに開いています。";
            return;
        }

        var isChange = storedPanel.HasContent;

        // エクスプローラのフォルダ選択ダイアログ。ローカルフォルダのみ選択でき、リモート URI は指定できない。
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = isChange
                ? $"{storedPanel.Label} のワークスペースフォルダを変更"
                : $"{storedPanel.Label} に登録するワークスペースフォルダを選択",
            Multiselect = false
        };

        if (isChange && storedPanel.CanOpenWorkspaceFolder)
        {
            dialog.InitialDirectory = storedPanel.ExplorerWorkspacePath;
        }

        bool? dialogResult;
        _isStoredFolderDialogOpen = true;
        try
        {
            dialogResult = dialog.ShowDialog(GetModalDialogOwner());
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.ExternalException)
        {
            DiagnosticLog.Write(ex);
            _statusStore.Message = "フォルダ選択のダイアログを開けませんでした。";
            return;
        }
        finally
        {
            _isStoredFolderDialogOpen = false;
        }

        if (dialogResult != true)
        {
            return;
        }

        var folderPath = dialog.FolderName;
        var failureMessage = isChange
            ? "選択したフォルダに変更できませんでした。"
            : "選択したフォルダを控えに登録できませんでした。";
        if (string.IsNullOrWhiteSpace(folderPath) || !System.IO.Directory.Exists(folderPath))
        {
            _statusStore.Message = failureMessage;
            return;
        }

        var succeeded = isChange
            ? _statusStore.ChangeStoredPanelWorkspace(storedPanel, folderPath)
            : _statusStore.RegisterStoredPanelWorkspace(storedPanel, folderPath);
        if (!succeeded)
        {
            _statusStore.Message = failureMessage;
            return;
        }

        _statusStore.Message = isChange
            ? $"{storedPanel.Label}「{storedPanel.DisplayTitle}」のフォルダを変更しました: {storedPanel.WorkspacePath}"
            : $"{storedPanel.Label} に「{storedPanel.DisplayTitle}」を登録しました。";
        RefreshAuxiliaryUi();
    }

    private void ShowClearStoredPanelDialog(StoredPanelSlot storedPanel)
    {
        _pendingStoredPanelDeletion = storedPanel;
        DeleteStoredPanelMessageText.Text = $"{storedPanel.Label} の登録内容をクリアして空きスロットに戻します。";

        var detail = string.IsNullOrWhiteSpace(storedPanel.PanelTitle)
            ? storedPanel.ShortPath
            : storedPanel.PanelTitle;
        DeleteStoredPanelDetailText.Text = string.IsNullOrWhiteSpace(detail) || detail == "-"
            ? "この操作は取り消せません。"
            : detail;
        DeleteStoredPanelPathText.Text = string.IsNullOrWhiteSpace(storedPanel.WorkspacePath)
            ? "保存済みパスはありません。"
            : storedPanel.WorkspacePath;

        SuspendMicroDialForMainOverlay(expandForModal: true);
        DeleteStoredPanelOverlay.Visibility = Visibility.Visible;
        Activate();
        CancelDeleteStoredPanelButton.Focus();
    }

    private void ConfirmDeleteStoredPanelButton_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingStoredPanelDeletion is null)
        {
            HideDeleteStoredPanelDialog();
            return;
        }

        var label = _pendingStoredPanelDeletion.Label;
        _statusStore.ClearStoredPanel(_pendingStoredPanelDeletion);
        _statusStore.Message = $"{label} をクリアして空きスロットに戻しました（フォルダは削除していません）。";
        HideDeleteStoredPanelDialog();
        RefreshAuxiliaryUi();
    }

    private void CancelDeleteStoredPanelButton_Click(object sender, RoutedEventArgs e)
    {
        HideDeleteStoredPanelDialog();
    }

    private async void SettingsMovePanelButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button { Tag: { } source, CommandParameter: string direction }
            && int.TryParse(direction, out var offset)
            && GetAdjacentSettingsPanel(source, offset) is { } target)
        {
            await MoveSettingsPanelAsync(source, target);
        }
    }

    private async void SettingsPanelOrder_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Up or Key.Down) || sender is not FrameworkElement { Tag: { } source })
        {
            return;
        }

        e.Handled = true;
        if (GetAdjacentSettingsPanel(source, e.Key == Key.Up ? -1 : 1) is { } target)
        {
            await MoveSettingsPanelAsync(source, target);
        }
    }

    private object? GetAdjacentSettingsPanel(object source, int offset)
    {
        if (source is WindowSlot slot)
        {
            var index = _statusStore.Slots.IndexOf(slot) + offset;
            return index >= 0 && index < _statusStore.Slots.Count ? _statusStore.Slots[index] : null;
        }

        if (source is StoredPanelSlot storedPanel)
        {
            var index = _statusStore.StoredPanels.IndexOf(storedPanel) + offset;
            return index >= 0 && index < _statusStore.StoredPanels.Count ? _statusStore.StoredPanels[index] : null;
        }

        return null;
    }

    private void SettingsPanelGrip_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _settingsPanelDragStartPoint = e.GetPosition(this);
        _settingsPanelDragGrip = sender as FrameworkElement;
    }

    private void SettingsPanelGrip_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_isBusy || e.LeftButton != MouseButtonState.Pressed || !ReferenceEquals(sender, _settingsPanelDragGrip))
        {
            return;
        }

        var delta = e.GetPosition(this) - _settingsPanelDragStartPoint;
        if (Math.Abs(delta.X) <= SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(delta.Y) <= SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var grip = _settingsPanelDragGrip!;
        BeginCardDragDrop();
        try
        {
            DragDrop.DoDragDrop(grip, new DataObject("SettingsPanel", grip.Tag), DragDropEffects.Move);
        }
        finally
        {
            _settingsPanelDragGrip = null;
            EndCardDragDrop();
        }

        e.Handled = true;
    }

    private static bool CanMoveSettingsPanel(object? source, object? target)
    {
        return !ReferenceEquals(source, target)
            && (source is WindowSlot && target is WindowSlot
                || source is StoredPanelSlot && target is StoredPanelSlot);
    }

    private void SettingsPanelRow_DragOver(object sender, DragEventArgs e)
    {
        if (sender is not Border row)
        {
            return;
        }

        var canMove = !_isBusy && CanMoveSettingsPanel(e.Data.GetData("SettingsPanel"), row.Tag);
        e.Effects = canMove ? DragDropEffects.Move : DragDropEffects.None;
        if (canMove)
        {
            row.SetCurrentValue(Border.BorderBrushProperty, FindResource("AccentBrush"));
            // 長い控え一覧でも、スクロール領域の端までドラッグすればページを越えて移動できる。
            DependencyObject? parent = row;
            while (parent is not null && parent is not ScrollViewer)
            {
                parent = GetUiParent(parent);
            }

            if (parent is ScrollViewer scrollViewer)
            {
                var y = e.GetPosition(scrollViewer).Y;
                if (y < 28)
                    scrollViewer.ScrollToVerticalOffset(scrollViewer.VerticalOffset - 18);
                else if (y > scrollViewer.ActualHeight - 28)
                    scrollViewer.ScrollToVerticalOffset(scrollViewer.VerticalOffset + 18);
            }
        }
        else
        {
            row.ClearValue(Border.BorderBrushProperty);
        }

        e.Handled = true;
    }

    private void SettingsPanelRow_DragLeave(object sender, DragEventArgs e)
    {
        if (sender is Border row)
        {
            row.ClearValue(Border.BorderBrushProperty);
        }
    }

    private async void SettingsPanelRow_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        SettingsPanelRow_DragLeave(sender, e);
        if (!_isBusy && sender is Border row
            && e.Data.GetData("SettingsPanel") is { } source
            && CanMoveSettingsPanel(source, row.Tag))
        {
            e.Effects = DragDropEffects.Move;
            await MoveSettingsPanelAsync(source, row.Tag);
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
    }

    private async Task MoveSettingsPanelAsync(object source, object target)
    {
        if (_isBusy)
        {
            return;
        }

        SuppressFocusedSlotReassertForPanelInput();
        if (source is StoredPanelSlot storedSource && target is StoredPanelSlot storedTarget)
        {
            if (!_statusStore.MoveStoredPanelContents(storedSource, storedTarget))
                return;
            _statusStore.Message = $"控え{storedSource.Label}のカードを控え{storedTarget.Label}へ移動しました。";
        }
        else if (source is WindowSlot slotSource && target is WindowSlot slotTarget)
        {
            var hiddenFocusedProfiles = _hiddenFocusedSlots.Select(slot => slot.RuntimeSlotName).ToArray();
            if (!_statusStore.MoveSlotContents(slotSource, slotTarget))
                return;
            _hiddenFocusedSlots.Clear();
            _hiddenFocusedSlots.AddRange(_statusStore.Slots.Where(slot => hiddenFocusedProfiles.Contains(slot.RuntimeSlotName)));
            _statusStore.Message = $"スロット{slotSource.Name}のカードをスロット{slotTarget.Name}へ移動しました。";
        }
        else
        {
            return;
        }

        RefreshAuxiliaryUi();
        FocusSettingsPanelGrip(SettingsOverlay, target);
        if (source is WindowSlot && !_areWindowsHidden)
        {
            try
            {
                await ArrangeSlotsAfterPanelStateChangeWithSettlingAsync();
            }
            catch (Exception ex)
            {
                DiagnosticLog.Write(ex);
            }
        }
    }

    private static bool FocusSettingsPanelGrip(DependencyObject parent, object panel)
    {
        if (parent is Button { Cursor: { } cursor } grip && cursor == Cursors.SizeAll && ReferenceEquals(grip.Tag, panel))
        {
            grip.BringIntoView();
            grip.Focus();
            return true;
        }

        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            if (FocusSettingsPanelGrip(VisualTreeHelper.GetChild(parent, index), panel))
                return true;
        }

        return false;
    }

    private async void SettingsClearVisibleSlotButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || sender is not FrameworkElement { Tag: WindowSlot slot } || !slot.HasPanelContent)
        {
            return;
        }

        SuppressFocusedSlotReassertForPanelInput();
        await ClearSlotPanelInfoAsync(slot);
    }

    private void SettingsClearStoredPanelButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || sender is not FrameworkElement { Tag: StoredPanelSlot storedPanel } || !storedPanel.HasContent)
        {
            return;
        }

        _statusStore.ClearStoredPanel(storedPanel);
        _statusStore.Message = $"{storedPanel.Label} を空きスロットに戻しました。";
        RefreshAuxiliaryUi();
    }

    /// <summary>設定画面で名前欄を編集し終えたときに、その内容を保存する。</summary>
    private void SettingsStoredPageHeaderTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox { Tag: StoredPanelPage page } textBox)
        {
            return;
        }

        // TextBox のバインディングが CustomHeader へ書き戻した後なので、保存だけ行う。
        _statusStore.RenameStoredPanelPage(page, page.CustomHeader);

        // 前後の空白や既定名そのものの入力は CustomHeader 側で空文字に正規化される。
        // その結果を入力欄へ映し直さないと、保存済みの値と表示がずれたままになる。
        if (!string.Equals(textBox.Text, page.CustomHeader, StringComparison.Ordinal))
        {
            textBox.Text = page.CustomHeader;
        }
    }

    /// <summary>この控えの名前だけを既定に戻す（他の控えの名前は変えない）。</summary>
    private void SettingsResetStoredPageHeaderButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: StoredPanelPage page } || !page.HasCustomHeader)
        {
            return;
        }

        _statusStore.ResetStoredPanelPageHeader(page);
        _statusStore.Message = "区切り線の名前を消しました（線は残ります）。";
    }

    private void StoredOverviewButton_Click(object sender, RoutedEventArgs e)
    {
        if (StoredOverviewPopup.IsOpen && !_isStoredOverviewClosing)
        {
            _isStoredOverviewWanted = false;
            CloseStoredOverview(animate: true);
            return;
        }

        _isStoredOverviewWanted = true;
        OpenStoredOverview();
    }

    private void CloseStoredOverviewButton_Click(object sender, RoutedEventArgs e)
    {
        _isStoredOverviewWanted = false;
        CloseStoredOverview(animate: true);
    }

    private void OpenStoredOverview()
    {
        _isStoredOverviewClosing = false;
        SelectOverviewStoredPanel(null);
        UpdateStoredOverviewMaxHeight();
        if (StoredOverviewPopup.IsOpen)
        {
            // 閉じるアニメーションの途中で押し直された場合は、その場から開き直す。
            AnimateStoredOverview(show: true);
            UpdateStoredOverviewToggleButton();
            return;
        }

        _storedOverviewPrefersLeft = ShouldPlaceStoredOverviewOnLeft();
        _isStoredOverviewOnLeft = _storedOverviewPrefersLeft;
        StoredOverviewPopup.CustomPopupPlacementCallback = PlaceStoredOverview;
        StoredOverviewPopup.IsOpen = true;
        UpdateStoredOverviewToggleButton();
    }

    // 控え一覧を開いておきたい状態か（開閉ボタンで開いたまま）。極小表示では出さない。
    private bool IsStoredPanelsAreaOpen => _isStoredOverviewWanted && _displayMode != DisplayMode.Micro;

    // 開閉ボタンの見た目。開いている間は緑の枠にし、矢印は一覧が出る側へ、開いている間はしまう側へ向ける。
    private void UpdateStoredOverviewToggleButton()
    {
        var isOpen = StoredOverviewPopup.IsOpen && !_isStoredOverviewClosing;
        var overviewOnLeft = isOpen ? _isStoredOverviewOnLeft : ShouldPlaceStoredOverviewOnLeft();
        var pointsLeft = isOpen ? !overviewOnLeft : overviewOnLeft;
        StoredOverviewToggleChevron.Text = pointsLeft ? "" : "";
        if (isOpen)
        {
            StoredOverviewToggleButton.Tag = "Active";
        }
        else
        {
            StoredOverviewToggleButton.ClearValue(TagProperty);
        }

        var side = overviewOnLeft ? "左" : "右";
        AutomationProperties.SetName(StoredOverviewToggleButton, isOpen ? "控えの一覧を閉じる" : "控えの一覧を開く");
        StoredOverviewToggleButton.ToolTip = isOpen
            ? "控えの一覧を閉じます。"
            : $"控えの一覧をパネルの{side}側に開きます。カードを選んでスロットの「ここに表示」を押すか、カードをスロットへドラッグして配置できます。";
        _microDialWindow?.SetStoredOverviewOpen(isOpen);
    }

    // 開いておきたい間は、最小化からの復帰・表示モードの切り替え・終了確認の取消のあとにも開き直す。
    private void ScheduleStoredOverviewAutoOpen()
    {
        CancelStoredOverviewAutoOpen();
        _storedOverviewAutoOpenTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
        {
            Interval = StoredOverviewAutoOpenDelay
        };
        _storedOverviewAutoOpenTimer.Tick += StoredOverviewAutoOpenTimer_Tick;
        _storedOverviewAutoOpenTimer.Start();
    }

    private void CancelStoredOverviewAutoOpen()
    {
        if (_storedOverviewAutoOpenTimer is null)
        {
            return;
        }

        _storedOverviewAutoOpenTimer.Stop();
        _storedOverviewAutoOpenTimer.Tick -= StoredOverviewAutoOpenTimer_Tick;
        _storedOverviewAutoOpenTimer = null;
    }

    private void StoredOverviewAutoOpenTimer_Tick(object? sender, EventArgs e)
    {
        CancelStoredOverviewAutoOpen();
        // 表示モードの切り替えアニメーション中は、ウィンドウが動き終わってから開く。
        if (_isModeTransitionRunning)
        {
            ScheduleStoredOverviewAutoOpen();
            return;
        }

        if (!IsStoredPanelsAreaOpen
            || WindowState == WindowState.Minimized
            || IsExitConfirmDialogOpen
            || StoredOverviewPopup.IsOpen && !_isStoredOverviewClosing)
        {
            return;
        }

        OpenStoredOverview();
    }

    private void CloseStoredOverview(bool animate)
    {
        CancelStoredOverviewAutoOpen();
        ClearAllCardDragDropHighlights();
        SelectOverviewStoredPanel(null);

        if (!StoredOverviewPopup.IsOpen)
        {
            UpdateStoredOverviewToggleButton();
            return;
        }

        if (!animate)
        {
            _isStoredOverviewClosing = false;
            StoredOverviewRoot.BeginAnimation(OpacityProperty, null);
            StoredOverviewTranslate.BeginAnimation(TranslateTransform.XProperty, null);
            StoredOverviewPopup.IsOpen = false;
            UpdateStoredOverviewToggleButton();
            return;
        }

        _isStoredOverviewClosing = true;
        UpdateStoredOverviewToggleButton();
        AnimateStoredOverview(show: false);
    }

    private void StoredOverviewPopup_Opened(object? sender, EventArgs e)
    {
        // 画面端で反対側へ回り込むこともあるので、実際に出た側を見てスライド方向を決める。
        UpdateStoredOverviewSide();
        StoredOverviewScrollViewer.ScrollToTop();
        StoredOverviewRoot.UpdateLayout();
        UpdateStoredOverviewRows();
        StoredOverviewTranslate.X = _isStoredOverviewOnLeft ? StoredOverviewSlideDistance : -StoredOverviewSlideDistance;
        AnimateStoredOverview(show: true);
        // 高さが確定したあとで、画面の下にはみ出さない位置を計算し直す。
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, RepositionStoredOverview);
    }

    // 縮小・極小表示では全 10 行（1〜50）を表示可能なまま維持し、折りたたみ時はスクロール領域の高さだけを
    // 前半 5 行分に抑えることで、領域を拡大せずにマウスホイールだけで上下スクロールできるようにする（スクロールバーは非表示）。
    // 下部のボタンを押したときだけ領域自体を拡大／折りたたみし、標準表示は常に全行を表示する。
    private void UpdateStoredOverviewRows()
    {
        var isCompact = _displayMode is DisplayMode.Compact or DisplayMode.Micro;
        var limitViewport = isCompact && !_isCompactOverviewExpanded;
        var pages = _statusStore.StoredPanelPages;
        var firstRowHeights = new List<double>(CompactOverviewVisibleRows);

        for (var index = 0; index < pages.Count; index++)
        {
            if (StoredOverviewPagesList.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement container)
            {
                container.Visibility = Visibility.Visible;
                if (index < CompactOverviewVisibleRows)
                {
                    var measuredHeight = container.ActualHeight > 0 ? container.ActualHeight : container.DesiredSize.Height;
                    firstRowHeights.Add(measuredHeight);
                }
            }
        }

        // 縮小・極小表示ではスクロールバーを表示せず、ホイール操作だけで上下移動できるようにする。
        StoredOverviewScrollViewer.VerticalScrollBarVisibility = isCompact
            ? ScrollBarVisibility.Hidden
            : ScrollBarVisibility.Auto;

        if (limitViewport)
        {
            StoredOverviewScrollViewer.MaxHeight = ComputeCompactOverviewViewportHeight(firstRowHeights, CompactOverviewVisibleRows);
        }
        else
        {
            StoredOverviewScrollViewer.ClearValue(MaxHeightProperty);
        }

        var hiddenSlots = pages.Skip(CompactOverviewVisibleRows).SelectMany(page => page.Slots).ToList();
        var hasMore = isCompact && hiddenSlots.Count > 0;
        StoredOverviewMoreButton.Visibility = hasMore ? Visibility.Visible : Visibility.Collapsed;
        if (!hasMore)
        {
            return;
        }

        var range = $"{hiddenSlots[0].Index}〜{hiddenSlots[^1].Index}";
        var registered = hiddenSlots.Count(slot => slot.HasContent);
        StoredOverviewMoreChevron.Text = _isCompactOverviewExpanded ? "" : "";
        StoredOverviewMoreText.Text = _isCompactOverviewExpanded
            ? $"{range} をたたむ"
            : registered > 0 ? $"{range} を表示（登録 {registered} 件）" : $"{range} を表示（すべて空き）";
        AutomationProperties.SetName(StoredOverviewMoreButton, StoredOverviewMoreText.Text);
    }

    internal static double ComputeCompactOverviewViewportHeight(IReadOnlyList<double> rowHeights, int visibleRows)
    {
        var count = Math.Max(1, visibleRows);
        var total = 0.0;
        for (var i = 0; i < count; i++)
        {
            var h = i < rowHeights.Count ? rowHeights[i] : 0.0;
            total += h > 1.0 ? h : CompactOverviewFallbackRowHeightDip;
        }

        return total;
    }

    internal static double ComputeStoredOverviewNextScrollOffset(
        double currentOffset,
        double scrollableHeight,
        int wheelDelta,
        double stepDip = StoredOverviewWheelStepDip)
    {
        if (scrollableHeight <= 0 || wheelDelta == 0)
        {
            return Math.Clamp(currentOffset, 0.0, Math.Max(0.0, scrollableHeight));
        }

        var notches = -wheelDelta / 120.0;
        var next = currentOffset + (notches * stepDip);
        return Math.Clamp(next, 0.0, scrollableHeight);
    }

    private void StoredOverviewScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (StoredOverviewScrollViewer.ScrollableHeight <= 0 || e.Delta == 0)
        {
            return;
        }

        var nextOffset = ComputeStoredOverviewNextScrollOffset(
            StoredOverviewScrollViewer.VerticalOffset,
            StoredOverviewScrollViewer.ScrollableHeight,
            e.Delta);
        StoredOverviewScrollViewer.ScrollToVerticalOffset(nextOffset);
        e.Handled = true;
    }

    private void StoredOverviewMoreButton_Click(object sender, RoutedEventArgs e)
    {
        _isCompactOverviewExpanded = !_isCompactOverviewExpanded;
        UpdateStoredOverviewRows();
        StoredOverviewScrollViewer.ScrollToTop();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, RepositionStoredOverview);
    }

    private void UpdateStoredOverviewSide()
    {
        try
        {
            var popupLeft = StoredOverviewRoot.PointToScreen(new Point()).X;
            var panelLeft = PanelFrameBorder.PointToScreen(new Point()).X;
            _isStoredOverviewOnLeft = popupLeft < panelLeft;
        }
        catch (InvalidOperationException)
        {
            _isStoredOverviewOnLeft = _storedOverviewPrefersLeft;
        }

        UpdateStoredOverviewToggleButton();
    }

    // パネルの側面からぬるっと引き出す。閉じるときは同じ方向へ少し戻しながら消す。
    private void AnimateStoredOverview(bool show)
    {
        var duration = show ? StoredOverviewOpenDuration : StoredOverviewCloseDuration;
        var ease = new CubicEase { EasingMode = show ? EasingMode.EaseOut : EasingMode.EaseIn };
        var hiddenOffset = _isStoredOverviewOnLeft ? StoredOverviewSlideDistance : -StoredOverviewSlideDistance;

        var slide = new DoubleAnimation(show ? 0 : hiddenOffset * 0.6, duration) { EasingFunction = ease };
        var fade = new DoubleAnimation(show ? 1 : 0, duration) { EasingFunction = ease };
        if (!show)
        {
            fade.Completed += (_, _) =>
            {
                // 閉じる途中で開き直されていれば何もしない。
                if (!_isStoredOverviewClosing)
                {
                    return;
                }

                _isStoredOverviewClosing = false;
                StoredOverviewPopup.IsOpen = false;
                UpdateStoredOverviewToggleButton();
            };
        }

        StoredOverviewTranslate.BeginAnimation(TranslateTransform.XProperty, slide);
        StoredOverviewRoot.BeginAnimation(OpacityProperty, fade);
        if (show)
        {
            AnimateStoredOverviewItemsIn();
        }
    }

    // 枠が滑り出るのに合わせて、控え1→控え2→… の段を順に少しずつ浮かび上がらせる。
    private void AnimateStoredOverviewItemsIn()
    {
        StoredOverviewRoot.UpdateLayout();
        var isCompactCollapsed = (_displayMode is DisplayMode.Compact or DisplayMode.Micro) && !_isCompactOverviewExpanded;
        var items = new List<FrameworkElement>();
        for (var index = 0; index < StoredOverviewPagesList.Items.Count; index++)
        {
            if (StoredOverviewPagesList.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement { Visibility: Visibility.Visible } container)
            {
                if (isCompactCollapsed && index >= CompactOverviewVisibleRows)
                {
                    // 折りたたみ時のスクロール領域下（21〜40）は最初から不透明にしておき、
                    // 開いた直後に下へスクロールしても即座に表示されるようにする。
                    container.BeginAnimation(OpacityProperty, null);
                    container.Opacity = 1;
                    container.RenderTransform = Transform.Identity;
                    continue;
                }

                items.Add(container);
            }
        }

        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            var rise = new TranslateTransform(0, StoredOverviewItemRise);
            item.RenderTransform = rise;
            // 開始待ちの間は基準値が見えるため、基準値を 0 にしてから 1 へ向けて動かす。
            item.Opacity = 0;

            var beginTime = StoredOverviewItemFirstDelay + TimeSpan.FromTicks(StoredOverviewItemStagger.Ticks * index);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            item.BeginAnimation(OpacityProperty, new DoubleAnimation(1, StoredOverviewItemDuration)
            {
                BeginTime = beginTime,
                EasingFunction = ease
            });
            rise.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, StoredOverviewItemDuration)
            {
                BeginTime = beginTime,
                EasingFunction = ease
            });
        }
    }

    private CustomPopupPlacement[] PlaceStoredOverview(Size popupSize, Size targetSize, Point offset)
    {
        // 引数の単位は DPI によって物理ピクセルになるため、パネルの実寸（DIP）との比で換算して使う。
        var unitsPerDip = PanelFrameBorder.ActualWidth > 0 ? targetSize.Width / PanelFrameBorder.ActualWidth : 1;
        var extraGap = IsMicroDialActive ? MicroStoredOverviewExtraGapDip : 0;
        var gap = (StoredOverviewGap + extraGap) * unitsPerDip;
        var shift = GetStoredOverviewVerticalShift(popupSize.Height / unitsPerDip) * unitsPerDip;
        var right = new CustomPopupPlacement(new Point(targetSize.Width + gap, shift), PopupPrimaryAxis.Horizontal);
        var left = new CustomPopupPlacement(new Point(-popupSize.Width - gap, shift), PopupPrimaryAxis.Horizontal);
        return _storedOverviewPrefersLeft ? [left, right] : [right, left];
    }

    // 一覧の上端はパネルの上端に揃える（区切り線を足しても上の位置が動かないように）。
    // 画面（作業領域）の下にはみ出すときだけ上へずらし、作業領域の上端より上へは出さない。
    // 戻り値はパネルの上端からのずれ（DIP）。
    private double GetStoredOverviewVerticalShift(double popupHeight)
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero || !_windowArranger.TryGetMonitorWorkAreaForWindow(handle, out var workArea))
        {
            return 0;
        }

        Point panelTop;
        try
        {
            panelTop = PanelFrameBorder.PointToScreen(new Point());
        }
        catch (InvalidOperationException)
        {
            return 0;
        }

        var scale = VisualTreeHelper.GetDpi(this).DpiScaleY;
        var popupHeightPx = popupHeight * scale;
        var top = panelTop.Y;
        // 下端を先に作業領域へ収め、それでも上にはみ出すなら上端を優先する（入りきらない分は一覧がスクロールする）。
        top = Math.Min(top, workArea.Top + workArea.Height - popupHeightPx);
        top = Math.Max(top, workArea.Top);
        return (top - panelTop.Y) / scale;
    }

    // 基本はパネルの右側。右に一覧の幅ぶんの空きが無いときだけ左側へ出す
    // （左右どちらにも入りきらないときは、空きが広い側）。
    private bool ShouldPlaceStoredOverviewOnLeft()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero
            || !_windowArranger.TryGetWindowBounds(handle, out var window)
            || !_windowArranger.TryGetMonitorWorkAreaForWindow(handle, out var workArea))
        {
            return false;
        }

        // 作業領域とウィンドウ境界は物理ピクセルなので、一覧の幅も DPI 倍率で換算して比べる。
        var requiredSpace = (StoredOverviewRoot.Width + StoredOverviewGap) * VisualTreeHelper.GetDpi(this).DpiScaleX;
        var leftSpace = window.Left - workArea.Left;
        var rightSpace = workArea.Left + workArea.Width - (window.Left + window.Width);
        if (rightSpace >= requiredSpace)
        {
            return false;
        }

        return leftSpace >= requiredSpace || leftSpace > rightSpace;
    }

    // 高さはパネルに揃えず中身に合わせる。画面の作業領域より高くなるときだけ、上限で止めて一覧をスクロールさせる。
    private void UpdateStoredOverviewMaxHeight()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero || !_windowArranger.TryGetMonitorWorkAreaForWindow(handle, out var workArea))
        {
            StoredOverviewRoot.ClearValue(MaxHeightProperty);
            return;
        }

        StoredOverviewRoot.MaxHeight = Math.Max(200, workArea.Height / VisualTreeHelper.GetDpi(this).DpiScaleY);
    }

    // Popup はオーナーの移動に追従しないため、オフセットを揺らして再配置させる。
    private void RepositionStoredOverview()
    {
        if (!StoredOverviewPopup.IsOpen)
        {
            // 閉じている間も、ボタンの矢印は「今開いたら出る側」に合わせておく。
            UpdateStoredOverviewToggleButton();
            return;
        }

        UpdateStoredOverviewMaxHeight();
        UpdateStoredOverviewRows();
        // パネルを動かして右側に空きができたら右へ戻す（逆に右が足りなくなれば左へ）。
        _storedOverviewPrefersLeft = ShouldPlaceStoredOverviewOnLeft();
        var offset = StoredOverviewPopup.HorizontalOffset;
        StoredOverviewPopup.HorizontalOffset = offset + 0.01;
        StoredOverviewPopup.HorizontalOffset = offset;
        UpdateStoredOverviewSide();
    }

    // タイルのダブルクリックで名前の変更（本体パネルの入力ダイアログ）を開く。
    private void StoredOverviewTile_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2 || sender is not FrameworkElement { Tag: StoredPanelSlot { HasContent: true } storedPanel })
        {
            return;
        }

        // 2 回目の MouseUp で選択が切り替わらないようにする（1 回目で付いた選択はダイアログを開くときに外す）。
        _suppressNextOverviewTileClick = true;
        ShowStoredRenameDialog(storedPanel);
        e.Handled = true;
    }

    private void StoredOverviewTile_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_suppressNextOverviewTileClick)
        {
            _suppressNextOverviewTileClick = false;
            e.Handled = true;
            return;
        }

        // ドラッグで配置した直後の MouseUp は選択操作として扱わない。
        if (IsSlotFocusSuppressedByDrag() || sender is not FrameworkElement { Tag: StoredPanelSlot storedPanel })
        {
            return;
        }

        ToggleOverviewStoredPanelSelection(storedPanel);
        e.Handled = true;
    }

    // 選んだカードをもう一度押すと選択を解く。空きカードは選べない。
    private void ToggleOverviewStoredPanelSelection(StoredPanelSlot storedPanel)
    {
        SelectOverviewStoredPanel(storedPanel.HasContent && !ReferenceEquals(_selectedOverviewStoredPanel, storedPanel)
            ? storedPanel
            : null);
    }

    private void StoredOverviewTile_DragEnter(object sender, DragEventArgs e)
    {
        if (!CanDropOnStoredOverviewTile(sender, e)
            || (sender as FrameworkElement)?.Tag is not StoredPanelSlot targetPanel)
        {
            ClearAllCardDragDropHighlights();
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        SetDropTargetOverviewStoredPanel(targetPanel);
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
    }

    // ドラッグ系はタイルの Preview（トンネル）イベントで受ける。名前などの子要素の上でも、子より先にタイルが受け付ける。
    // 子要素の間を移るたびに Leave が来るので、厳密にタイルの内側にあるときだけ無視し、境界上や外へ出たら即座にドロップ先状態を解除する。
    private void StoredOverviewTile_DragLeave(object sender, DragEventArgs e)
    {
        if (IsDragPointInside(sender, e))
        {
            return;
        }

        if ((sender as FrameworkElement)?.Tag is StoredPanelSlot targetPanel
            && ReferenceEquals(_dropTargetOverviewStoredPanel, targetPanel))
        {
            SetDropTargetOverviewStoredPanel(null);
        }
    }

    private void StoredOverviewTile_DragOver(object sender, DragEventArgs e)
    {
        if (CanDropOnStoredOverviewTile(sender, e)
            && (sender as FrameworkElement)?.Tag is StoredPanelSlot targetPanel)
        {
            e.Effects = DragDropEffects.Move;
            SetDropTargetOverviewStoredPanel(targetPanel);
        }
        else
        {
            e.Effects = DragDropEffects.None;
            ClearAllCardDragDropHighlights();
        }

        e.Handled = true;
    }

    // タイル上では PreviewDragOver が e.Handled = true にするため、このバブルハンドラには
    // タイル同士の隙間や余白をドラッグ通過したときだけ届く。隙間へ抜けた瞬間に前のタイルの枠を消す。
    private void StoredOverviewRoot_DragOver(object sender, DragEventArgs e)
    {
        ClearStoredOverviewTileDropHighlight();
        e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private void StoredOverviewRoot_DragLeave(object sender, DragEventArgs e)
    {
        if (IsDragPointInside(sender, e))
        {
            return;
        }

        ClearStoredOverviewTileDropHighlight();
    }

    private static bool IsDragPointInside(object sender, DragEventArgs e)
    {
        return sender is FrameworkElement element
            && IsPointStrictlyInside(e.GetPosition(element), element.RenderSize);
    }

    // WPF の DragLeave は要素の縁（0 や Width/Height ちょうど、または DPI 丸め誤差で 1 DIP 未満内側）で
    // 発火する。Rect.Contains のような閉区間判定では外へ出たのに true になり枠が残留するため、
    // 四辺から 1 DIP 内側の厳密な内部だけを「子要素間の移動」とみなす。
    internal static bool IsPointStrictlyInside(Point point, Size renderSize)
    {
        const double edgeMargin = 1.0;
        return renderSize.Width > edgeMargin * 2
            && renderSize.Height > edgeMargin * 2
            && point.X > edgeMargin
            && point.Y > edgeMargin
            && point.X < renderSize.Width - edgeMargin
            && point.Y < renderSize.Height - edgeMargin;
    }

    private void StoredOverviewTile_Drop(object sender, DragEventArgs e)
    {
        ClearAllCardDragDropHighlights();
        e.Handled = true;
        if (!CanDropOnStoredOverviewTile(sender, e)
            || e.Data.GetData("StoredPanelSlot") is not StoredPanelSlot sourcePanel
            || (sender as FrameworkElement)?.Tag is not StoredPanelSlot targetPanel)
        {
            e.Effects = DragDropEffects.None;
            return;
        }

        // 選択は位置（スロット）に付いているので、内容が動く前に解いておく。
        SelectOverviewStoredPanel(null);

        if (targetPanel.IsReserved)
        {
            ShowReservedSlotConfirmDialogForMove(sourcePanel, targetPanel);
            return;
        }

        ExecuteStoredOverviewTileDrop(sourcePanel, targetPanel);
    }

    private void ExecuteStoredOverviewTileDrop(StoredPanelSlot sourcePanel, StoredPanelSlot targetPanel)
    {
        var title = sourcePanel.DisplayTitle;
        var targetTitle = targetPanel.DisplayTitle;
        if (!_statusStore.TryMoveStoredPanelInOverview(sourcePanel, targetPanel, out var swapped))
        {
            return;
        }

        _statusStore.Message = swapped
            ? $"「{title}」と「{targetTitle}」の控えを入れ替えました。"
            : $"「{title}」を{_statusStore.FormatStoredDestinationLabel(targetPanel)}へ移動しました。";
        RefreshAuxiliaryUi();
    }

    private void ShowReservedSlotConfirmDialogForMove(StoredPanelSlot sourcePanel, StoredPanelSlot targetPanel)
    {
        var reservedSlotName = targetPanel.ReservedBySlotName;
        var reservedTitle = targetPanel.ReservedProjectTitle;
        var section = _statusStore.GetStoredSectionForSlot(targetPanel);
        var sectionHint = string.IsNullOrEmpty(section.Header)
            ? "同じ領域"
            : $"「{section.Header}」";

        ShowReservedSlotConfirmDialog(
            title: "予約中の位置へ移動しますか？",
            message: $"控え {targetPanel.Label} 番は、スロット {reservedSlotName}「{reservedTitle}」の元の位置として予約中です。",
            subText: $"ここへ「{sourcePanel.DisplayTitle}」を移動すると、スロット {reservedSlotName} を控えに戻したときは{sectionHint}内の別の空き位置へ戻ります。",
            confirmButtonText: "ここへ移動する",
            onConfirm: () => ExecuteStoredOverviewTileDrop(sourcePanel, targetPanel));
    }

    private void ShowReservedSlotConfirmDialogForRegister(StoredPanelSlot targetPanel)
    {
        var reservedSlotName = targetPanel.ReservedBySlotName;
        var reservedTitle = targetPanel.ReservedProjectTitle;
        var section = _statusStore.GetStoredSectionForSlot(targetPanel);
        var sectionHint = string.IsNullOrEmpty(section.Header)
            ? "同じ領域"
            : $"「{section.Header}」";

        ShowReservedSlotConfirmDialog(
            title: "予約中の位置へ登録しますか？",
            message: $"控え {targetPanel.Label} 番は、スロット {reservedSlotName}「{reservedTitle}」の元の位置として予約中です。",
            subText: $"ここへ別のフォルダを登録すると、スロット {reservedSlotName} を控えに戻したときは{sectionHint}内の別の空き位置へ戻ります。",
            confirmButtonText: "ここへ登録する",
            onConfirm: () => SelectStoredPanelFolder(targetPanel));
    }

    private void ShowReservedSlotConfirmDialog(
        string title,
        string message,
        string subText,
        string confirmButtonText,
        Action onConfirm)
    {
        SuspendMicroDialForMainOverlay(expandForRename: true);
        _pendingReservedSlotConfirmAction = onConfirm;
        ReservedSlotConfirmTitleText.Text = title;
        ReservedSlotConfirmMessageText.Text = message;
        ReservedSlotConfirmSubText.Text = subText;
        ConfirmReservedSlotConfirmButton.Content = confirmButtonText;
        ReservedSlotConfirmOverlay.Visibility = Visibility.Visible;
        ActivatePanelWindow();
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (ReservedSlotConfirmOverlay.Visibility != Visibility.Visible)
            {
                return;
            }

            Activate();
            CancelReservedSlotConfirmButton.Focus();
        });
    }

    private void HideReservedSlotConfirmDialog()
    {
        _pendingReservedSlotConfirmAction = null;
        ReservedSlotConfirmOverlay.Visibility = Visibility.Collapsed;
        ResumeMicroDialAfterMainOverlay(restoreRenameViewport: true);
    }

    private void ConfirmReservedSlotConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        var action = _pendingReservedSlotConfirmAction;
        HideReservedSlotConfirmDialog();
        action?.Invoke();
    }

    private void CancelReservedSlotConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        HideReservedSlotConfirmDialog();
    }

    private void ReservedSlotConfirmOverlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        HideReservedSlotConfirmDialog();
        e.Handled = true;
    }

    private void ReservedSlotConfirmCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
    }

    private bool CanDropOnStoredOverviewTile(object sender, DragEventArgs e)
    {
        return !_isBusy
            && e.Data.GetData("StoredPanelSlot") is StoredPanelSlot { HasContent: true } sourcePanel
            && (sender as FrameworkElement)?.Tag is StoredPanelSlot targetPanel
            && !ReferenceEquals(sourcePanel, targetPanel);
    }

    // ドロップ先ハイライトを Border のローカル値ではなく StoredPanelSlot.IsDropTarget（DataTrigger）で単一管理する。
    // これにより、同時に 2 枚以上が光ったり、ローカル値が残って解除不能になったりする不具合を構造上なくす。
    private void SetDropTargetOverviewStoredPanel(StoredPanelSlot? storedPanel)
    {
        if (ReferenceEquals(_dropTargetOverviewStoredPanel, storedPanel))
        {
            if (storedPanel is not null)
            {
                ClearSlotCardDropHighlight();
                ClearTrackedStoredPanelTabDropHighlight();
            }

            return;
        }

        ClearAllCardDragDropHighlights();
        _dropTargetOverviewStoredPanel = storedPanel;
        if (storedPanel is not null)
        {
            storedPanel.IsDropTarget = true;
        }
    }

    private async Task ShowStoredPanelFromOverviewAsync(StoredPanelSlot storedPanel, WindowSlot targetSlot)
    {
        // 表示すると元のスロット内容がこの控えへ入れ替わるため、選択は先に解いておく。
        SelectOverviewStoredPanel(null);
        await ShowStoredPanelAsync(storedPanel, targetSlot);
    }

    private void SelectOverviewStoredPanel(StoredPanelSlot? storedPanel)
    {
        if (_selectedOverviewStoredPanel is not null)
        {
            _selectedOverviewStoredPanel.IsOverviewSelected = false;
        }

        _selectedOverviewStoredPanel = storedPanel;
        UpdateStoredAssignState();
        _microDialWindow?.SetPendingStoredPanel(storedPanel);
        if (storedPanel is not null)
        {
            storedPanel.IsOverviewSelected = true;
            StoredOverviewHintText.Text = $"「{storedPanel.DisplayTitle}」を表示するスロットを押す";
            StoredOverviewHintText.ToolTip = $"本体のスロット A〜D が「ここに表示」に変わります。押したスロットに「{storedPanel.DisplayTitle}」を表示します（Esc か、もう一度カードを押すと取消）。";
            return;
        }

        StoredOverviewHintText.Text = "カードを選んでスロットへ（ドラッグでも可）";
        StoredOverviewHintText.ToolTip = "カードを選ぶと本体のスロット A〜D が「ここに表示」に変わり、押したスロットに表示します。カードをスロットへドラッグしても配置できます。右クリックで登録・名前の変更・クリアと、行の上への区切り線の追加ができます。";
    }

    private async void RefreshTimer_Tick(object? sender, EventArgs e)
    {
        try
        {
            RefreshAiElapsed();
            await RefreshSlotsAsync();
        }
        catch (Exception ex)
        {
            // async void のためここで捕捉しないと未処理例外でアプリごと落ちる。
            // 周期更新の 1 回失敗は致命的ではないので記録して次周回に任せる。
            DiagnosticLog.Write(ex);
        }
    }

    private async Task RefreshSlotsAsync(bool allowDuringBusy = false)
    {
        if (_refreshCancellation.IsCancellationRequested
            || _isRefreshInFlight
            || _isBusy && !allowDuringBusy)
        {
            return;
        }

        if (!allowDuringBusy && DateTimeOffset.UtcNow < _suppressPeriodicRefreshUntil)
        {
            return;
        }

        _isRefreshInFlight = true;
        try
        {
            await _statusStore.RefreshWindowStatusesAsync(_windowEnumerator, _refreshCancellation.Token);

            // 直接の最大化・復元・最小化を、自動補正より先にパネルへ反映する。
            if (ReconcileExternalWindowFocus())
            {
                return;
            }

            var reattachedCount = ReattachExistingVsCodeWindowsToMissingSlots();
            if (reattachedCount > 0 && ReconcileExternalWindowFocus())
            {
                return;
            }

            if (reattachedCount > 0
                && CanReapplyPostLaunchArrangement()
                && _windowArranger.NeedsArrange(_statusStore.Slots, _statusStore.Config.Gap, GetActiveMonitorIndex()))
            {
                await ArrangeSlotsOnActiveMonitorWithSettlingAsync();
            }

            // 遷移中は既存の背景保持を優先し、Z 順へ触れない。安定後の周期更新では
            // 実際に 4 面がフォーカス 1 面より上へ出た場合だけ、該当窓を背後へ戻す。
            if (_focusSwitchArrangeCancellation is null
                && _focusedZOrderVerificationCancellation is null)
            {
                RepairAllFocusedZOrdersIfNeeded();
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _isRefreshInFlight = false;
            RefreshAuxiliaryUi();
        }
    }

    private int ReattachExistingVsCodeWindowsToMissingSlots()
    {
        if (!_statusStore.Config.UseDedicatedUserDataDirs)
        {
            return 0;
        }


        var assignedHandles = _statusStore.Slots
            .Where(slot => slot.WindowHandle != IntPtr.Zero && _windowEnumerator.IsLiveWindow(slot.WindowHandle))
            .Select(slot => slot.WindowHandle)
            .ToHashSet();
        var reattachedCount = 0;

        foreach (var slot in _statusStore.Slots.Where(slot =>
                     slot.IsVsCodeApplication
                     && slot.WindowStatus == SlotWindowStatus.Missing))
        {
            var window = _vscodeLauncher.TryFindExistingSlotWindow(slot, _statusStore.Config);
            if (window is null || assignedHandles.Contains(window.Handle))
            {
                continue;
            }

            _statusStore.AssignWindow(slot, window);
            assignedHandles.Add(window.Handle);
            reattachedCount++;
        }

        if (reattachedCount > 0)
        {
            _statusStore.Message = $"{reattachedCount}個の既に開いていた VS Code ウィンドウをスロットへ再接続しました。";
        }

        return reattachedCount;
    }

    private int ArrangeSlotsOnActiveMonitor(bool bringPanelAfterArrange = true, bool applyLayersAfterArrange = true)
    {
        var arranged = _windowArranger.Arrange(_statusStore.Slots, _statusStore.Config.Gap, GetActiveMonitorIndex());
        if (applyLayersAfterArrange)
        {
            ApplyManagedWindowLayers(bringPanelAfterArrange);
        }

        RefreshAuxiliaryUi();
        return arranged;
    }

    private int ArrangeSlotsOnActiveMonitorQuietly()
    {
        if (ReconcileExternalWindowFocus() || _focusSwitchArrangeCancellation is not null
            || IsAnyMouseButtonPressed() || _panelFocusRequestsInFlight > 0)
        {
            return 0;
        }
        // settling 補正は演出ではないので、復元が必要でもアニメーションさせず無音で整える。
        return _windowArranger.Arrange(_statusStore.Slots, _statusStore.Config.Gap, GetActiveMonitorIndex(), animateRestore: false);
    }

    private void ArrangeSlotsAfterPanelStateChange()
    {
        if (!FocusedSlots().Any())
        {
            ArrangeSlotsOnActiveMonitor();
            return;
        }

        // 非フォーカスを各ディスプレイの象限へ並べ（Arrange は IsFocused をスキップ）、
        // 各ディスプレイのフォーカスを最大化・前面に立て直す。
        ArrangeSlotsOnActiveMonitor(false);
        ReassertAllFocusedSlots();
        SchedulePanelToFront();
        RefreshAuxiliaryUi();
    }

    // パネル入替など、フォーカス（各ディスプレイ 1 面）を保ったまま行う再配置の settling 版。
    private async Task ArrangeSlotsAfterPanelStateChangeWithSettlingAsync()
    {
        ArrangeSlotsAfterPanelStateChange();
        await SettleArrangementPreservingFocusAsync();
    }

    // ディスプレイ間で DPI/解像度が異なると、配置直後の WM_DPICHANGED でサイズが上書きされ
    // 4 面セルがくずれるため、ズレを検出したときだけ静かに再補正する。NeedsArrange は
    // フォーカス中スロットを対象外にするので、フォーカスがあっても安全に走る。
    private async Task SettleArrangementPreservingFocusAsync()
    {
        foreach (var delay in ImmediateArrangeSettleDelays)
        {
            await Task.Delay(delay);
            if (_areWindowsHidden || WindowState == WindowState.Minimized)
            {
                return;
            }

            if (!_windowArranger.NeedsArrange(_statusStore.Slots, _statusStore.Config.Gap, GetActiveMonitorIndex()))
            {
                continue;
            }

            ArrangeSlotsOnActiveMonitorQuietly();
        }
    }

    private async Task<int> ArrangeSlotsOnActiveMonitorWithSettlingAsync(bool bringPanelAfterArrange = true)
    {
        var arranged = ArrangeSlotsOnActiveMonitor(bringPanelAfterArrange);
        foreach (var delay in ImmediateArrangeSettleDelays)
        {
            await Task.Delay(delay);
            if (!CanReapplyPostLaunchArrangement()
                || !_windowArranger.NeedsArrange(_statusStore.Slots, _statusStore.Config.Gap, GetActiveMonitorIndex()))
            {
                continue;
            }

            arranged = ArrangeSlotsOnActiveMonitorQuietly();
        }

        SchedulePostLaunchArrangeRetries(bringPanelAfterArrange);
        return arranged;
    }

    private void SchedulePostLaunchArrangeRetries(bool bringPanelAfterArrange)
    {
        CancelScheduledPostLaunchArrange();
        if (_areWindowsHidden || WindowState == WindowState.Minimized)
        {
            return;
        }

        var cancellation = new CancellationTokenSource();
        _postLaunchArrangeCancellation = cancellation;
        _ = ReapplyArrangementAfterLaunchAsync(bringPanelAfterArrange, cancellation.Token);
    }

    private void CancelScheduledPostLaunchArrange()
    {
        _postLaunchArrangeCancellation?.Cancel();
        _postLaunchArrangeCancellation?.Dispose();
        _postLaunchArrangeCancellation = null;
    }

    private async Task ReapplyArrangementAfterLaunchAsync(bool bringPanelAfterArrange, CancellationToken cancellationToken)
    {
        try
        {
            foreach (var delay in PostLaunchArrangeRetryDelays)
            {
                await Task.Delay(delay, cancellationToken);
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                await Dispatcher.InvokeAsync(() =>
                {
                    if (cancellationToken.IsCancellationRequested
                        || !CanReapplyPostLaunchArrangement()
                        || !_windowArranger.NeedsArrange(_statusStore.Slots, _statusStore.Config.Gap, GetActiveMonitorIndex()))
                    {
                        return;
                    }

                    ArrangeSlotsOnActiveMonitorQuietly();
                }, DispatcherPriority.Background);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private bool CanReapplyPostLaunchArrangement()
    {
        return !_areWindowsHidden
            && WindowState != WindowState.Minimized
            && !_statusStore.Slots.Any(slot => slot.IsFocused);
    }

    private int ArrangeSlotsExceptOnActiveMonitor(
        WindowSlot excludedSlot,
        bool refreshAuxiliaryUiAfterArrange = true)
    {
        // フォーカスイン（ズームイン演出）に随伴する背面整列。前面では新フォーカスの最大化アニメ
        // だけを見せたいので、旧フォーカスの復元などはアニメーションさせず背面で速やかに済ませる。
        var arranged = _windowArranger.ArrangeExcept(
            _statusStore.Slots,
            excludedSlot,
            _statusStore.Config.Gap,
            GetActiveMonitorIndex(),
            animateRestore: false,
            keepAboveHandle: excludedSlot.WindowHandle);
        if (refreshAuxiliaryUiAfterArrange)
        {
            RefreshAuxiliaryUi();
        }

        return arranged;
    }

    // 1 面フォーカス中のスロット（C）を通常帯のまま一切動かさず、
    // 自プロセスの DWM サムネイル盾（パネル直下）の裏側で旧フォーカス等の他スロットを 4 面へ戻す。
    // 最背面指定中や管理外アプリ（ブラウザ等）が前面にあるときは盾を表示しない。
    private Task<int> ArrangeSlotsExceptBehindFocusAsync(
        WindowSlot focusedSlot,
        CancellationToken cancellationToken)
    {
        var useShield = ShouldShieldFocusedWindowDuringBackgroundRestore(focusedSlot);
        return _windowArranger.ArrangeExceptBehindFocusAsync(
            _statusStore.Slots,
            focusedSlot,
            _statusStore.Config.Gap,
            GetActiveMonitorIndex(),
            keepAboveHandle: focusedSlot.WindowHandle,
            tryBeginShield: useShield ? TryBeginFocusSwitchShield : null,
            endShield: useShield ? EndFocusSwitchShield : null,
            cancellationToken: cancellationToken);
    }

    private bool TryBeginFocusSwitchShield(IntPtr focusedWindowHandle)
    {
        return _focusSwitchShieldWindow.TryShowBehind(focusedWindowHandle, GetFocusShieldOverlayHandles());
    }

    private void EndFocusSwitchShield()
    {
        _focusSwitchShieldWindow.Hide();
    }

    private bool ShouldShieldFocusedWindowDuringBackgroundRestore(WindowSlot? focusedSlot)
    {
        if (focusedSlot is null
            || focusedSlot.WindowHandle == IntPtr.Zero
            || !focusedSlot.IsFocused
            || _managedWindowLayerMode == WindowSlot.SlotWindowLayerMode.Backmost)
        {
            return false;
        }

        return !_windowArranger.IsObscuredByExternalWindow(focusedSlot.WindowHandle, GetManagedWindowHandles());
    }

    private IReadOnlyList<IntPtr> GetFocusShieldOverlayHandles()
    {
        var handles = new List<IntPtr>(2);
        if (IsMicroDialActive && _microDialWindow is not null)
        {
            var dialHandle = _microDialWindow.Handle;
            if (dialHandle != IntPtr.Zero)
            {
                handles.Add(dialHandle);
            }
        }
        else if (WindowState != WindowState.Minimized)
        {
            var panelHandle = new WindowInteropHelper(this).Handle;
            if (panelHandle != IntPtr.Zero)
            {
                handles.Add(panelHandle);
            }
        }

        var overlayHandle = _focusNameOverlay.Handle;
        if (overlayHandle != IntPtr.Zero)
        {
            handles.Add(overlayHandle);
        }

        return handles;
    }

    private void ReleaseTemporaryFocusShieldImmediate()
    {
        _focusSwitchShieldWindow.Hide();
    }

    private void PrepareFocusTransitionBackdrop(WindowSlot focusSlot, bool arrangeOtherSlotsFirst)
    {
        if (_areWindowsHidden || focusSlot.WindowHandle == IntPtr.Zero)
        {
            return;
        }

        if (arrangeOtherSlotsFirst)
        {
            ArrangeSlotsExceptOnActiveMonitor(focusSlot, false);
        }

        var monitor = GetSlotMonitorIndex(focusSlot);
        var preserveFocusedCover = _statusStore.Slots.Any(slot =>
            slot.IsFocused
            && slot.WindowHandle != IntPtr.Zero
            && GetSlotMonitorIndex(slot) == monitor);

        if (!preserveFocusedCover)
        {
            foreach (var slot in _statusStore.Slots)
            {
                // 最小化中の窓は下地にならないので触らない。BringToFrontWithoutTopmost は最小化窓を
                // SW_RESTORE で戻すため、1 面フォーカス中にウィンドウの最小化ボタンで閉じた D が
                // 「最大化」で復元されてアクティブになり、同期処理がそれを手動最大化と判定して、
                // クリックした C ではなく D をフォーカス表示に戻してしまう（2026-11-30 不具合）。
                // 最小化窓は C の最大化後の背面整列（ArrangeSlotsExceptBehindFocusAsync）が、
                // 最大化を経由させずに C の裏で 4 面の象限へ戻す。
                if (ReferenceEquals(slot, focusSlot)
                    || slot.WindowHandle == IntPtr.Zero
                    || GetSlotMonitorIndex(slot) != monitor
                    || _windowArranger.IsMinimized(slot.WindowHandle))
                {
                    continue;
                }

                _windowArranger.BringToFrontWithoutTopmost(slot.WindowHandle);
            }
        }

        // 旧フォーカス自身は、新しい最大化が覆い切るまで全面の下地として残す。
        // 新しい対象だけをその上へ置き、旧窓や他タイルの z-order は動かさない。
        if (!focusSlot.IsFocused)
        {
            _windowArranger.BringToFrontWithoutTopmost(focusSlot.WindowHandle);
        }
    }

    private void ApplyManagedWindowLayers(bool bringPanelAfterChange = true)
    {
        SetManagedWindowLayer(_managedWindowLayerMode, bringPanelAfterChange);
    }

    private void SetManagedWindowLayerState(WindowSlot.SlotWindowLayerMode layerMode)
    {
        _managedWindowLayerMode = layerMode;
        foreach (var slot in _statusStore.Slots)
        {
            slot.WindowLayerMode = layerMode;
        }
    }

    private bool SetManagedWindowLayer(
        WindowSlot.SlotWindowLayerMode layerMode,
        bool bringPanelAfterChange = true)
    {
        SetManagedWindowLayerState(layerMode);
        var appliedAny = false;

        foreach (var slot in _statusStore.Slots)
        {
            appliedAny |= ApplyLayerToSlot(slot, layerMode, false);
        }

        if (bringPanelAfterChange)
        {
            SchedulePanelToFront();
        }

        return appliedAny;
    }

    private bool ApplyLayerToSlot(
        WindowSlot slot,
        WindowSlot.SlotWindowLayerMode layerMode,
        bool bringPanelAfterChange = true,
        bool bringToFrontOnce = false)
    {
        if (slot.WindowHandle == IntPtr.Zero)
        {
            slot.WindowLayerMode = layerMode;
            return false;
        }

        var applied = layerMode switch
        {
            WindowSlot.SlotWindowLayerMode.Topmost => bringToFrontOnce
                ? _windowArranger.BringToFrontOnce(slot.WindowHandle)
                : _windowArranger.BringToFrontWithoutTopmost(slot.WindowHandle),
            WindowSlot.SlotWindowLayerMode.Backmost => _windowArranger.SetBackmost(slot.WindowHandle),
            _ => false
        };

        if (bringPanelAfterChange)
        {
            SchedulePanelToFront();
        }

        return applied;
    }

    private void BringPanelToFront()
    {
        BringPanelToFrontImmediate();
    }

    private void ActivatePanelWindow()
    {
        if (WindowState == WindowState.Minimized)
        {
            // タスクバーから戻すときと同じく、ボタンから広がって元の位置に収まる演出で戻す。
            ArmRestoreRevealBeforeProgrammaticRestore();
            WindowState = WindowState.Normal;
        }

        Show();
        Activate();
        BringPanelToFront();
    }

    private void BringPanelToFrontImmediate()
    {
        if (WindowState == WindowState.Minimized)
        {
            return;
        }

        if (IsMicroDialActive)
        {
            _microDialWindow?.ShowTopmost();
            return;
        }

        var panelHandle = new WindowInteropHelper(this).Handle;
        if (panelHandle == IntPtr.Zero)
        {
            return;
        }

        if (!Topmost)
        {
            Topmost = true;
        }

        _windowArranger.BringToFront(panelHandle);
    }

    // 表示モードの切り替え本体（部品の出し入れと目標の大きさ・位置）。見せ方のアニメーションは MainWindow.ModeTransition.cs の SetDisplayMode。
    private void SetDisplayModeCore(DisplayMode mode, bool updateMessage = true)
    {
        CancelInlineTitleClick();
        if (_displayMode == mode)
        {
            UpdateDisplayModeChrome();
            UpdateCompactPanelFrame();
            RefreshAuxiliaryUi();
            return;
        }

        var previousMode = _displayMode;

        if (mode == DisplayMode.Standard)
        {
            CloseSlotCliPickerPopup();
            StopPanelLocateEmphasis();
            ClearCompactPanelFrame();
            try
            {
                Dispatcher.Invoke(static () => { }, DispatcherPriority.Render);
            }
            catch (Exception ex)
            {
                DiagnosticLog.Write(ex);
            }
        }

        if (previousMode == DisplayMode.Standard)
        {
            RememberStandardWindowMetrics();
        }

        var preModeChangeBounds = GetCurrentWindowBounds();

        _displayMode = mode;
        // 控えの選択は表示モードごとの操作なので、切り替えたら持ち越さない。
        SelectOverviewStoredPanel(null);

        var isStandard = mode == DisplayMode.Standard;
        var isCompact = mode == DisplayMode.Compact;
        var isMicro = mode == DisplayMode.Micro;

        StandardSlotsGrid.Visibility = isStandard ? Visibility.Visible : Visibility.Collapsed;
        CompactBarPanel.Visibility = isCompact ? Visibility.Visible : Visibility.Collapsed;
        MicroPanel.Visibility = isMicro ? Visibility.Visible : Visibility.Collapsed;
        // AI アプリと控え一覧の開閉ボタンの行。極小表示には置かない。
        StoredPanelsRowGrid.Visibility = isMicro ? Visibility.Collapsed : Visibility.Visible;
        // 一覧はパネルの大きさと配置先（標準はカード全体、縮小はカード右端の案内）が変わるので、切り替えたら一度閉じて開き直す。
        CloseStoredOverview(animate: false);
        if (IsStoredPanelsAreaOpen)
        {
            ScheduleStoredOverviewAutoOpen();
        }
        CloseSlotCliPickerPopup();
        FooterControlsGrid.Visibility = isStandard ? Visibility.Visible : Visibility.Collapsed;
        // タイトルバーのツール群。縮小表示では、押せばすぐ外部で開く「ダウンロード」と「PR 受信箱」だけを出し、
        // モーダルを開くもの（システムモニタ・設定・ヘルプ）は標準表示だけにする。極小表示はすべて隠す。
        TitleBarToolButtonsPanel.Visibility = isMicro ? Visibility.Collapsed : Visibility.Visible;
        SystemMonitorButton.Visibility = isStandard ? Visibility.Visible : Visibility.Collapsed;
        SettingsButton.Visibility = isStandard ? Visibility.Visible : Visibility.Collapsed;
        HelpButton.Visibility = isStandard ? Visibility.Visible : Visibility.Collapsed;
        if (!isStandard && SystemMonitorOverlay.Visibility == Visibility.Visible)
        {
            HideSystemMonitorDialog();
        }
        StandardJumpButton.Visibility = isCompact || isMicro ? Visibility.Visible : Visibility.Collapsed;
        CompactJumpButton.Visibility = isMicro ? Visibility.Visible : Visibility.Collapsed;
        MicroJumpButton.Visibility = isStandard ? Visibility.Visible : Visibility.Collapsed;
        WindowTitleText.Visibility = isMicro ? Visibility.Collapsed : Visibility.Visible;
        UpdateDisplayModeChrome();

        // モードのサイズ計算はすべて論理サイズ(DIP)で行い（定数や記憶値・WPF Measure はみな DIP）、
        // 位置計算と SetWindowPos は物理pxで行うため、ここで現在ディスプレイの DPI を一度だけ取り、
        // 目標サイズを DIP→物理px に変換してから位置計算・適用へ渡す。これにより、別 DPI の
        // ディスプレイへ移ってモードを切り替えても、サイズはその場の DPI に正しく変換され、
        // 物理pxの使い回しによる巨大化や下部余白が起きない。
        var scale = GetCurrentDpiScale(new WindowInteropHelper(this).Handle);

        switch (mode)
        {
            case DisplayMode.Compact:
            {
                DeactivateMicroDialForNonMicroMode(keepMainCloakedDuringTransition: _isModeTransitionRunning);
                var baseWidth = _standardWindowWidth > 0 ? _standardWindowWidth : preModeChangeBounds.Width / scale;
                var compactWidth = Math.Max(CompactWindowMinWidth, Math.Round(baseWidth * CompactWindowWidthScale));
                var compactHeight = GetCompactModeHeight(compactWidth);

                MinWidth = CompactWindowMinWidth;
                MinHeight = compactHeight;
                var targetBounds = GetCenterAnchoredBounds(preModeChangeBounds, compactWidth * scale, compactHeight * scale);
                ApplyModeTargetBounds(targetBounds);
                break;
            }
            case DisplayMode.Micro:
            {
                MinWidth = MicroWindowSize;
                MinHeight = MicroWindowSize;
                var targetBounds = GetMicroModeCenteredBounds(MicroWindowSize * scale, MicroWindowSize * scale);
                ApplyModeTargetBounds(targetBounds);
                EnsureMicroDialActiveForMicroMode(targetBounds, deferShowForTransition: _isModeTransitionRunning);
                break;
            }
            case DisplayMode.Standard:
            default:
            {
                DeactivateMicroDialForNonMicroMode(keepMainCloakedDuringTransition: _isModeTransitionRunning);
                MinWidth = _standardWindowMinWidth > 0 ? _standardWindowMinWidth : MinWidth;
                MinHeight = _standardWindowMinHeight > 0 ? _standardWindowMinHeight : MinHeight;
                var targetWidth = _standardWindowWidth > 0
                    ? Math.Max(MinWidth, _standardWindowWidth)
                    : Width;
                var targetHeight = _standardWindowHeight > 0
                    ? Math.Max(MinHeight, _standardWindowHeight)
                    : Height;
                // 中身より低いと下（Launch Quartet の下の隙間）が切れるので、中身の高さは必ず確保する。
                var contentHeight = GetStandardContentHeight(targetWidth);
                MinHeight = Math.Max(MinHeight, contentHeight);
                targetHeight = Math.Max(targetHeight, contentHeight);
                var targetBounds = GetCenterAnchoredBounds(preModeChangeBounds, targetWidth * scale, targetHeight * scale);
                ApplyModeTargetBounds(targetBounds);
                break;
            }
        }

        UpdateCompactPanelFrame();
        RefreshAuxiliaryUi();

        if (updateMessage)
        {
            _statusStore.Message = mode switch
            {
                DisplayMode.Compact => "縮小表示に切り替えました。",
                DisplayMode.Micro => "極小表示に切り替えました。",
                _ => "標準表示に戻しました。"
            };
        }
    }

    private void UpdateDisplayModeChrome()
    {
        var isMicro = _displayMode == DisplayMode.Micro;
        // 縮小表示はタイトル行のすぐ下にカードが来るので、上の余白を 3 だけ詰めてカードの上（CompactBarPanel の Margin）へ回し、
        // タイトルが上下の中央に見えるようにする（全体の高さは変えない）。
        RootLayoutGrid.Margin = IsCompactMode ? new Thickness(8, 5, 8, 6) : new Thickness(8);
        // タイトル「Turtle AI Code Quartet Hub」の左端を、下のカード（標準）・スロット枠（縮小）の左端にそろえる。
        // 標準はカードの見える枠が 15 DIP（行の余白 8 + 格子の余白 8 - 表示枠の外出し 8 + カードの余白 5 + フォーカス枠 2）、
        // 縮小はスロット枠が 15 DIP（行の余白 8 + 緑の枠 1.75 + 枠の余白 5）から始まるので、その差だけ右へ寄せる。
        WindowTitleText.Margin = new Thickness(IsCompactMode ? 5 : isMicro ? 0 : 7, 0, 0, 0);
        // 控えの開閉で操作行が伸縮しないよう、縮小時は行の高さと上端を固定する。
        StoredPanelsRowGrid.Height = IsCompactMode ? 26 : double.NaN;
        StoredPanelsRowGrid.MinHeight = IsCompactMode ? 26 : 0;
        StoredPanelsRowGrid.VerticalAlignment = IsCompactMode ? VerticalAlignment.Top : VerticalAlignment.Stretch;
        StoredPanelsRowGrid.Margin = IsCompactMode ? new Thickness(5, 2, 5, 2) : new Thickness(5, 2, 5, 3);
        // 控え一覧の開閉ボタンは AI アプリのボタンと同じ高さにそろえる。
        StoredOverviewToggleButton.Height = IsCompactMode ? 23 : 28;
        // 標準表示は左に「AIアプリ ▾」1 ボタン、右に「全ディスプレイ移動（128）」＋隙間（6）＋「控え一覧（106）」＝計 240 DIP として、
        // 真下の大きな「一括起動」ボタン（約 240 DIP）と縦ラインを揃える。
        // 縮小表示も同じ「AIアプリ ▾」ポップオーバーボタンを左端に置き、中央の空き領域へ「前面」「背面」「画面移動」、右端に「控え一覧 ›」を 1 行で配置する。
        StandardAiAppsPickerButton.Visibility = isMicro ? Visibility.Collapsed : Visibility.Visible;
        ToggleMonitorButton.Visibility = isMicro ? Visibility.Collapsed : Visibility.Visible;
        CompactTopmostButton.Visibility = IsCompactMode ? Visibility.Visible : Visibility.Collapsed;
        CompactBackmostButton.Visibility = IsCompactMode ? Visibility.Visible : Visibility.Collapsed;
        StandardMonitorColumn.Width = new GridLength(1, GridUnitType.Star);
        StoredOverviewColumn.Width = GridLength.Auto;
        if (IsCompactMode)
        {
            StandardAiAppsPickerButton.Width = 84;
            StandardAiAppsPickerButton.Height = 23;
            StandardAiAppsPickerButton.MinHeight = 23;
            StandardAiAppsPickerButton.Padding = new Thickness(5, 0, 5, 0);
            StandardAiAppsIcon.FontSize = 10;
            StandardAiAppsIcon.Margin = new Thickness(0, 0, 3, 0);
            StandardAiAppsText.FontSize = 11;
            StandardAiAppsChevron.FontSize = 8.5;
            StandardAiAppsChevron.Margin = new Thickness(4, 1, 0, 0);

            CompactAndMonitorActionsGrid.HorizontalAlignment = HorizontalAlignment.Stretch;
            CompactAndMonitorActionsGrid.Margin = new Thickness(4, 0, 4, 0);
            CompactTopmostColumn.Width = new GridLength(0.85, GridUnitType.Star);
            CompactTopmostGapColumn.Width = new GridLength(4);
            CompactBackmostColumn.Width = new GridLength(0.85, GridUnitType.Star);
            CompactBackmostGapColumn.Width = new GridLength(4);
            MonitorActionColumn.Width = new GridLength(1.25, GridUnitType.Star);

            ToggleMonitorButton.ClearValue(WidthProperty);
            ToggleMonitorButton.Height = 23;
            ToggleMonitorButton.MinHeight = 0;
            ToggleMonitorButton.Padding = new Thickness(4, 0, 4, 0);
            ToggleMonitorButton.Margin = new Thickness(0);
            ToggleMonitorButton.HorizontalAlignment = HorizontalAlignment.Stretch;
            ToggleMonitorButtonIcon.FontSize = 10.5;
            ToggleMonitorButtonIcon.Margin = new Thickness(0, 1, 3, 0);
            ToggleMonitorButtonText.Text = "画面移動";
            ToggleMonitorButtonText.FontSize = 11;

            StoredOverviewToggleButton.ClearValue(WidthProperty);
            StoredOverviewToggleButton.Width = 84;
            StoredOverviewToggleButton.Margin = new Thickness(0);
            StoredOverviewToggleButton.HorizontalAlignment = HorizontalAlignment.Right;
        }
        else
        {
            StandardAiAppsPickerButton.Width = 116;
            StandardAiAppsPickerButton.Height = 28;
            StandardAiAppsPickerButton.MinHeight = 28;
            StandardAiAppsPickerButton.Padding = new Thickness(10, 0, 8, 0);
            StandardAiAppsIcon.FontSize = 11;
            StandardAiAppsIcon.Margin = new Thickness(0, 0, 5, 0);
            StandardAiAppsText.FontSize = 12;
            StandardAiAppsChevron.FontSize = 9;
            StandardAiAppsChevron.Margin = new Thickness(6, 1, 0, 0);

            CompactAndMonitorActionsGrid.HorizontalAlignment = HorizontalAlignment.Right;
            CompactAndMonitorActionsGrid.Margin = new Thickness(0);
            CompactTopmostColumn.Width = new GridLength(0);
            CompactTopmostGapColumn.Width = new GridLength(0);
            CompactBackmostColumn.Width = new GridLength(0);
            CompactBackmostGapColumn.Width = new GridLength(0);
            MonitorActionColumn.Width = GridLength.Auto;

            ToggleMonitorButton.ClearValue(WidthProperty);
            ToggleMonitorButton.Width = 128;
            ToggleMonitorButton.Height = 28;
            ToggleMonitorButton.MinHeight = 28;
            ToggleMonitorButton.Padding = new Thickness(6, 2, 6, 2);
            ToggleMonitorButton.Margin = new Thickness(8, 0, 6, 0);
            ToggleMonitorButton.HorizontalAlignment = HorizontalAlignment.Right;
            ToggleMonitorButtonIcon.FontSize = 12;
            ToggleMonitorButtonIcon.Margin = new Thickness(0, 1, 4, 0);
            ToggleMonitorButtonText.Text = "全ディスプレイ移動";
            ToggleMonitorButtonText.FontSize = 11.5;

            StoredOverviewToggleButton.ClearValue(WidthProperty);
            StoredOverviewToggleButton.Width = 106;
            StoredOverviewToggleButton.Margin = new Thickness(0);
            StoredOverviewToggleButton.HorizontalAlignment = HorizontalAlignment.Right;
        }
        StoredOverviewToggleButton.Padding = IsCompactMode ? new Thickness(6, 0, 5, 0) : new Thickness(10, 0, 8, 0);
        StoredOverviewToggleText.Text = "控え一覧";
        StoredOverviewToggleText.FontSize = IsCompactMode ? 11 : 12;
        StoredOverviewToggleChevron.Margin = IsCompactMode ? new Thickness(5, 1, 0, 0) : new Thickness(8, 1, 0, 0);
        DisplayModeButton.Visibility = isMicro ? Visibility.Collapsed : Visibility.Visible;
        MicroJumpButton.Visibility = IsStandardMode ? Visibility.Visible : Visibility.Collapsed;
        if (StandardJumpButton.Content is not Canvas)
        {
            StandardJumpButton.Content = CreateStandardModeIcon();
        }
        if (CompactJumpButton.Content is not Canvas)
        {
            CompactJumpButton.Content = CreateCompactModeIcon();
        }
        if (MicroJumpButton.Content is not Canvas)
        {
            MicroJumpButton.Content = CreateMicroDialModeIcon();
        }
        StandardJumpButton.Width = isMicro ? 23 : 26;
        MinimizeButton.Width = isMicro ? 23 : 32;
        CloseButton.Width = isMicro ? 23 : 32;
        // 表示切替・最小化・閉じるは VS Code のように少し間を空ける。極小表示は幅が足りないので詰める。
        var windowControlMargin = isMicro ? new Thickness(0) : new Thickness(4, 0, 0, 0);
        StandardJumpButton.Margin = windowControlMargin;
        DisplayModeButton.Margin = windowControlMargin;
        MicroJumpButton.Margin = windowControlMargin;
        MinimizeButton.Margin = windowControlMargin;
        CloseButton.Margin = windowControlMargin;

        object displayModeIcon;
        string displayModeToolTip;
        switch (_displayMode)
        {
            case DisplayMode.Standard:
                _compactModeButtonIcon ??= CreateCompactModeIcon();
                displayModeIcon = _compactModeButtonIcon;
                displayModeToolTip = "縮小表示へ切り替え";
                break;
            case DisplayMode.Compact:
                _microDialModeButtonIcon ??= CreateMicroDialModeIcon();
                displayModeIcon = _microDialModeButtonIcon;
                displayModeToolTip = "極小表示（円形ダイヤル）へ切り替え";
                break;
            case DisplayMode.Micro:
                _standardModeButtonIcon ??= CreateStandardModeIcon();
                displayModeIcon = _standardModeButtonIcon;
                displayModeToolTip = "標準表示へ戻す";
                break;
            default:
                _compactModeButtonIcon ??= CreateCompactModeIcon();
                displayModeIcon = _compactModeButtonIcon;
                displayModeToolTip = "縮小表示へ切り替え";
                break;
        }

        DisplayModeButton.Content = displayModeIcon;
        DisplayModeButton.ToolTip = displayModeToolTip;
        AutomationProperties.SetName(DisplayModeButton, displayModeToolTip);
    }

    // 標準サイズは DPI 非依存の論理サイズ(DIP)で記憶する。物理pxで覚えると、別 DPI の
    // ディスプレイへ移って標準へ戻したとき、その物理pxがそのまま適用されてウィンドウが
    // 巨大化（または縮小）してしまう。現在の物理サイズを現在DPIで割って DIP に直して保持する。
    // 標準表示の中身（パネル全体）が必要とする高さ（DIP）。
    private double GetStandardContentHeight(double width)
    {
        if (width <= 0 || double.IsNaN(width))
        {
            return 0;
        }

        PanelFrameBorder.Measure(new Size(width, double.PositiveInfinity));
        return Math.Ceiling(PanelFrameBorder.DesiredSize.Height);
    }

    // 標準表示のウィンドウが中身より低いと、下の Launch Quartet の下の隙間が切れて詰まって見える
    // （保存された大きさや DPI の丸めで数 px 足りないことがある）。中身の高さを下限にして、足りなければ伸ばす。
    private void EnsureStandardWindowFitsContent()
    {
        if (!IsStandardMode)
        {
            return;
        }

        var contentHeight = GetStandardContentHeight(ActualWidth > 0 ? ActualWidth : Width);
        if (contentHeight <= 0)
        {
            return;
        }

        if (MinHeight < contentHeight)
        {
            MinHeight = contentHeight;
        }

        if ((ActualHeight > 0 ? ActualHeight : Height) < contentHeight)
        {
            Height = contentHeight;
        }
    }

    private void RememberStandardWindowMetrics()
    {
        if (!IsStandardMode)
        {
            return;
        }

        var panelHandle = new WindowInteropHelper(this).Handle;
        var scale = GetCurrentDpiScale(panelHandle);
        var currentBounds = GetCurrentWindowBounds();
        _standardWindowWidth = currentBounds.Width / scale;
        _standardWindowHeight = currentBounds.Height / scale;
        _standardWindowMinWidth = MinWidth;
        _standardWindowMinHeight = MinHeight;
    }

    private WindowArranger.WindowBounds GetMicroModeCenteredBounds(double targetWidth, double targetHeight)
    {
        var panelHandle = new WindowInteropHelper(this).Handle;
        if (panelHandle == IntPtr.Zero
            || !_windowArranger.TryGetMonitorWorkAreaForWindow(panelHandle, out var workArea))
        {
            return new WindowArranger.WindowBounds(
                (int)Math.Round(Left + Width / 2 - targetWidth / 2),
                (int)Math.Round(Top + Height / 2 - targetHeight / 2),
                (int)Math.Round(targetWidth),
                (int)Math.Round(targetHeight));
        }

        var left = workArea.Left + (workArea.Width - targetWidth) / 2;
        var top = workArea.Top + (workArea.Height - targetHeight) / 2;
        return new WindowArranger.WindowBounds(
            (int)Math.Round(left),
            (int)Math.Round(top),
            (int)Math.Round(targetWidth),
            (int)Math.Round(targetHeight));
    }

    private double GetCompactModeHeight(double targetWindowWidth)
    {
        const double titleRowHeight = 26;
        var compactContentWidth = Math.Max(
            0,
            targetWindowWidth
            - RootLayoutGrid.Margin.Left
            - RootLayoutGrid.Margin.Right
            - CompactPanelBorderThickness * 2);

        // DesiredSize は各行の Margin を含む。Measure に渡す幅からも余白を二重に引かない。
        CompactBarPanel.Measure(new Size(compactContentWidth, double.PositiveInfinity));
        var compactPanelHeight = CompactBarPanel.DesiredSize.Height;
        StoredPanelsRowGrid.Measure(new Size(compactContentWidth, double.PositiveInfinity));
        var auxiliaryRowHeight = StoredPanelsRowGrid.DesiredSize.Height;
        var desiredHeight = titleRowHeight
            + compactPanelHeight
            + auxiliaryRowHeight
            + RootLayoutGrid.Margin.Top
            + RootLayoutGrid.Margin.Bottom
            + CompactPanelBorderThickness * 2;
        return Math.Max(CompactWindowMinHeight, Math.Ceiling(desiredHeight));
    }

    private WindowArranger.WindowBounds GetCurrentWindowBounds()
    {
        var panelHandle = new WindowInteropHelper(this).Handle;
        if (panelHandle != IntPtr.Zero && _windowArranger.TryGetWindowBounds(panelHandle, out var actualBounds))
        {
            return actualBounds;
        }

        return new WindowArranger.WindowBounds(
            (int)Math.Round(Left),
            (int)Math.Round(Top),
            (int)Math.Round(Width),
            (int)Math.Round(Height));
    }

    // 標準⇔縮小の切り替えは、切り替え前のウィンドウの中心を保ったまま大きさだけ変える（作業領域からはみ出す分は押し戻す）。
    // 以前は右上を基準にしていたが、大きさが変わるとウィンドウの位置が大きくずれて使いにくいため中心基準にした。
    // 極小表示は GetMicroModeCenteredBounds で常に画面（作業領域）の中央に置く。
    private WindowArranger.WindowBounds GetCenterAnchoredBounds(WindowArranger.WindowBounds previousBounds, double targetWidth, double targetHeight)
    {
        var centerX = previousBounds.Left + previousBounds.Width / 2.0;
        var centerY = previousBounds.Top + previousBounds.Height / 2.0;
        var left = centerX - targetWidth / 2;
        var top = centerY - targetHeight / 2;

        var panelHandle = new WindowInteropHelper(this).Handle;
        if (panelHandle != IntPtr.Zero
            && _windowArranger.TryGetMonitorWorkAreaForWindow(panelHandle, out var workArea))
        {
            left = ClampToWorkArea(left, workArea.Left, workArea.Width, targetWidth);
            top = ClampToWorkArea(top, workArea.Top, workArea.Height, targetHeight);
        }

        return new WindowArranger.WindowBounds(
            (int)Math.Round(left),
            (int)Math.Round(top),
            (int)Math.Round(targetWidth),
            (int)Math.Round(targetHeight));
    }

    // left/top/width/height はすべて物理px。位置・サイズとも物理pxで SetWindowPos に渡す。
    // 論理サイズ(DIP)からの変換は呼び出し側（モード切替）で現在DPIを用いて済ませておく。
    private void SetWindowBounds(double left, double top, double width, double height)
    {
        var bounds = new WindowArranger.WindowBounds(
            (int)Math.Round(left),
            (int)Math.Round(top),
            (int)Math.Round(width),
            (int)Math.Round(height));
        var panelHandle = new WindowInteropHelper(this).Handle;

        if (panelHandle != IntPtr.Zero && _windowArranger.SetWindowBounds(panelHandle, bounds))
        {
            return;
        }

        Left = left;
        Top = top;
        Width = width;
        Height = height;
    }

    private async Task LocatePanelAsync()
    {
        if (IsStandardMode)
        {
            return;
        }

        ActivatePanelWindow();
        CloseSlotCliPickerPopup();
        StopPanelLocateEmphasis();

        var cancellation = new CancellationTokenSource();
        _panelLocateCancellation = cancellation;

        try
        {
            UpdateCompactPanelFrame(PanelFrameVisual.Emphasis);
            await Task.Delay(1400, cancellation.Token);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_panelLocateCancellation, cancellation))
            {
                _panelLocateCancellation = null;
            }

            cancellation.Dispose();
            UpdateCompactPanelFrame();
        }
    }

    private void StopPanelLocateEmphasis()
    {
        _panelLocateCancellation?.Cancel();
        _panelLocateCancellation?.Dispose();
        _panelLocateCancellation = null;
    }

    private void UpdateCompactPanelFrame(PanelFrameVisual visual = PanelFrameVisual.Normal)
    {
        if (IsStandardMode)
        {
            ClearCompactPanelFrame();
            return;
        }

        var color = visual switch
        {
            PanelFrameVisual.Emphasis => (Color)ColorConverter.ConvertFromString("#8AFCB7"),
            _ => (Color)ColorConverter.ConvertFromString("#45D483")
        };

        var borderOpacity = visual switch
        {
            PanelFrameVisual.Emphasis => 1.0,
            _ => 0.82
        };

        var borderThickness = visual == PanelFrameVisual.Emphasis ? 2.25 : CompactPanelBorderThickness;
        PanelFrameBorder.BorderBrush = new SolidColorBrush(color) { Opacity = borderOpacity };
        PanelFrameBorder.BorderThickness = new Thickness(borderThickness);
        PanelFrameBorder.Effect = null;
    }

    private void ClearCompactPanelFrame()
    {
        PanelFrameBorder.BorderBrush = Brushes.Transparent;
        PanelFrameBorder.BorderThickness = new Thickness(0);
        PanelFrameBorder.Effect = null;
    }

    private static bool WouldClip(WindowArranger.WindowBounds workArea, WindowArranger.WindowBounds targetBounds)
    {
        return targetBounds.Left < workArea.Left
            || targetBounds.Top < workArea.Top
            || targetBounds.Left + targetBounds.Width > workArea.Left + workArea.Width
            || targetBounds.Top + targetBounds.Height > workArea.Top + workArea.Height;
    }

    private static double ClampToWorkArea(double value, int workAreaStart, int workAreaLength, double targetLength)
    {
        var min = workAreaStart;
        var max = workAreaStart + Math.Max(0, workAreaLength - targetLength);
        if (max < min)
        {
            return min;
        }

        return Math.Min(Math.Max(value, min), max);
    }

    private void MainWindow_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized)
        {
            _wasMinimized = true;
            // 復元の演出中に再び最小化されたら、演出をやめて cloak を外しておく（最小化中なので見た目は変わらない）。
            CompleteRestoreRevealImmediately();
            // Popup は最小化に連動して消えないため、取り残されないよう閉じる。
            CloseStoredOverview(animate: false);
            HideMicroDialForMinimize();
            CancelScheduledPanelFrontRestore();
            CancelScheduledFocusedSlotReassert();
            CancelScheduledPostLaunchArrange();
            return;
        }

        // 最小化の吸い込み演出が終わる前に復元されたら、残っている影武者をすぐ閉じる。
        CompleteMinimizeAnimationImmediately();
        // 復元の直前に本物を隠してあれば、タスクバーのボタンから広がって元の位置に収まる演出を始める。
        var isRestoreRevealing = BeginRestoreRevealIfArmed();

        // 最小化からの復元時は、最小化中にDPIの異なるディスプレイへ移動していると、WPF が
        // 旧ディスプレイのスケールで記憶した物理サイズのまま復元してウィンドウが過大化する
        // （高DPI側で最小化→低DPI側で復元すると巨大化し下部に余白）。最小化中の移動では復元時に
        // WM_DPICHANGED が来ないことがあるため、ここで現在ディスプレイの実DPIに基づき基準サイズを
        // 物理pxで再適用して確実に正す。
        if (_wasMinimized)
        {
            _wasMinimized = false;
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(CorrectWindowSizeForCurrentDpi));
            if (!isRestoreRevealing)
            {
                RestoreMicroDialAfterUnminimize();
            }

            if (IsStoredPanelsAreaOpen)
            {
                // 復元の演出中は本物が隠れているので、控え一覧は演出が終わってから開く。
                if (isRestoreRevealing)
                {
                    _openStoredOverviewAfterRestoreReveal = true;
                }
                else
                {
                    ScheduleStoredOverviewAutoOpen();
                }
            }
        }

        if (IsAnyMouseButtonPressed())
        {
            SuppressFocusedSlotReassertForPanelInput();
            return;
        }

        // マウスクリックで panel がアクティブになった直後に SetForegroundWindow すると、
        // Button の MouseUp/Click が成立しないため、focused 再適用は遅延実行する。
        ScheduleFocusedSlotReassert();
        RefreshAuxiliaryUi();
    }

    private void MainWindow_Activated(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized)
        {
            return;
        }

        if (IsAnyMouseButtonPressed())
        {
            SuppressFocusedSlotReassertForPanelInput();
            return;
        }

        ScheduleFocusedSlotReassert();
    }

    private void MainWindow_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        SuppressPeriodicRefreshForInteractiveLayout();
        RepositionStoredOverview();
    }

    private void MainWindow_Deactivated(object? sender, EventArgs e)
    {
        CloseSlotCliPickerPopup();
    }

    private void MainWindow_LocationChanged(object? sender, EventArgs e)
    {
        CloseSlotCliPickerPopup();
        SuppressPeriodicRefreshForInteractiveLayout();
        RepositionStoredOverview();
    }

    private void SuppressPeriodicRefreshForInteractiveLayout()
    {
        _suppressPeriodicRefreshUntil = DateTimeOffset.UtcNow + InteractiveRefreshSuppressWindow;
    }

    private void RefreshAuxiliaryUi()
    {
        if (StoredOverviewPopup.IsOpen)
        {
            // 縮小表示の「21〜40 を表示（登録 n 件）」の件数を、控えの移動・登録・クリアに合わせて更新する。
            UpdateStoredOverviewRows();
        }

        UpdateDisplayBadges();
        RefreshLaunchButtonAvailability();
        SyncMicroDialUiState();
        TaskbarJumpListService.Update(
            _statusStore.Slots,
            _displayMode,
            _statusStore.WorkspaceApplications,
            _statusStore.AuxiliaryApplications);
    }

    private void ScheduleUnusedUserDataReclaim()
    {
        var config = _statusStore.Config;
        _ = Task.Run(() =>
        {
            try
            {
                var reclaimed = SlotUserDataPaths.ReclaimUnusedUserData(config);
                if (reclaimed > 0)
                {
                    var reclaimedMegabytes = reclaimed / (1024d * 1024d);
                    DiagnosticLog.Write($"Reclaimed {reclaimed} bytes ({reclaimedMegabytes:0.0} MB) of unused VS Code cache.");
                    Dispatcher.BeginInvoke(() =>
                    {
                        _statusStore.Message = $"VS Code の再生成キャッシュを {reclaimedMegabytes:0.0} MB 回収しました。";
                    });
                }
            }
            catch (Exception ex)
            {
                DiagnosticLog.Write(ex);
            }
        });
    }

    private void EnsurePreferredLayout(WindowSlot slot)
    {
        if (!_statusStore.IsVsCodeSlot(slot))
        {
            return;
        }

        if (slot.PreferredLayout.HasAnyValue)
        {
            return;
        }

        if (VscodeLayoutState.TryReadLayoutPreference(slot, _statusStore.Config, out var preference))
        {
            _statusStore.UpdatePreferredLayout(slot, preference);
        }
    }

    private void CapturePreferredLayout(WindowSlot slot)
    {
        if (!_statusStore.IsVsCodeSlot(slot))
        {
            return;
        }

        if (VscodeLayoutState.TryCapturePreferredLayout(slot, _statusStore.Config, _windowArranger, out var preference))
        {
            _statusStore.UpdatePreferredLayout(slot, preference);
        }
    }

    private void CaptureFocusedLayout()
    {
        // 複数ディスプレイで同時にフォーカスし得るため、すべてのフォーカス中スロットを対象にする。
        foreach (var focusedSlot in _statusStore.Slots.Where(item => item.IsFocused))
        {
            CapturePreferredLayout(focusedSlot);
        }
    }

    private void SchedulePanelToFront(TimeSpan? delay = null)
    {
        CancelScheduledPanelFrontRestore();
        if (WindowState == WindowState.Minimized)
        {
            return;
        }

        var cancellation = new CancellationTokenSource();
        _panelFrontRestoreCancellation = cancellation;
        _ = BringPanelToFrontAfterDelayAsync(delay ?? PanelFrontRestoreDelay, cancellation.Token);
    }

    private void CancelScheduledPanelFrontRestore()
    {
        _panelFrontRestoreCancellation?.Cancel();
        _panelFrontRestoreCancellation?.Dispose();
        _panelFrontRestoreCancellation = null;
    }

    private void ScheduleFocusedSlotReassert(TimeSpan? delay = null)
    {
        CancelScheduledFocusedSlotReassert();
        if (WindowState == WindowState.Minimized
            || _isWindowMoveOrResizeActive
            || DateTimeOffset.UtcNow < _suppressFocusedSlotReassertUntil)
        {
            return;
        }

        var cancellation = new CancellationTokenSource();
        _focusedSlotReassertCancellation = cancellation;
        _ = ReassertFocusedSlotAfterDelayAsync(delay ?? FocusedSlotReassertDelay, cancellation.Token);
    }

    private void CancelScheduledFocusedSlotReassert()
    {
        _focusedSlotReassertCancellation?.Cancel();
        _focusedSlotReassertCancellation?.Dispose();
        _focusedSlotReassertCancellation = null;
    }

    private void CancelFocusSwitchArrange()
    {
        // 実体の破棄は各所有側の finally に任せ、ここではキャンセルのみ行う。
        // すべて UI スレッド上で逐次実行されるため、二重 Dispose や競合は起きない。
        _focusSwitchArrangeCancellation?.Cancel();
        _focusedZOrderVerificationCancellation?.Cancel();
        ReleaseTemporaryFocusShieldImmediate();
    }

    private void ScheduleFocusedZOrderVerification(WindowSlot? focusedSlot = null)
    {
        _focusedZOrderVerificationCancellation?.Cancel();
        if (_areWindowsHidden
            || WindowState == WindowState.Minimized
            || focusedSlot is not null && (focusedSlot.WindowHandle == IntPtr.Zero || !focusedSlot.IsFocused))
        {
            return;
        }

        var cancellation = new CancellationTokenSource();
        _focusedZOrderVerificationCancellation = cancellation;
        _ = VerifyFocusedZOrderAfterTransitionAsync(focusedSlot, cancellation);
    }

    private async Task VerifyFocusedZOrderAfterTransitionAsync(
        WindowSlot? focusedSlot,
        CancellationTokenSource cancellation)
    {
        try
        {
            foreach (var delay in FocusedZOrderVerificationDelays)
            {
                await Task.Delay(delay, cancellation.Token);
                await Dispatcher.InvokeAsync(() =>
                {
                    if (!cancellation.IsCancellationRequested
                        && !_areWindowsHidden
                        && WindowState != WindowState.Minimized
                        && !_isWindowMoveOrResizeActive
                        && !_isCardDragDropInProgress
                        && !IsAnyMouseButtonPressed())
                    {
                        var targets = focusedSlot is null ? FocusedSlots().ToList() : [focusedSlot];
                        foreach (var target in targets.Where(slot => slot.IsFocused && slot.WindowHandle != IntPtr.Zero))
                        {
                            RepairFocusedZOrderIfNeeded(target);
                        }
                    }
                }, DispatcherPriority.Background);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_focusedZOrderVerificationCancellation, cancellation))
            {
                _focusedZOrderVerificationCancellation = null;
            }

            cancellation.Dispose();
        }
    }

    private void ScheduleFocusTransitionLayerFinalize()
    {
        CancelFocusSwitchArrange();
        if (_areWindowsHidden || WindowState == WindowState.Minimized)
        {
            return;
        }

        var cancellation = new CancellationTokenSource();
        _focusSwitchArrangeCancellation = cancellation;
        _ = FinalizeFocusTransitionLayerAfterDelayAsync(cancellation);
    }

    private async Task FinalizeFocusTransitionLayerAfterDelayAsync(CancellationTokenSource cancellation)
    {
        try
        {
            await Task.Delay(FocusSwitchArrangeDelay, cancellation.Token);
            await Dispatcher.InvokeAsync(() =>
            {
                if (cancellation.IsCancellationRequested
                    || _areWindowsHidden
                    || WindowState == WindowState.Minimized)
                {
                    return;
                }

                if (FocusedSlots().Any())
                {
                    ApplyLayerPreservingFocusMode(_managedWindowLayerMode);
                }
                else
                {
                    if (_managedWindowLayerMode == WindowSlot.SlotWindowLayerMode.Topmost
                        && HasAnyManagedSlotObscuredByExternalWindow())
                    {
                        ApplyLayerPreservingFocusMode(WindowSlot.SlotWindowLayerMode.Topmost, bringToFrontOnce: true);
                    }
                    else
                    {
                        ApplyManagedWindowLayers(false);
                        BringPanelToFrontImmediate();
                    }
                }

                RefreshAuxiliaryUi();
            }, DispatcherPriority.Background);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_focusSwitchArrangeCancellation, cancellation))
            {
                _focusSwitchArrangeCancellation = null;
            }

            cancellation.Dispose();
        }
    }

    private async Task ReassertFocusedSlotAfterDelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        try
        {
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, cancellationToken);
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            await Dispatcher.InvokeAsync(() =>
            {
                if (!cancellationToken.IsCancellationRequested)
                {
                    ReassertFocusedSlotIfNeeded();
                }
            }, DispatcherPriority.ContextIdle);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task BringPanelToFrontAfterDelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        try
        {
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, cancellationToken);
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            await Dispatcher.InvokeAsync(() =>
            {
                if (!cancellationToken.IsCancellationRequested
                    && WindowState != WindowState.Minimized)
                {
                    BringPanelToFrontImmediate();
                }
            }, DispatcherPriority.Background);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void ReassertFocusedSlotIfNeeded()
    {
        if (_isReassertingFocusedSlot
            || _areWindowsHidden
            || _isBusy
            || _isWindowMoveOrResizeActive
            || WindowState == WindowState.Minimized
            || DateTimeOffset.UtcNow < _suppressFocusedSlotReassertUntil
            || IsAnyMouseButtonPressed())
        {
            return;
        }

        if (ReconcileExternalWindowFocus() || _focusSwitchArrangeCancellation is not null)
        {
            return;
        }

        var focusedSlots = FocusedSlots().ToList();
        if (focusedSlots.Count == 0)
        {
            return;
        }

        _isReassertingFocusedSlot = true;
        try
        {
            // 各ディスプレイのフォーカスを、それぞれの実効ディスプレイで再最大化・前面化する。
            // フォアグラウンドは奪わない（MaximizeOnMonitor）。複数フォーカスへ毎回 SetForegroundWindow
            // すると争奪でちらつき・ハングするため、最大化と z-order だけ整え、前面化はパネルに任せる。
            foreach (var focusedSlot in focusedSlots)
            {
                if (_windowArranger.MaximizeOnMonitor(focusedSlot.WindowHandle, GetSlotMonitorIndex(focusedSlot)))
                {
                    EnsureFocusedSlotAboveTiles(focusedSlot);
                }
            }

            SchedulePanelToFront();
        }
        finally
        {
            _isReassertingFocusedSlot = false;
        }
    }

    /// <summary>
    /// 直接の最大化・復元・最小化を、配置補正や再前面化より先に取り込む。
    /// アプリ自身の最大化要求中は判定せず、復元判定はディスプレイ移動の短い猶予後に行う。
    /// </summary>
    private bool ReconcileExternalWindowFocus()
    {
        if (_areWindowsHidden
            || _isBusy
            || _isReassertingFocusedSlot
            || _panelFocusRequestsInFlight > 0
            || _isWindowMoveOrResizeActive
            || _isCardDragDropInProgress
            || IsAnyMouseButtonPressed()
            || WindowState == WindowState.Minimized)
        {
            return false;
        }

        var changes = _windowFocusSynchronizer.Reconcile(_statusStore.Slots,
            detectRestores: DateTimeOffset.UtcNow >= _suppressFocusedSlotReassertUntil);
        if (!changes.HasChanges)
        {
            if (_externalFocusTileHandles.Count > 0 && _focusSwitchArrangeCancellation is null)
            {
                ScheduleExternalFocusCompletion();
            }

            return false;
        }

        ++_focusTransitionVersion;
        CancelFocusSwitchArrange();
        CancelScheduledFocusedSlotReassert();
        CancelScheduledPostLaunchArrange();
        foreach (var slot in changes.Released)
        {
            CapturePreferredLayout(slot);
        }

        foreach (var slot in changes.Tile)
        {
            _externalFocusTileHandles.Add(slot.WindowHandle);
        }

        foreach (var slot in changes.Focused.Concat(changes.Released))
        {
            _externalFocusChangedMonitors.Add(GetSlotMonitorIndex(slot));
        }

        if (changes.Focused.Count > 0)
        {
            SetManagedWindowLayerState(WindowSlot.SlotWindowLayerMode.Topmost);
        }

        if (_externalFocusTileHandles.Count > 0 || changes.Focused.Count > 0)
        {
            ScheduleExternalFocusCompletion();
        }
        else
        {
            _externalFocusChangedMonitors.Clear();
        }

        _statusStore.Message = changes.Focused.Count > 0
            ? $"スロット{string.Join("、", changes.Focused.Select(slot => slot.Name))}の手動最大化をフォーカス表示に反映しました。"
            : "ウィンドウの手動復元・最小化に合わせてフォーカスを解除しました。";
        RefreshAuxiliaryUi();
        return true;
    }

    private void ScheduleExternalFocusCompletion()
    {
        var cancellation = new CancellationTokenSource();
        _focusSwitchArrangeCancellation = cancellation;
        _ = CompleteExternalFocusChangeAsync(cancellation);
    }

    private async Task CompleteExternalFocusChangeAsync(CancellationTokenSource cancellation)
    {
        try
        {
            // 新しい窓の最大化アニメーションが覆い切ってから旧フォーカスだけを戻す。
            await Task.Delay(FocusSwitchArrangeDelay, cancellation.Token);
            while (_isBusy || _isWindowMoveOrResizeActive || _isCardDragDropInProgress || IsAnyMouseButtonPressed())
            {
                await Task.Delay(100, cancellation.Token);
            }

            if (cancellation.IsCancellationRequested || _areWindowsHidden
                || WindowState == WindowState.Minimized || ReconcileExternalWindowFocus())
            {
                return;
            }

            foreach (var group in _statusStore.Slots.Where(slot =>
                         _externalFocusTileHandles.Contains(slot.WindowHandle) && !slot.IsFocused)
                         .GroupBy(GetSlotMonitorIndex))
            {
                var focus = GetFocusedSlotOnMonitor(group.Key);
                var groupHandles = group.Select(slot => slot.WindowHandle).ToArray();
                if (focus is not null && _windowArranger.GetWindowState(focus.WindowHandle) == ManagedWindowState.Maximized)
                {
                    var useShield = ShouldShieldFocusedWindowDuringBackgroundRestore(focus);
                    await _windowArranger.ArrangeOnlyBehindFocusAsync(
                        _statusStore.Slots,
                        groupHandles,
                        _statusStore.Config.Gap,
                        GetActiveMonitorIndex(),
                        keepAboveHandle: focus.WindowHandle,
                        tryBeginShield: useShield ? TryBeginFocusSwitchShield : null,
                        endShield: useShield ? EndFocusSwitchShield : null,
                        cancellationToken: cancellation.Token);
                }
                else
                {
                    _windowArranger.ArrangeOnly(_statusStore.Slots,
                        groupHandles,
                        _statusStore.Config.Gap, GetActiveMonitorIndex(), focus?.WindowHandle ?? IntPtr.Zero);
                }

                if (focus is null)
                {
                    foreach (var slot in group.Where(slot => !_windowArranger.IsMinimized(slot.WindowHandle)))
                    {
                        ApplyLayerToSlot(slot, _managedWindowLayerMode, false);
                    }
                }
            }

            _externalFocusTileHandles.Clear();
            foreach (var focus in FocusedSlots().Where(slot =>
                         _externalFocusChangedMonitors.Contains(GetSlotMonitorIndex(slot))
                         && _windowArranger.GetWindowState(slot.WindowHandle) == ManagedWindowState.Maximized).ToList())
            {
                EnsureFocusedSlotAboveTiles(focus);
            }

            _externalFocusChangedMonitors.Clear();

            BringPanelToFrontImmediate();
            RefreshAuxiliaryUi();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write(ex);
        }
        finally
        {
            if (ReferenceEquals(_focusSwitchArrangeCancellation, cancellation))
            {
                _focusSwitchArrangeCancellation = null;
            }

            cancellation.Dispose();
        }
    }

    private void HideCloseAllConfirmDialog()
    {
        CloseAllConfirmOverlay.Visibility = Visibility.Collapsed;
    }

    private void HideClearSlotInfoDialog()
    {
        _pendingSlotInfoClear = null;
        ClearSlotInfoOverlay.Visibility = Visibility.Collapsed;
        ResumeMicroDialAfterMainOverlay(restoreRenameViewport: true);
    }

    private void HideDeleteStoredPanelDialog()
    {
        _pendingStoredPanelDeletion = null;
        DeleteStoredPanelOverlay.Visibility = Visibility.Collapsed;
        ResumeMicroDialAfterMainOverlay(restoreRenameViewport: true);
    }

    private void RestoreHiddenWindowState()
    {
        if (!_areWindowsHidden)
        {
            return;
        }

        _hiddenFocusedSlots.Clear();
        RestoreHiddenWindows();
        RefreshAuxiliaryUi();
    }

    private void RestoreHiddenWindows()
    {
        _areWindowsHidden = false;
        UpdateVisibilityButtonVisual();
        foreach (var slot in _statusStore.Slots)
        {
            _windowArranger.Restore(slot.WindowHandle);
            slot.IsHidden = false;
        }
    }

    private bool TryRestoreHiddenFocusedSlot(out WindowSlot restoredFocusedSlot)
    {
        restoredFocusedSlot = null!;
        var toRestore = _hiddenFocusedSlots.Where(slot => slot.WindowHandle != IntPtr.Zero).ToList();
        _hiddenFocusedSlots.Clear();

        if (toRestore.Count == 0)
        {
            return false;
        }

        SetManagedWindowLayerState(WindowSlot.SlotWindowLayerMode.Topmost);
        var anyRestored = false;
        foreach (var focusedSlot in toRestore)
        {
            _windowArranger.MaximizeOnMonitor(focusedSlot.WindowHandle, GetSlotMonitorIndex(focusedSlot));
            SetFocusedSlotForDisplay(focusedSlot);
            if (EnsureFocusedSlotAboveTiles(focusedSlot))
            {
                anyRestored = true;
                restoredFocusedSlot = focusedSlot;
            }
        }

        if (!anyRestored)
        {
            return false;
        }

        if (restoredFocusedSlot.WindowHandle != IntPtr.Zero)
        {
            _windowArranger.TryActivateForegroundWindow(restoredFocusedSlot.WindowHandle);
            if (_windowArranger.IsObscuredByExternalWindow(restoredFocusedSlot.WindowHandle, GetManagedWindowHandles()))
            {
                _windowArranger.BringToFrontOnce(restoredFocusedSlot.WindowHandle);
            }
        }

        SchedulePanelToFront();
        return true;
    }

    private bool HasAnyManagedSlotObscuredByExternalWindow()
    {
        var managedHandles = GetManagedWindowHandles();
        return _statusStore.Slots.Any(slot =>
            slot.WindowHandle != IntPtr.Zero
            && _windowArranger.IsObscuredByExternalWindow(slot.WindowHandle, managedHandles));
    }

    private void EnsureManagedTilesAboveExternalWindows()
    {
        var managedHandles = GetManagedWindowHandles();
        var anyObscured = false;
        IntPtr firstHandle = IntPtr.Zero;
        foreach (var slot in _statusStore.Slots)
        {
            if (slot.WindowHandle == IntPtr.Zero)
            {
                continue;
            }

            if (firstHandle == IntPtr.Zero)
            {
                firstHandle = slot.WindowHandle;
            }

            if (_windowArranger.IsObscuredByExternalWindow(slot.WindowHandle, managedHandles))
            {
                anyObscured = true;
                _windowArranger.BringToFrontOnce(slot.WindowHandle);
            }
        }

        if (anyObscured && firstHandle != IntPtr.Zero)
        {
            _windowArranger.TryActivateForegroundWindow(firstHandle);
            BringPanelToFrontImmediate();
        }
    }

    private void UpdateVisibilityButtonVisual()
    {
        ToggleVisibilityButtonText.Text = _areWindowsHidden ? "表示" : "非表示";
        ToggleVisibilityButtonIcon.Text = _areWindowsHidden ? "\uE890" : "\uED1A";
        AutomationProperties.SetName(ToggleVisibilityButton, _areWindowsHidden ? "表示" : "非表示");
        ToggleVisibilityButton.Style = (Style)FindResource(_areWindowsHidden
            ? "VisibilityRestoreButtonStyle"
            : "FooterBarButton");

        // 縮小/極小モードの円形トグルも、非表示中は標準モードの「表示」ボタンと同じ黄色にする。
        var centerButtonStyle = (Style)FindResource(_areWindowsHidden
            ? "MicroCenterRestoreButtonStyle"
            : "MicroCenterButtonStyle");

        var visibilityActionLabel = _areWindowsHidden
            ? "管理中ウィンドウを再表示"
            : "管理中ウィンドウを非表示";

        if (MicroVisibilityButton is not null)
        {
            MicroVisibilityButton.Style = centerButtonStyle;
            MicroVisibilityButton.ToolTip = visibilityActionLabel;
            AutomationProperties.SetName(MicroVisibilityButton, visibilityActionLabel);
        }

        if (CompactVisibilityButton is not null)
        {
            CompactVisibilityButton.ToolTip = _areWindowsHidden
                ? "管理中ウィンドウを再表示（右クリックで一括起動・すべて閉じる）"
                : "管理中ウィンドウを非表示（右クリックで一括起動・すべて閉じる）";
            AutomationProperties.SetName(CompactVisibilityButton, visibilityActionLabel);
            CompactVisibilityButton.Style = centerButtonStyle;
        }

        _microDialWindow?.SetWindowsHiddenState(_areWindowsHidden);
    }

    private void Window_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        CancelInlineTitleClick();
        SuppressFocusedSlotReassertForPanelInput();

        // CLI / AI アプリのポップオーバーが開いている間の欄外クリックは、ポップアップを閉じるだけにして
        // 背後のスロットカードへクリック（フォーカス切替）が貫通しないようにする。
        // ただしポップアップ自身の中身（CLI 候補・AI アプリ候補）とトグルボタン自身の押下はそのまま通す。
        if (IsAnyStandardPickerPopupOpen())
        {
            var source = e.OriginalSource as DependencyObject;
            var isInsidePickerUi = IsSelfOrChild(source, StandardAiAppsPickerButton)
                || FindAncestorSlotCliPickerButton(source) is not null
                || (SlotCliPickerPopup.Child is not null && IsSelfOrChild(source, SlotCliPickerPopup.Child))
                || (StandardAiAppsPopup.Child is not null && IsSelfOrChild(source, StandardAiAppsPopup.Child));
            if (!isInsidePickerUi)
            {
                CloseSlotCliPickerPopup();
                _suppressSlotCardMouseUpAfterPickerDismiss = true;
                e.Handled = true;
                return;
            }
        }
        else
        {
            _suppressSlotCardMouseUpAfterPickerDismiss = false;
        }

        if (Keyboard.FocusedElement is not TextBox textBox || textBox.IsReadOnly)
        {
            return;
        }

        // ここでの確定処理はスロットカードのインライン編集 (InlineTitleTextBox) 専用。
        // 設定ダイアログなどの通常 TextBox を対象に含めると IsReadOnly/Focusable が書き換わって
        // 2 回目以降クリックしても入力できなくなる。
        if (!IsInlineTitleTextBox(textBox))
        {
            return;
        }

        if (IsSelfOrChild(e.OriginalSource as DependencyObject, textBox))
        {
            return;
        }

        FinishInlineTitleTextBoxEdit(textBox, commit: true, clearKeyboardFocus: true);
    }

    private bool IsInlineTitleTextBox(TextBox textBox)
    {
        return textBox.Style is { } style
            && ReferenceEquals(style, TryFindResource("InlineTitleTextBox") as Style);
    }

    private void InlineTitleTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox textBox || e.Key is not (Key.Return or Key.Enter or Key.Escape))
        {
            return;
        }

        FinishInlineTitleTextBoxEdit(textBox, commit: e.Key != Key.Escape, clearKeyboardFocus: true);
        e.Handled = true;
    }

    private void InlineTitleTextBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not TextBox textBox || !textBox.IsReadOnly)
        {
            return;
        }

        CancelInlineTitleClick();
        if (e.ClickCount >= 2)
        {
            BeginInlineTitleTextBoxEdit(textBox);
        }
        else
        {
            _pressedInlineTitle = textBox;
        }

        // 外側カードへ伝播させず、単クリックは解放後にダブルクリックと区別する。
        e.Handled = true;
    }

    private void InlineTitleTextBox_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not TextBox textBox || !textBox.IsReadOnly)
        {
            return;
        }

        e.Handled = true;
        var wasPressed = ReferenceEquals(_pressedInlineTitle, textBox);
        CancelInlineTitleClick();
        if (!wasPressed || _isBusy || IsSlotFocusSuppressedByDrag()
            || !new Rect(textBox.RenderSize).Contains(e.GetPosition(textBox)))
        {
            return;
        }

        if (textBox.DataContext is not WindowSlot slot)
        {
            return;
        }

        // Windows のダブルクリック判定時間内はフォーカスを保留し、編集時のズームを防ぐ。
        var windowHandle = slot.WindowHandle;
        var timer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(GetDoubleClickTime())
        };
        timer.Tick += (_, _) =>
        {
            CancelInlineTitleClick();
            if (!_isBusy && !IsSlotFocusSuppressedByDrag() && textBox.IsVisible && textBox.IsReadOnly
                && ReferenceEquals(textBox.DataContext, slot) && slot.WindowHandle == windowHandle)
            {
                ToggleSlotFocus(slot);
            }
        };
        _inlineTitleClickTimer = timer;
        timer.Start();
    }

    private void CancelInlineTitleClick()
    {
        _inlineTitleClickTimer?.Stop();
        _inlineTitleClickTimer = null;
        _pressedInlineTitle = null;
    }

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    private void InlineTitleTextBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is not TextBox textBox)
        {
            return;
        }

        FinishInlineTitleTextBoxEdit(textBox, commit: true, clearKeyboardFocus: false);
    }

    private static void BeginInlineTitleTextBoxEdit(TextBox textBox)
    {
        textBox.IsReadOnly = false;
        textBox.Focusable = true;
        textBox.Cursor = Cursors.IBeam;
        textBox.Focus();
        textBox.SelectAll();
    }

    private static void FinishInlineTitleTextBoxEdit(TextBox textBox, bool commit, bool clearKeyboardFocus)
    {
        if (commit)
        {
            textBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        }
        else
        {
            textBox.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
        }

        textBox.IsReadOnly = true;
        textBox.Focusable = false;
        textBox.Cursor = Cursors.Arrow;

        if (clearKeyboardFocus)
        {
            Keyboard.ClearFocus();
        }
    }

    private static bool IsSelfOrChild(DependencyObject? source, DependencyObject target)
    {
        while (source is not null)
        {
            if (ReferenceEquals(source, target))
            {
                return true;
            }

            source = GetUiParent(source);
        }

        return false;
    }

    private static bool IsInteractiveCardChild(DependencyObject? source, DependencyObject? cardRoot = null)
    {
        while (source is not null)
        {
            if (ReferenceEquals(source, cardRoot))
            {
                return false;
            }

            if (source is ButtonBase)
            {
                return true;
            }

            if (source is TextBox textBox && !textBox.IsReadOnly)
            {
                return true;
            }

            source = GetUiParent(source);
        }

        return false;
    }

    private static DependencyObject? GetUiParent(DependencyObject source)
    {
        if (source is FrameworkContentElement contentElement)
        {
            return contentElement.Parent;
        }

        try
        {
            return VisualTreeHelper.GetParent(source);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private int GetActiveMonitorIndex()
    {
        if (_activeMonitorIndex.HasValue)
        {
            return _activeMonitorIndex.Value;
        }

        foreach (var slot in _statusStore.Slots)
        {
            var detectedMonitorIndex = _windowArranger.GetMonitorIndexForWindow(slot.WindowHandle);
            if (detectedMonitorIndex >= 0)
            {
                _activeMonitorIndex = detectedMonitorIndex;
                return detectedMonitorIndex;
            }
        }

        _activeMonitorIndex = _windowArranger.GetDefaultMonitorIndex(_statusStore.Config.Monitor);
        return _activeMonitorIndex.Value;
    }

    private static int NormalizeMonitorIndex(int monitorIndex, int monitorCount)
    {
        if (monitorCount <= 0)
        {
            return 0;
        }

        var normalized = monitorIndex % monitorCount;
        return normalized < 0 ? normalized + monitorCount : normalized;
    }

    // 全ディスプレイ移動でベースが進んだ後に呼ぶ。override が新ベースに一致するスロットは
    // 「単独」ではなくなったとみなして解除し、以降は群れとして扱う（リベースの肝）。
    private void CollapseMonitorOverridesMatchingBase()
    {
        var monitorCount = _windowArranger.GetMonitorCount();
        if (monitorCount <= 0)
        {
            return;
        }

        var baseIndex = NormalizeMonitorIndex(GetActiveMonitorIndex(), monitorCount);
        foreach (var slot in _statusStore.Slots)
        {
            if (!slot.MonitorOverride.HasValue)
            {
                continue;
            }

            if (NormalizeMonitorIndex(slot.MonitorOverride.Value, monitorCount) == baseIndex)
            {
                slot.MonitorOverride = null;
            }
        }
    }

    // モニタ構成が変わったとき（例: 単独移動先のディスプレイを抜いた）に override を健全化する。
    // 正規化後にベースと一致するものは解除、範囲外のものは正規化済み値へ丸める。1 枚運用では
    // すべてベースに収束するので単独移動は自然に解消される。
    private void NormalizeMonitorOverrides()
    {
        var monitorCount = _windowArranger.GetMonitorCount();
        if (monitorCount <= 0)
        {
            return;
        }

        var baseIndex = NormalizeMonitorIndex(GetActiveMonitorIndex(), monitorCount);
        foreach (var slot in _statusStore.Slots)
        {
            if (!slot.MonitorOverride.HasValue)
            {
                continue;
            }

            var normalized = NormalizeMonitorIndex(slot.MonitorOverride.Value, monitorCount);
            if (normalized == baseIndex)
            {
                slot.MonitorOverride = null;
            }
            else if (normalized != slot.MonitorOverride.Value)
            {
                slot.MonitorOverride = normalized;
            }
        }
    }

    // 各カードに現在の実効ディスプレイ（例: "D2"）と色を反映する。
    // バッジ文字は複数モニタかついずれかのスロットが単独移動しているときだけ表示し、全パネルが
    // 同一面に揃っているときは雑音を出さない。色（DisplayBrush）は常時、実効ディスプレイに合わせて
    // 更新する。フォーカス枠の色はこの DisplayBrush を使うため、バッジ非表示でも正しい色が要る。
    private void UpdateDisplayBadges()
    {
        NormalizeMonitorOverrides();

        var monitorCount = _windowArranger.GetMonitorCount();
        var anyOverride = _statusStore.Slots.Any(slot => slot.MonitorOverride.HasValue);
        var showBadges = monitorCount > 1 && anyOverride;
        var baseIndex = GetActiveMonitorIndex();

        foreach (var slot in _statusStore.Slots)
        {
            var effectiveMonitor = slot.MonitorOverride ?? baseIndex;
            slot.DisplayBrush = GetDisplayBrushForMonitor(effectiveMonitor);

            slot.DisplayBadgeText = showBadges && slot.WindowHandle != IntPtr.Zero
                ? $"D{_windowArranger.ResolveMonitorNumber(effectiveMonitor)}"
                : string.Empty;
        }
    }

    // 実効ディスプレイの色を返す。ベースディスプレイは常に緑（作業ベースの目印）。
    // 非ベースは番号の小さい順に 青→紫→金… を割り当てる（ベースが移動しても緑＝ベースを維持）。
    private Brush GetDisplayBrushForMonitor(int monitorIndex)
    {
        var monitorCount = _windowArranger.GetMonitorCount();
        var normalized = NormalizeMonitorIndex(monitorIndex, monitorCount);
        var baseIndex = NormalizeMonitorIndex(GetActiveMonitorIndex(), monitorCount);

        if (normalized == baseIndex)
        {
            return ResolveBrush("AccentBrush");
        }

        // 非ベースの並び順（ベースを除いた昇順での位置）で色を選ぶ。
        var rank = normalized < baseIndex ? normalized : normalized - 1;
        var keys = NonBaseDisplayBrushKeys;
        return ResolveBrush(keys[rank % keys.Length]);
    }

    // リソースが見つからなくても例外を投げない。毎ティックの再描画から呼ばれるため、
    // ここで例外を出すとアプリ全体が落ちる。フォールバックは緑（ベース色）。
    private Brush ResolveBrush(string key)
    {
        return TryFindResource(key) as Brush ?? Brushes.LimeGreen;
    }

    private static readonly string[] NonBaseDisplayBrushKeys =
    [
        "DisplayAccent2Brush",
        "DisplayAccent3Brush",
        "DisplayAccent4Brush"
    ];

    // スロットの実効ディスプレイ（正規化済み）。override があればそれ、無ければベース。
    private int GetSlotMonitorIndex(WindowSlot slot)
    {
        var monitorCount = _windowArranger.GetMonitorCount();
        return NormalizeMonitorIndex(slot.MonitorOverride ?? GetActiveMonitorIndex(), monitorCount);
    }

    private IEnumerable<WindowSlot> FocusedSlots()
    {
        return _statusStore.Slots.Where(slot => slot.IsFocused && slot.WindowHandle != IntPtr.Zero);
    }

    // 管理中スロットのウィンドウハンドル一式。遮蔽判定で「身内」を除外するために使う。
    private IReadOnlyCollection<IntPtr> GetManagedWindowHandles()
    {
        return _statusStore.Slots
            .Where(slot => slot.WindowHandle != IntPtr.Zero)
            .Select(slot => slot.WindowHandle)
            .ToHashSet();
    }

    // 指定ディスプレイで現在フォーカス中のスロット（無ければ null）。except を渡すとそれを除外する。
    private WindowSlot? GetFocusedSlotOnMonitor(int monitorIndex, WindowSlot? except = null)
    {
        var target = NormalizeMonitorIndex(monitorIndex, _windowArranger.GetMonitorCount());
        return _statusStore.Slots.FirstOrDefault(slot =>
            slot.IsFocused
            && slot.WindowHandle != IntPtr.Zero
            && !ReferenceEquals(slot, except)
            && GetSlotMonitorIndex(slot) == target);
    }

    // 各スロットの IsFocused 変化を捉えてフォーカス名オーバーレイを出し入れする。
    // true になった瞬間に対象ディスプレイ中央へ表示し、今表示中のスロットが false に
    // なったら即座に消す。フォーカス制御の全経路は最終的に IsFocused を切り替えるので、
    // ここ一箇所で表示タイミングを面倒見られる。
    private void Slot_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(WindowSlot.IsFocused) || sender is not WindowSlot slot)
        {
            return;
        }

        AcknowledgeAiActivityOnFocusChange(slot);

        if (slot.IsFocused)
        {
            // 非表示（一括最小化）中のフォーカス復帰では画面に何も見えないので出さない。
            if (_areWindowsHidden)
            {
                return;
            }

            _overlayShownForSlot = slot;

            // 1 段目: パネル名（パネルD）、2 段目: ユーザーが付けたタイトル、3 段目: アプリ名。
            // PanelTitle が空、または既定タイトル（「スロット D」）のままのときは 1 段目と
            // 内容が重複するので、タイトル行を省いて 2 行にフォールバックする。
            var title = string.IsNullOrWhiteSpace(slot.PanelTitle)
                || string.Equals(slot.PanelTitle, slot.DefaultPanelTitle, StringComparison.Ordinal)
                ? string.Empty
                : slot.PanelTitle;
            var avoidRect = IsMicroDialActive && _microDialWindow is { } dial
                ? dial.GetExpandedDialScreenRect()
                : (Rect?)null;
            _focusNameOverlay.Show(
                $"パネル{slot.Name}",
                title,
                slot.ApplicationDisplayName,
                GetSlotMonitorIndex(slot),
                avoidRect);
        }
        else if (ReferenceEquals(_overlayShownForSlot, slot))
        {
            _overlayShownForSlot = null;
            _focusNameOverlay.Hide();
        }
    }

    private void SetFocusedSlotForDisplay(WindowSlot slot)
    {
        var monitor = GetSlotMonitorIndex(slot);
        foreach (var other in _statusStore.Slots)
        {
            if (!ReferenceEquals(other, slot) && other.IsFocused && GetSlotMonitorIndex(other) == monitor)
            {
                other.IsFocused = false;
            }
        }

        slot.IsFocused = true;
    }

    // 指定ディスプレイのフォーカスだけを解除する。他ディスプレイのフォーカスは触らない。
    private void ClearFocusedSlotForDisplay(int monitorIndex)
    {
        var target = NormalizeMonitorIndex(monitorIndex, _windowArranger.GetMonitorCount());
        foreach (var slot in _statusStore.Slots)
        {
            if (slot.IsFocused && GetSlotMonitorIndex(slot) == target)
            {
                slot.IsFocused = false;
            }
        }
    }

    // 最大化・復元の DWM アニメーションを壊さず、通常 z-order 帯の相対順だけを整える。
    // パネル本体は topmost 帯、管理対象は通常帯なので、順序は常に
    // パネル本体 > 1面フォーカス > 同じ面の4面スロットになる。
    // 最背面指定時は管理窓のまとまりを通常帯の末尾へ置き、他アプリより前へ戻さない。
    private bool EnsureFocusedSlotAboveTiles(WindowSlot focusedSlot, bool bringToFrontOnce = false)
    {
        var monitor = GetSlotMonitorIndex(focusedSlot);
        BringPanelToFrontImmediate();
        var focusedLayerApplied = _managedWindowLayerMode == WindowSlot.SlotWindowLayerMode.Backmost
            ? _windowArranger.SetBackmost(focusedSlot.WindowHandle)
            : bringToFrontOnce
                ? _windowArranger.BringToFrontOnce(focusedSlot.WindowHandle)
                : _windowArranger.BringToFrontWithoutTopmost(focusedSlot.WindowHandle);

        if (bringToFrontOnce)
        {
            // 他スレッドの一時topmost解除が未反映の間に相対配置すると、タイルまでtopmostになる。
            // 前面ボタンの後は遅延した読み取り検査で、通常帯へ戻った窓だけの順序を補正する。
            BringPanelToFrontImmediate();
            return focusedLayerApplied;
        }

        var orderedAny = false;
        foreach (var slot in _statusStore.Slots)
        {
            if (!ReferenceEquals(slot, focusedSlot)
                && slot.WindowHandle != IntPtr.Zero
                && GetSlotMonitorIndex(slot) == monitor)
            {
                if (_managedWindowLayerMode == WindowSlot.SlotWindowLayerMode.Backmost)
                {
                    // フォーカスを末尾へ送った後にタイルを送ると、他アプリ > 1面 > 4面となる。
                    orderedAny |= _windowArranger.SetBackmost(slot.WindowHandle);
                }
                else
                {
                    // 通常のフォーカス遷移では各タイルを直後へ置き、画面の覆いを維持する。
                    _windowArranger.ReleaseTopmostIfNeeded(slot.WindowHandle);
                    orderedAny |= _windowArranger.PlaceDirectlyBehind(slot.WindowHandle, focusedSlot.WindowHandle);
                }
            }
        }

        BringPanelToFrontImmediate();
        return focusedLayerApplied || orderedAny;
    }

    // フォーカス遷移が落ち着いた後の検査用。正常な Z 順では何も書き込まない。
    // 4 面側が実際に 1 面より上へ出た場合だけ、その4面を非アクティブのまま直後へ戻す。
    // フォーカス窓自体を再前面化しないため、Electron の白い再描画や DWM ズームを誘発しない。
    private bool RepairFocusedZOrderIfNeeded(WindowSlot focusedSlot)
    {
        if (ReconcileExternalWindowFocus() || _focusSwitchArrangeCancellation is not null
            || !focusedSlot.IsFocused || focusedSlot.WindowHandle == IntPtr.Zero
            || _windowArranger.IsInTopmostLayer(focusedSlot.WindowHandle))
        {
            return false;
        }

        var monitor = GetSlotMonitorIndex(focusedSlot);
        var repaired = false;
        foreach (var slot in _statusStore.Slots)
        {
            if (ReferenceEquals(slot, focusedSlot)
                || slot.WindowHandle == IntPtr.Zero
                || GetSlotMonitorIndex(slot) != monitor
                || !_windowArranger.IsAbove(slot.WindowHandle, focusedSlot.WindowHandle))
            {
                continue;
            }

            _windowArranger.ReleaseTopmostIfNeeded(slot.WindowHandle);
            repaired |= _windowArranger.PlaceDirectlyBehind(slot.WindowHandle, focusedSlot.WindowHandle);
        }

        if (repaired)
        {
            BringPanelToFrontImmediate();
            DiagnosticLog.Write($"Repaired focused z-order for slot {focusedSlot.Name} without activating managed windows.");
        }

        return repaired;
    }

    private void RepairAllFocusedZOrdersIfNeeded()
    {
        if (_areWindowsHidden
            || WindowState == WindowState.Minimized
            || _isWindowMoveOrResizeActive
            || IsAnyMouseButtonPressed())
        {
            return;
        }

        foreach (var focusedSlot in FocusedSlots().ToList())
        {
            RepairFocusedZOrderIfNeeded(focusedSlot);
        }
    }

    // 全ディスプレイのフォーカス中スロットを、各実効ディスプレイで最大化・前面に立て直す。
    // Arrange（非フォーカスのタイル配置）の後に呼び、各面の 1 面表示を保つ。
    // フォアグラウンド（SetForegroundWindow）は奪わない。複数ウィンドウへ繰り返し奪うと
    // アクティベーション争奪でちらつき・ハングを招くため、最大化と z-order だけ整える。
    private void ReassertAllFocusedSlots()
    {
        foreach (var focusedSlot in FocusedSlots().ToList())
        {
            _windowArranger.MaximizeOnMonitor(focusedSlot.WindowHandle, GetSlotMonitorIndex(focusedSlot));
            EnsureFocusedSlotAboveTiles(focusedSlot);
        }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && IsAnyStandardPickerPopupOpen())
        {
            CloseSlotCliPickerPopup();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && _launchStagingOverlay.IsActive)
        {
            DiagnosticLog.Write(LogLevel.Info, "Launch/close staging overlay dismissed by Escape key.");
            _launchStagingOverlay.DismissImmediate();
            e.Handled = true;
            return;
        }

        if (AiHookSettingsPreviewOverlay.Visibility == Visibility.Visible && e.Key == Key.Escape)
        {
            HideAiHookSettingsPreviewDialog();
            e.Handled = true;
            return;
        }

        if (CodexHookApprovalOverlay.Visibility == Visibility.Visible && e.Key == Key.Escape)
        {
            HideCodexHookApprovalDialog();
            e.Handled = true;
            return;
        }

        if (AiNotifyAnalysisOverlay.Visibility == Visibility.Visible && e.Key == Key.Escape)
        {
            HideAiNotifyAnalysisDialog();
            e.Handled = true;
            return;
        }

        if (VscodeProcessRecoveryConfirmOverlay.Visibility == Visibility.Visible && e.Key == Key.Escape)
        {
            HideVscodeProcessRecoveryConfirmDialog();
            e.Handled = true;
            return;
        }

        if (AppExitConfirmOverlay.Visibility == Visibility.Visible && e.Key == Key.Escape)
        {
            HideAppExitConfirmDialog();
            DiagnosticLog.Write(LogLevel.Info, "Panel close canceled by user.");
            ScheduleFocusedSlotReassert();
            e.Handled = true;
            return;
        }

        if (CloseAllConfirmOverlay.Visibility == Visibility.Visible && e.Key == Key.Escape)
        {
            HideCloseAllConfirmDialog();
            e.Handled = true;
            return;
        }

        if (ClearSlotInfoOverlay.Visibility == Visibility.Visible && e.Key == Key.Escape)
        {
            HideClearSlotInfoDialog();
            e.Handled = true;
            return;
        }

        if (ReservedSlotConfirmOverlay.Visibility == Visibility.Visible && e.Key == Key.Escape)
        {
            HideReservedSlotConfirmDialog();
            e.Handled = true;
            return;
        }

        if (DeleteStoredPanelOverlay.Visibility == Visibility.Visible && e.Key == Key.Escape)
        {
            HideDeleteStoredPanelDialog();
            e.Handled = true;
            return;
        }

        if (HelpOverlay.Visibility == Visibility.Visible && e.Key == Key.Escape)
        {
            HideHelpDialog();
            e.Handled = true;
            return;
        }

        // 結果ダイアログ・ログは設定の上に重ねて開くので、Escape は上から順に閉じる。
        if (MaintenanceResultOverlay.Visibility == Visibility.Visible && e.Key == Key.Escape)
        {
            MaintenanceResultOverlay.Visibility = Visibility.Collapsed;
            e.Handled = true;
            return;
        }

        if (LogOverlay.Visibility == Visibility.Visible && e.Key == Key.Escape)
        {
            LogOverlay.Visibility = Visibility.Collapsed;
            e.Handled = true;
            return;
        }

        if (SettingsOverlay.Visibility == Visibility.Visible
            && AiHookGuidePanel.Visibility == Visibility.Visible && e.Key == Key.Escape)
        {
            HideAiHookGuide();
            e.Handled = true;
            return;
        }

        if (SettingsOverlay.Visibility == Visibility.Visible && e.Key == Key.Escape)
        {
            HideSettingsDialog();
            e.Handled = true;
            return;
        }

        if (DiskCleanupConfirmOverlay.Visibility == Visibility.Visible && e.Key == Key.Escape)
        {
            HideDiskCleanupConfirmDialog();
            e.Handled = true;
            return;
        }

        if (DataFolderAnalysisOverlay.Visibility == Visibility.Visible && e.Key == Key.Escape)
        {
            HideDataFolderAnalysisDialog();
            e.Handled = true;
            return;
        }

        if (DiskCleanupOverlay.Visibility == Visibility.Visible && e.Key == Key.Escape)
        {
            HideDiskCleanupDialog();
            e.Handled = true;
            return;
        }

        if (SystemMonitorOverlay.Visibility == Visibility.Visible && e.Key == Key.Escape)
        {
            HideSystemMonitorDialog();
            e.Handled = true;
            return;
        }

        if (StoredRenameOverlay.Visibility == Visibility.Visible && e.Key == Key.Escape)
        {
            HideStoredRenameDialog();
            e.Handled = true;
            return;
        }

        if (IsStoredAssignArmed && e.Key == Key.Escape)
        {
            SelectOverviewStoredPanel(null);
            e.Handled = true;
            return;
        }

        base.OnPreviewKeyDown(e);
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        CancelScheduledFocusedSlotReassert();
        CancelScheduledPostLaunchArrange();

        if (!App.IsSessionEnding && !_closeConfirmed)
        {
            e.Cancel = true;
            ShowAppExitConfirmDialog();
            return;
        }

        // アプリ終了が確定した瞬間に、起動／終了マスクや黒画面シールド・終了確認・極小円形ダイヤルを確実に片付ける。
        CloseStandaloneExitConfirmDialog();
        CloseStandaloneCloseAllConfirmDialog();
        _launchStagingOverlay.DismissImmediate();
        DisposeMicroDialWindow();

        // 非表示中にアプリが終了される場合、管理中ウィンドウを復元してから閉じる
        if (_areWindowsHidden)
        {
            foreach (var slot in _statusStore.Slots)
            {
                _windowArranger.Restore(slot.WindowHandle);
                slot.IsHidden = false;
            }

            _areWindowsHidden = false;
            _hiddenFocusedSlots.Clear();
            ArrangeSlotsOnActiveMonitor(false);
        }

        base.OnClosing(e);
    }

    // HwndSource.AddHook はフックを弱参照でしか保持しないため、デリゲートを自分で
    // 強参照しておかないと GC 後にフックが黙って外れ、DPI 補正や移動中判定が
    // ある時点から効かなくなる。フィールドに保持して寿命をウィンドウと揃える。
    private HwndSourceHook? _panelWindowProcHookKeepAlive;
    private readonly CaptionDragStarter _captionDragStarter = new();

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        _panelWindowProcHookKeepAlive = PanelWindowProcHook;
        HwndSource.FromHwnd(handle)?.AddHook(_panelWindowProcHookKeepAlive);
        ApplyRoundedWindowCorners(handle);
        ArmStartupRevealCloak(handle);
    }

    // カードや控え一覧と揃えて、パネル自体も角丸にする。AllowsTransparency を使うと描画が重く
    // なるため、Windows 11 の DWM 角丸を使う（Windows 10 では属性が無視され、従来どおり四角）。
    // 枠線の色もカードの枠と同じ落ち着いた色にして、システム既定の明るい縁取りを避ける。
    private static void ApplyRoundedWindowCorners(IntPtr handle)
    {
        var cornerPreference = DwmwcpRound;
        _ = DwmSetWindowAttribute(handle, DwmwaWindowCornerPreference, ref cornerPreference, sizeof(int));
        var borderColor = PanelBorderColorRef;
        _ = DwmSetWindowAttribute(handle, DwmwaBorderColor, ref borderColor, sizeof(int));
    }

    protected override void OnClosed(EventArgs e)
    {
        CancelInlineTitleClick();
        // パネルのクローズ要求が来たことを記録。App.OnExit の正常終了マーカーと突き合わせると、
        // 「閉じ操作は届いたのに終了処理が完走しなかった（＝終了直前のハング）」も切り分けられる。
        DiagnosticLog.Write(LogLevel.Info, "Main panel window closed; requesting application shutdown.");

        _refreshTimer.Stop();
        _copilotWatchTimer?.Stop();
        _systemMonitorTimer.Stop();
        _refreshCancellation.Cancel();
        CancelFolderSizeCalculation();
        _panelFrontRestoreCancellation?.Cancel();
        _panelFrontRestoreCancellation?.Dispose();
        CancelFocusSwitchArrange();
        _focusedSlotReassertCancellation?.Cancel();
        _focusedSlotReassertCancellation?.Dispose();
        _postLaunchArrangeCancellation?.Cancel();
        _postLaunchArrangeCancellation?.Dispose();
        CloseSlotCliPickerPopup();
        StopPanelLocateEmphasis();
        CloseStandaloneExitConfirmDialog();
        CloseStandaloneCloseAllConfirmDialog();
        CompleteMinimizeAnimationImmediately();
        CompleteRestoreRevealImmediately();
        CleanupLaunchPresentationOnClose();
        DisposeMicroDialWindow();
        _focusSwitchShieldWindow.Dispose();
        _focusNameOverlay.Close();
        base.OnClosed(e);

        // App は ShutdownMode=OnExplicitShutdown のため、メインウィンドウを閉じても自動終了しない。
        // 従来の OnLastWindowClose と同じ「パネルを閉じたらアプリも終わる」挙動を保つため、
        // メインウィンドウのクローズ時にここで明示的に終了させる。
        Application.Current?.Shutdown();
    }

    private IntPtr PanelWindowProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // パネルウィンドウのタイトルバードラッグ中に focused slot の reassert が走ると
        // SetForegroundWindow で前面が奪われ、ネイティブ移動ループが破棄されてパネルが
        // 元位置に戻ってしまう。WM_ENTERSIZEMOVE / WM_EXITSIZEMOVE で操作中フラグを立てる。
        const int WM_ENTERSIZEMOVE = 0x0231;
        const int WM_EXITSIZEMOVE = 0x0232;
        // 別 DPI のディスプレイへ移ると Windows が送ってくる。lParam に「移動先 DPI に合わせた
        // 推奨ウィンドウ矩形（物理px）」が入る。
        const int WM_DPICHANGED = 0x02E0;
        // タスクバーのアイコンのクリック・Win+↓・システムメニュー（Alt+Space）からの最小化も、ボタンと同じ吸い込み演出にそろえる。
        const int WM_SYSCOMMAND = 0x0112;
        const int SC_MINIMIZE = 0xF020;
        // 最小化中のパネルが元の位置へ戻される直前に届く（タスクバーのクリック・Alt+Tab など、どの経路の復元でも来る）。
        const int WM_WINDOWPOSCHANGING = 0x0046;

        // タイトルバーを押しただけで UI スレッドが 0.5 秒止まり、光の周回や点滅が固まるのを防ぐ。
        if (_captionDragStarter.TryHandle(hwnd, msg, wParam, lParam))
        {
            SuppressFocusedSlotReassertForPanelInput();
            handled = true;
            return IntPtr.Zero;
        }

        switch (msg)
        {
            case WmDwmSendIconicThumbnail:
                // 極小表示中にタスクバーのアイコンへマウスオーバーしたとき、旧 MicroPanel ではなく新しい円形ダイヤルを映す。
                if (TryProvideTaskbarIconicThumbnail(hwnd, lParam))
                {
                    handled = true;
                }

                break;
            case WM_WINDOWPOSCHANGING:
                ArmRestoreRevealIfRestoring(hwnd, lParam);
                break;
            case WM_SYSCOMMAND:
                if ((wParam.ToInt64() & 0xFFF0) == SC_MINIMIZE && TryInterceptSystemMinimize())
                {
                    handled = true;
                }

                break;
            case WM_ENTERSIZEMOVE:
                _isWindowMoveOrResizeActive = true;
                SuppressFocusedSlotReassertForPanelInput();
                break;
            case WM_EXITSIZEMOVE:
                _isWindowMoveOrResizeActive = false;
                SuppressFocusedSlotReassertForPanelInput();
                break;
            case WM_DPICHANGED:
                // 解像度（DPI）の異なるディスプレイ間を移動・復元したとき、WPF 既定の DPI 追従と
                // このアプリが物理pxで行うサイズ指定が二重適用され、ウィンドウが過大化して下部に
                // 余白ができることがある（特に高DPI側で最小化→低DPI側へドラッグ→復元）。
                // handled は立てず WPF 本来の DPI（描画スケール）更新はそのまま行わせたうえで、
                // 遷移が落ち着いた次のフレームで、Windows が lParam で渡した「移動先 DPI 用の推奨
                // 矩形（物理px）」へ最終サイズを合わせ直し、二重スケールの取りこぼしを正す。
                if (lParam != IntPtr.Zero)
                {
                    var suggested = Marshal.PtrToStructure<RECT>(lParam);
                    _ = Dispatcher.BeginInvoke(
                        DispatcherPriority.Render,
                        new Action(() => ApplyDpiSuggestedBounds(suggested)));
                }

                break;
        }

        return IntPtr.Zero;
    }

    // WM_DPICHANGED で受け取った推奨矩形（物理px）へウィンドウを合わせ直す。最小化中は
    // 復元後に改めて DPICHANGED が来るので何もしない。推奨矩形へ SetWindowPos すると WM_SIZE が
    // 走って WPF が中身を測り直すため、二重スケールで膨らんだ状態と下部の余白が解消される。
    private void ApplyDpiSuggestedBounds(RECT suggested)
    {
        if (WindowState == WindowState.Minimized)
        {
            return;
        }

        var panelHandle = new WindowInteropHelper(this).Handle;
        if (panelHandle == IntPtr.Zero)
        {
            return;
        }

        SetWindowPos(
            panelHandle,
            IntPtr.Zero,
            suggested.Left,
            suggested.Top,
            suggested.Right - suggested.Left,
            suggested.Bottom - suggested.Top,
            SWP_NOZORDER | SWP_NOACTIVATE);
    }

    // 最小化からの復元後に、ウィンドウが現在載っているディスプレイの実DPIに合わせて
    // 物理サイズを引き直す。WPF の論理サイズ（DIP）× 現在DPI/96 を正しい物理サイズとし、
    // 旧ディスプレイのスケールを引きずって膨らんだ状態を是正する。位置は現状を維持する。
    // 標準表示以外（コンパクト/極小）は各モードが独自にサイズ管理するため対象外。
    private void CorrectWindowSizeForCurrentDpi()
    {
        if (!IsStandardMode || WindowState == WindowState.Minimized)
        {
            return;
        }

        var panelHandle = new WindowInteropHelper(this).Handle;
        if (panelHandle == IntPtr.Zero)
        {
            return;
        }

        var dpi = GetDpiForWindow(panelHandle);
        if (dpi == 0)
        {
            return;
        }

        // WPF の論理サイズ（DIP）。ウィンドウ定義の Width/Height がそのまま使える。
        var logicalWidth = Width;
        var logicalHeight = Height;
        if (double.IsNaN(logicalWidth) || double.IsNaN(logicalHeight) || logicalWidth <= 0 || logicalHeight <= 0)
        {
            return;
        }

        var scale = dpi / 96.0;
        var expectedWidthPx = (int)Math.Round(logicalWidth * scale);
        var expectedHeightPx = (int)Math.Round(logicalHeight * scale);

        if (!_windowArranger.TryGetWindowBounds(panelHandle, out var current))
        {
            return;
        }

        // 既に期待サイズに収まっていれば何もしない（毎回 SetWindowPos して揺らさない）。
        if (Math.Abs(current.Width - expectedWidthPx) <= 2 && Math.Abs(current.Height - expectedHeightPx) <= 2)
        {
            return;
        }

        SetWindowPos(
            panelHandle,
            IntPtr.Zero,
            current.Left,
            current.Top,
            expectedWidthPx,
            expectedHeightPx,
            SWP_NOZORDER | SWP_NOACTIVATE);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwcpRound = 2;
    // COLORREF (0x00BBGGRR) で #2E3832（BorderBrushSoft）。
    private const int PanelBorderColorRef = 0x0032382E;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    // ウィンドウが現在載っているディスプレイの DPI 倍率（100%=1.0, 150%=1.5）。
    // 取得できないときは WPF が認識している倍率→1.0 の順でフォールバックする。
    private double GetCurrentDpiScale(IntPtr panelHandle)
    {
        if (panelHandle != IntPtr.Zero)
        {
            var dpi = GetDpiForWindow(panelHandle);
            if (dpi > 0)
            {
                return dpi / 96.0;
            }
        }

        var wpfDpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        return wpfDpi > 0 ? wpfDpi : 1.0;
    }

    private async Task RunBusyAsync(Func<Task> action)
    {
        _isBusy = true;
        SetBusyState(true);

        try
        {
            await action();
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write(ex);
            _statusStore.Message = ex.Message;
        }
        finally
        {
            _isBusy = false;
            SetBusyState(false);
        }
    }

    private void SetBusyState(bool busy)
    {
        LaunchButton.IsEnabled = !busy && HasLaunchableWorkspaceSlot();
        TopmostAllButton.IsEnabled = !busy;
        BackmostAllButton.IsEnabled = !busy;
        ToggleMonitorButton.IsEnabled = !busy;
        ToggleVisibilityButton.IsEnabled = !busy;
        SaveSettingsButton.IsEnabled = !busy;
        LoadSettingsButton.IsEnabled = !busy;
        CloseAllButton.IsEnabled = !busy;
        SystemMonitorButton.IsEnabled = !busy;
        DownloadsFolderButton.IsEnabled = !busy;
        SettingsButton.IsEnabled = !busy;
        HelpButton.IsEnabled = !busy;
        DisplayModeButton.IsEnabled = !busy;
        StandardJumpButton.IsEnabled = !busy;
        CompactJumpButton.IsEnabled = !busy;
        MicroJumpButton.IsEnabled = !busy;
        CompactVisibilityButton.IsEnabled = !busy;
        MicroVisibilityButton.IsEnabled = !busy;
        CompactBarPanel.IsEnabled = !busy;
        StoredOverviewToggleButton.IsEnabled = !busy;
        StoredOverviewRoot.IsEnabled = !busy;
        SettingsOverlay.IsEnabled = !busy;
        SystemMonitorOverlay.IsEnabled = !busy;
        DiskCleanupOverlay.IsEnabled = !busy;
        DiskCleanupConfirmOverlay.IsEnabled = !busy;
        VscodeProcessRecoveryConfirmOverlay.IsEnabled = !busy;
        StandardAiAppsPickerButton.IsEnabled = !busy;
        CompactTopmostButton.IsEnabled = !busy;
        CompactBackmostButton.IsEnabled = !busy;
    }

    private void RefreshLaunchButtonAvailability()
    {
        LaunchButton.IsEnabled = !_isBusy && HasLaunchableWorkspaceSlot();
        LaunchButton.ToolTip = _statusStore.LaunchButtonToolTip;
    }

    private bool HasLaunchableWorkspaceSlot()
    {
        return _statusStore.Slots.Any(slot =>
        {
            var application = _statusStore.FindApplication(slot.ApplicationId);
            return application is not null
                && application.IsWorkspaceApplication
                && _applicationLauncher.CanLaunchWorkspaceApplication(application, _statusStore.Config);
        });
    }

    private enum PanelFrameVisual
    {
        Normal,
        Emphasis
    }

    private bool IsCompactMode => _displayMode == DisplayMode.Compact;
    private bool IsMicroMode => _displayMode == DisplayMode.Micro;
    private bool IsStandardMode => _displayMode == DisplayMode.Standard;

    private void SuppressFocusedSlotReassertForPanelInput()
    {
        if (!_statusStore.Slots.Any(slot => slot.IsFocused))
        {
            return;
        }

        _suppressFocusedSlotReassertUntil = DateTimeOffset.UtcNow + FocusedSlotReassertInputSuppressWindow;
        CancelScheduledFocusedSlotReassert();
    }

    private static bool IsAnyMouseButtonPressed()
    {
        return Mouse.LeftButton == MouseButtonState.Pressed
            || Mouse.RightButton == MouseButtonState.Pressed
            || Mouse.MiddleButton == MouseButtonState.Pressed
            || Mouse.XButton1 == MouseButtonState.Pressed
            || Mouse.XButton2 == MouseButtonState.Pressed;
    }
}
