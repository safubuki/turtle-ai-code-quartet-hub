using System.Collections.ObjectModel;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using TurtleAIQuartetHub.Panel.Models;

namespace TurtleAIQuartetHub.Panel.Services;

public sealed class StatusStore : INotifyPropertyChanged
{
    private static readonly TimeSpan WorkspaceRefreshInterval = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan SlowRefreshLogInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SlowSlotProbeLogInterval = TimeSpan.FromSeconds(5);
    internal const int StoredPanelsPerPage = 5;
    // 1 段 5 枚で 10 段（計 50 件）。保存は番号（Index）ごとなので、列や段を増やしても既存の控えはそのまま読み込める。
    internal const int StoredPanelPageCount = 10;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly record struct PanelSnapshot(string PanelTitle, string WorkspacePath, string ApplicationId)
    {
        public bool HasContent => !string.IsNullOrWhiteSpace(PanelTitle) || !string.IsNullOrWhiteSpace(WorkspacePath);
    }

    private string _message;
    private bool _vsCodeUseHttpProxy;
    private string _vsCodeHttpProxy = string.Empty;
    private string _vsCodeHttpNoProxy = string.Empty;
    private LauncherApplication? _selectedWorkspaceApplication;
    private StoredPanelPage? _selectedStoredPanelPage;
    private bool _suppressPersistence;
    private readonly Dictionary<string, DateTimeOffset> _workspaceRefreshTimestamps = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastSlowSlotProbeLogAtBySlot = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _lastSlowRefreshLogAt = DateTimeOffset.MinValue;

    public StatusStore(AppConfig config)
    {
        Config = config;
        var applicationDetectionService = new ApplicationDetectionService();
        Applications = new ObservableCollection<LauncherApplication>(applicationDetectionService.Detect(config));
        WorkspaceApplications = new ObservableCollection<LauncherApplication>(Applications.Where(app => app.IsWorkspaceApplication));
        AuxiliaryApplications = new ObservableCollection<LauncherApplication>(Applications.Where(app => app.ShowInAuxiliaryLauncher));
        ApplicationPathSettings = new ObservableCollection<ApplicationPathSetting>(
            Applications.Select(app => new ApplicationPathSetting(app)));
        Slots = new ObservableCollection<WindowSlot>(config.Slots.Select(slot => new WindowSlot(slot)));
        StoredPanels = new ObservableCollection<StoredPanelSlot>(
            Enumerable.Range(1, StoredPanelsPerPage * StoredPanelPageCount).Select(index => new StoredPanelSlot(index)));
        StoredPanelPages = new ObservableCollection<StoredPanelPage>(
            Enumerable.Range(0, StoredPanelPageCount)
                .Select(pageIndex => new StoredPanelPage(
                    pageIndex + 1,
                    StoredPanels.Skip(pageIndex * StoredPanelsPerPage).Take(StoredPanelsPerPage))));
        SelectStoredPanelPage(StoredPanelPages.FirstOrDefault());
        LoadSavedPanelStates();
        foreach (var slot in Slots)
        {
            ApplyApplicationMetadata(slot);
            slot.PropertyChanged += Slot_PropertyChanged;
        }

        foreach (var storedPanel in StoredPanels)
        {
            ApplyApplicationMetadata(storedPanel);
            storedPanel.PropertyChanged += StoredPanel_PropertyChanged;
        }

        SelectWorkspaceApplication(config.DefaultWorkspaceApplicationId);
        _message = config.LoadWarning ?? $"設定を読み込みました: {config.ConfigSource}";
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public AppConfig Config { get; }

    public ObservableCollection<LauncherApplication> Applications { get; }

    public ObservableCollection<LauncherApplication> WorkspaceApplications { get; }

    public ObservableCollection<LauncherApplication> AuxiliaryApplications { get; }

    public ObservableCollection<ApplicationPathSetting> ApplicationPathSettings { get; }

    public LauncherApplication? SelectedWorkspaceApplication
    {
        get => _selectedWorkspaceApplication;
        private set
        {
            if (ReferenceEquals(_selectedWorkspaceApplication, value))
            {
                return;
            }

            if (_selectedWorkspaceApplication is not null)
            {
                _selectedWorkspaceApplication.IsSelected = false;
            }

            _selectedWorkspaceApplication = value;
            if (_selectedWorkspaceApplication is not null)
            {
                _selectedWorkspaceApplication.IsSelected = true;
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(LaunchButtonText));
            OnPropertyChanged(nameof(LaunchButtonToolTip));
            OnPropertyChanged(nameof(CanLaunchSelectedWorkspaceApplication));
        }
    }

    public string LaunchButtonText => "Launch Quartet（一括起動）";

    public string LaunchButtonToolTip => "各パネルで選択されている VS Code / Antigravity / CLI で未起動のスロットを一括起動します。";

    public bool CanLaunchSelectedWorkspaceApplication => SelectedWorkspaceApplication?.IsAvailable == true;

    public ObservableCollection<WindowSlot> Slots { get; }

    public ObservableCollection<StoredPanelSlot> StoredPanels { get; }

    public ObservableCollection<StoredPanelPage> StoredPanelPages { get; }

    public StoredPanelPage? SelectedStoredPanelPage
    {
        get => _selectedStoredPanelPage;
        private set
        {
            if (ReferenceEquals(_selectedStoredPanelPage, value))
            {
                return;
            }

            _selectedStoredPanelPage = value;
            OnPropertyChanged();
        }
    }

    public string Message
    {
        get => _message;
        set
        {
            if (_message == value)
            {
                return;
            }

            _message = value;
            DiagnosticLog.Write(value);
            OnPropertyChanged();
        }
    }

    public bool VsCodeUseHttpProxy
    {
        get => _vsCodeUseHttpProxy;
        set
        {
            if (_vsCodeUseHttpProxy == value)
            {
                return;
            }

            _vsCodeUseHttpProxy = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(VsCodeProxyFieldsEnabled));
        }
    }

    public bool VsCodeProxyFieldsEnabled => VsCodeUseHttpProxy;

    public string VsCodeHttpProxy
    {
        get => _vsCodeHttpProxy;
        set => SetNetworkField(ref _vsCodeHttpProxy, value ?? string.Empty);
    }

    public string VsCodeHttpNoProxy
    {
        get => _vsCodeHttpNoProxy;
        set => SetNetworkField(ref _vsCodeHttpNoProxy, value ?? string.Empty);
    }

    public LauncherApplication? FindApplication(string? applicationId)
    {
        var normalizedId = AppConfig.NormalizeApplicationId(applicationId, Config.DefaultWorkspaceApplicationId);
        return Applications.FirstOrDefault(app => string.Equals(app.Id, normalizedId, StringComparison.OrdinalIgnoreCase))
            ?? Applications.FirstOrDefault(app => string.Equals(app.Id, AppConfig.VsCodeApplicationId, StringComparison.OrdinalIgnoreCase));
    }

    public LauncherApplication? FindAvailableWorkspaceApplication(string? applicationId)
    {
        var application = FindApplication(applicationId);
        if (application is { IsWorkspaceApplication: true, IsAvailable: true })
        {
            return application;
        }

        return WorkspaceApplications.FirstOrDefault(app => app.IsAvailable)
            ?? WorkspaceApplications.FirstOrDefault();
    }

    public bool SelectWorkspaceApplication(string? applicationId)
    {
        var application = FindApplication(applicationId);
        if (application is null || !application.IsWorkspaceApplication)
        {
            application = WorkspaceApplications.FirstOrDefault(app => string.Equals(app.Id, AppConfig.VsCodeApplicationId, StringComparison.OrdinalIgnoreCase))
                ?? WorkspaceApplications.FirstOrDefault();
        }

        if (application is null)
        {
            return false;
        }

        SelectedWorkspaceApplication = application;
        return application.IsAvailable;
    }

    public bool SelectWorkspaceApplication(LauncherApplication application)
    {
        if (!WorkspaceApplications.Contains(application))
        {
            return false;
        }

        SelectedWorkspaceApplication = application;
        return application.IsAvailable;
    }

    public void SetSlotApplication(WindowSlot slot, LauncherApplication application)
    {
        slot.ApplicationId = application.Id;
        ApplyApplicationMetadata(slot);
        SavePanelStates();
    }

    public void ResetApplicationPathSettings()
    {
        ApplicationPathSettings.Clear();
        foreach (var application in Applications)
        {
            ApplicationPathSettings.Add(new ApplicationPathSetting(application));
        }

        ResetVsCodeNetworkSettings();
    }

    public void ResetVsCodeNetworkSettings()
    {
        if (Config.ManageVsCodeUserSettings)
        {
            VsCodeUseHttpProxy = Config.VsCodeUseHttpProxy;
            VsCodeHttpProxy = Config.VsCodeHttpProxy;
            VsCodeHttpNoProxy = Config.VsCodeHttpNoProxy;
            return;
        }

        if (VscodeUserSettings.TryReadNetworkSettings(Config, out var current))
        {
            VsCodeUseHttpProxy = current.UseHttpProxy;
            VsCodeHttpProxy = current.HttpProxy;
            VsCodeHttpNoProxy = current.HttpNoProxy;
            return;
        }

        VsCodeUseHttpProxy = false;
        VsCodeHttpProxy = string.Empty;
        VsCodeHttpNoProxy = string.Empty;
    }

    public string ApplyVsCodeNetworkSettings()
    {
        var settings = new VscodeUserSettings.NetworkSettings(
            VsCodeUseHttpProxy,
            VsCodeHttpProxy,
            VsCodeHttpNoProxy);
        var validationError = settings.Validate();
        if (validationError is not null)
        {
            return validationError;
        }

        Config.ManageVsCodeUserSettings = true;
        Config.VsCodeUseHttpProxy = settings.UseHttpProxy;
        Config.VsCodeHttpProxy = settings.HttpProxy.Trim();
        Config.VsCodeHttpNoProxy = settings.HttpNoProxy.Trim();
        Config.SaveToUserConfig();

        var result = VscodeUserSettings.ApplyNetworkSettings(Config, settings);
        if (result.Errors.Count > 0)
        {
            return $"一部のパネル専用 settings.json へ書けませんでした: {string.Join(" / ", result.Errors)}";
        }

        var mode = settings.UseHttpProxy ? "プロキシ環境" : "オープンネットワーク";
        return result.ProfilesWritten > 0
            ? $"{mode} を {result.ProfilesWritten} 個のパネル専用設定へ保存しました。開いている窓は開き直すと反映されます。"
            : $"{mode} を保存しました。次にハブから VS Code を開いたときから使います。いつもの settings.json は変えていません。";
    }

    /// <summary>プロキシをハブから指定するのをやめ、いつもの VS Code と同じ扱いへ戻す。</summary>
    public string StopManagingVsCodeNetworkSettings()
    {
        Config.ManageVsCodeUserSettings = false;
        Config.SaveToUserConfig();
        ResetVsCodeNetworkSettings();
        return Config.UseDedicatedUserDataDirs
            ? "プロキシのハブからの指定をやめました。パネル専用設定に書いた値は残っています。「いつもの設定に揃える」で戻せます。"
            : "プロキシのハブからの指定をやめました。次に開いたときから、いつもの VS Code と同じ設定を使います。";
    }

    /// <summary>
    /// VS Code の設定を「いつもの VS Code と共有」と「パネルごとに専用」で切り替える。
    /// 開いている窓は起動時の user-data を使い続けるため、管理中の窓が残っている間は切り替えない。
    /// </summary>
    public bool TrySetDedicatedVsCodeUserData(bool useDedicated, out string message)
    {
        if (Config.UseDedicatedUserDataDirs == useDedicated)
        {
            message = string.Empty;
            return false;
        }

        if (Slots.Any(slot => slot.IsVsCodeApplication && slot.WindowHandle != IntPtr.Zero))
        {
            message = "パネルの VS Code をすべて閉じてから切り替えてください。開いている窓は、開いたときの設定を使い続けるためです。";
            return false;
        }

        Config.UseDedicatedUserDataDirs = useDedicated;
        Config.KeepDedicatedUserData = !useDedicated && Directory.Exists(DedicatedUserDataRoot);
        Config.SaveToUserConfig();
        ResetVsCodeNetworkSettings();
        message = useDedicated
            ? "パネルごとの専用設定に切り替えました。サインインや AI のモデル選択は、パネルごとに必要になります。"
            : "いつもの VS Code と同じ設定に切り替えました。次に開いたときから、設定・拡張機能の状態・サインイン・AI のモデル選択が全パネル共通になります。";
        return true;
    }

    public string DedicatedUserDataRoot => Path.Combine(Config.StateDirectory, "user-data");

    /// <summary>共有へ切り替えたあとも残している、以前のパネル専用データがあるか。</summary>
    public bool HasKeptDedicatedUserData =>
        !Config.UseDedicatedUserDataDirs && Config.KeepDedicatedUserData && Directory.Exists(DedicatedUserDataRoot);

    public string DiscardKeptDedicatedUserData()
    {
        Config.KeepDedicatedUserData = false;
        Config.SaveToUserConfig();
        return "以前のパネル専用データは、VS Code をすべて閉じた状態で次にハブを起動したときに片付けます。";
    }

    /// <summary>全パネルの専用設定を、いつもの VS Code と同じ内容へ揃える。</summary>
    public string AlignDedicatedVsCodeSettings()
    {
        var standard = SlotUserDataPaths.GetInstalledUserDataDirectory(Config);
        var changed = 0;
        var errors = new List<string>();
        foreach (var slot in Config.Slots)
        {
            try
            {
                var directory = SlotUserDataPaths.GetUserDataDirectory(slot.Name, Config);
                if (Directory.Exists(directory))
                {
                    changed += VscodeSettingsSync.AlignToStandard(directory, standard, Config);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLog.Write(ex);
                errors.Add($"{slot.Name}: {ex.Message}");
            }
        }

        return errors.Count > 0
            ? $"一部のパネルを揃えられませんでした（{string.Join(" / ", errors)}）。"
            : changed > 0
                ? $"いつもの設定に揃えました（{changed} ファイル）。元の内容は同じ場所の .quartet-bak に残しています。"
                : "すでにいつもの設定と同じです。";
    }

    public void SaveApplicationPathSettings()
    {
        foreach (var setting in ApplicationPathSettings)
        {
            var appConfig = Config.Applications.FirstOrDefault(app =>
                string.Equals(app.Id, setting.Id, StringComparison.OrdinalIgnoreCase));
            if (appConfig is null)
            {
                continue;
            }

            appConfig.Command = setting.Command?.Trim() ?? string.Empty;
            if (string.Equals(setting.Id, AppConfig.VsCodeApplicationId, StringComparison.OrdinalIgnoreCase))
            {
                Config.CodeCommand = string.IsNullOrWhiteSpace(appConfig.Command) ? "code" : appConfig.Command;
            }
        }

        Config.SaveToUserConfig();
        ReloadApplicationsFromConfig();
    }

    public void ReloadApplicationsFromConfig()
    {
        Config.Normalize();
        var selectedApplicationId = SelectedWorkspaceApplication?.Id ?? Config.DefaultWorkspaceApplicationId;
        var applicationDetectionService = new ApplicationDetectionService();
        var detectedApplications = applicationDetectionService.Detect(Config);

        Applications.Clear();
        WorkspaceApplications.Clear();
        AuxiliaryApplications.Clear();
        foreach (var application in detectedApplications)
        {
            Applications.Add(application);
            if (application.IsWorkspaceApplication)
            {
                WorkspaceApplications.Add(application);
            }
            else if (application.ShowInAuxiliaryLauncher)
            {
                AuxiliaryApplications.Add(application);
            }
        }

        foreach (var slot in Slots)
        {
            ApplyApplicationMetadata(slot);
        }

        foreach (var storedPanel in StoredPanels)
        {
            ApplyApplicationMetadata(storedPanel);
        }

        ResetApplicationPathSettings();
        SelectWorkspaceApplication(selectedApplicationId);
        OnPropertyChanged(nameof(CanLaunchSelectedWorkspaceApplication));
    }

    public bool IsVsCodeSlot(WindowSlot slot)
    {
        return IsVsCodeApplication(slot.ApplicationId);
    }

    public bool IsVsCodeApplication(string? applicationId)
    {
        return string.Equals(AppConfig.NormalizeApplicationId(applicationId), AppConfig.VsCodeApplicationId, StringComparison.OrdinalIgnoreCase);
    }

    public bool IsAntigravityApplication(string? applicationId)
    {
        return string.Equals(AppConfig.NormalizeApplicationId(applicationId), "antigravity", StringComparison.OrdinalIgnoreCase);
    }

    private bool CanReadWorkspacePathFromApplication(string? applicationId)
    {
        return IsVsCodeApplication(applicationId) || IsAntigravityApplication(applicationId);
    }

    public void ApplyApplicationMetadata(WindowSlot slot)
    {
        var application = FindApplication(slot.ApplicationId);
        slot.ApplicationId = application?.Id ?? Config.DefaultWorkspaceApplicationId;
        slot.ApplicationDisplayName = application?.DisplayName ?? slot.ApplicationId;
        slot.ApplicationShortName = application?.ShortName ?? slot.ApplicationId;
        slot.ApplicationAvailabilityText = application?.StatusText ?? "未検出";
        slot.ApplicationToolTip = application?.ToolTip ?? "アプリケーション定義が見つかりません。";
        slot.IsApplicationAvailable = application?.IsAvailable == true;
        var vsCode = FindApplication(AppConfig.VsCodeApplicationId);
        var antigravity = FindApplication("antigravity");
        slot.IsVsCodeAvailable = vsCode?.IsAvailable == true;
        slot.IsAntigravityAvailable = antigravity?.IsAvailable == true;
        slot.VsCodeApplicationToolTip = vsCode?.ToolTip ?? "VS Code が検出できません。";
        slot.AntigravityApplicationToolTip = antigravity?.ToolTip ?? "Antigravity が検出できません。";

        slot.WorkspaceApplicationOptions.Clear();
        slot.IdeApplicationOptions.Clear();
        slot.CliApplicationOptions.Clear();
        foreach (var workspaceApplication in WorkspaceApplications)
        {
            var option = new SlotApplicationOption(
                slot,
                workspaceApplication,
                string.Equals(workspaceApplication.Id, slot.ApplicationId, StringComparison.OrdinalIgnoreCase));
            slot.WorkspaceApplicationOptions.Add(option);
            if (workspaceApplication.IsWorkspaceIde)
            {
                slot.IdeApplicationOptions.Add(option);
            }
            else if (workspaceApplication.IsWorkspaceCli)
            {
                slot.CliApplicationOptions.Add(option);
            }
        }
    }

    public void ApplyApplicationMetadata(StoredPanelSlot storedPanel)
    {
        var application = FindApplication(storedPanel.ApplicationId);
        storedPanel.ApplicationId = application?.Id ?? Config.DefaultWorkspaceApplicationId;
        storedPanel.ApplicationShortName = application?.ShortName ?? storedPanel.ApplicationId;
    }

    public void SelectStoredPanelPage(StoredPanelPage? page)
    {
        if (page is null || !StoredPanelPages.Contains(page))
        {
            return;
        }

        foreach (var storedPanelPage in StoredPanelPages)
        {
            storedPanelPage.IsSelected = ReferenceEquals(storedPanelPage, page);
        }

        SelectedStoredPanelPage = page;
    }

    public void AssignWindow(WindowSlot slot, WindowInfo window)
    {
        slot.WindowHandle = window.Handle;
        slot.WindowTitle = window.Title;
        slot.CurrentWorkspacePath = string.Empty;
        slot.WindowStatus = SlotWindowStatus.Ready;
        slot.WindowLayerMode = WindowSlot.SlotWindowLayerMode.Topmost;

        var workspacePath = !string.IsNullOrWhiteSpace(slot.SavedWorkspacePath)
            ? slot.SavedWorkspacePath
            : slot.Path;
        if (!string.IsNullOrWhiteSpace(workspacePath))
        {
            slot.Path = workspacePath;
            slot.SavedWorkspacePath = workspacePath;
            slot.SavedWorkspaceConfirmed = true;
        }

        if (ShouldAutoAssignWorkspaceTitle(slot))
        {
            var preferredTitle = !string.IsNullOrWhiteSpace(workspacePath)
                ? GetBaseTitleFromWorkspacePath(workspacePath)
                : $"スロット{slot.Name}";
            slot.PanelTitle = MakeUniquePanelTitle(preferredTitle, slot);
        }

        SavePanelStates();
    }

    public void ClearWindow(WindowSlot slot)
    {
        _workspaceRefreshTimestamps.Remove(slot.Name);
        slot.ClearWindow();
        SavePanelStates();
    }

    public void ClearSlotPanelInfo(WindowSlot slot)
    {
        _workspaceRefreshTimestamps.Remove(slot.Name);
        _suppressPersistence = true;

        try
        {
            slot.ClearAssignedPanel();
            slot.ClearWindow();
            slot.ApplicationId = Config.DefaultWorkspaceApplicationId;
            ApplyApplicationMetadata(slot);
        }
        finally
        {
            _suppressPersistence = false;
        }

        SavePanelStates();
    }

    public void SetFocusedSlot(WindowSlot focusedSlot)
    {
        foreach (var slot in Slots)
        {
            slot.IsFocused = ReferenceEquals(slot, focusedSlot);
        }
    }

    public void ClearFocusedSlot()
    {
        foreach (var slot in Slots)
        {
            slot.IsFocused = false;
        }
    }

    public bool UpdatePreferredLayout(WindowSlot slot, VscodeLayoutPreference preference)
    {
        if (!preference.HasAnyValue || Equals(slot.PreferredLayout, preference))
        {
            return false;
        }

        slot.PreferredLayout = preference;
        SavePanelStates();
        return true;
    }

    public void CaptureWorkspacePaths()
    {
        foreach (var slot in Slots)
        {
            CaptureWorkspacePath(slot);
        }

        SavePanelStates();
    }

    public void CaptureWorkspacePath(WindowSlot slot)
    {
        if (slot.WindowHandle == IntPtr.Zero)
        {
            return;
        }

        var workspacePath = !string.IsNullOrWhiteSpace(slot.CurrentWorkspacePath)
            ? slot.CurrentWorkspacePath
            : CanReadWorkspacePathFromApplication(slot.ApplicationId)
                ? VscodeWorkspaceState.TryReadCurrentWorkspacePath(slot, Config)
                : null;
        _workspaceRefreshTimestamps[slot.Name] = DateTimeOffset.UtcNow;
        if (!string.IsNullOrWhiteSpace(workspacePath))
        {
            ClearStoredReturnTargetIfWorkspaceChanged(slot, workspacePath);
            slot.CurrentWorkspacePath = workspacePath;
            slot.Path = workspacePath;
            slot.SavedWorkspacePath = workspacePath;
            slot.SavedWorkspaceConfirmed = true;

            if (ShouldAutoAssignWorkspaceTitle(slot))
            {
                slot.PanelTitle = MakeUniquePanelTitle(GetBaseTitleFromWorkspacePath(workspacePath), slot);
            }

            return;
        }

        if (CanReadWorkspacePathFromApplication(slot.ApplicationId))
        {
            slot.CurrentWorkspacePath = string.Empty;
        }
    }

    public void LoadSavedSettings()
    {
        LoadSavedPanelStates();
    }

    public void SaveCurrentSettings()
    {
        CaptureWorkspacePaths();
    }

    public WindowSlot? FindSlot(string slotName)
    {
        return Slots.FirstOrDefault(slot => string.Equals(slot.Name, slotName, StringComparison.OrdinalIgnoreCase));
    }

    public bool TryStoreSlotInBack(WindowSlot slot, out StoredPanelSlot? storedPanel)
    {
        storedPanel = null;
        var snapshot = CreateSnapshot(slot);
        if (!snapshot.HasContent)
        {
            return false;
        }

        // 元の場所・元の区切り領域の記憶があれば、まず元の位置→同じ領域の空きへ戻す。
        // 記憶がない場合や元の領域に空きが無い場合は、全体の先頭から予約されていない空きへ入れる。
        // 他の表スロットの予約席（元の席）は、予約されていない空きが 1 つも無いときしか使わない。
        storedPanel = FindStoredSlotForReturn(
            slot.ReturnStoredIndex,
            slot.ReturnSectionHeader,
            slot.ReturnSectionStartPageIndex,
            slot.Name);
        if (storedPanel is null)
        {
            return false;
        }

        _suppressPersistence = true;
        try
        {
            ReleaseReservationOwnerCore(storedPanel, excludedSlot: slot);
            storedPanel.LoadFrom(snapshot.PanelTitle, snapshot.WorkspacePath, snapshot.ApplicationId);
            ApplyApplicationMetadata(storedPanel);
            slot.ClearAssignedPanel();
            slot.ClearWindow();
        }
        finally
        {
            _suppressPersistence = false;
        }

        SavePanelStates();
        return true;
    }

    public bool TryShowStoredPanel(StoredPanelSlot storedPanel, WindowSlot targetSlot, out bool swappedVisiblePanel)
    {
        return TryShowStoredPanel(storedPanel, targetSlot, out swappedVisiblePanel, out _);
    }

    public bool TryShowStoredPanel(
        StoredPanelSlot storedPanel,
        WindowSlot targetSlot,
        out bool swappedVisiblePanel,
        out StoredPanelSlot? returnedStoredPanel)
    {
        swappedVisiblePanel = false;
        returnedStoredPanel = null;

        var storedSnapshot = CreateSnapshot(storedPanel);
        if (!storedSnapshot.HasContent)
        {
            return false;
        }

        var incomingIndex = storedPanel.Index;
        var incomingSection = GetStoredSectionForSlot(storedPanel);

        var visibleSnapshot = CreateSnapshot(targetSlot);
        var outgoingIndex = targetSlot.ReturnStoredIndex;
        var outgoingHeader = targetSlot.ReturnSectionHeader;
        var outgoingStartPage = targetSlot.ReturnSectionStartPageIndex;

        _suppressPersistence = true;
        try
        {
            storedPanel.Clear();
            storedPanel.ClearReservation();
            ApplyApplicationMetadata(storedPanel);

            var incomingSeatKept = true;
            if (visibleSnapshot.HasContent)
            {
                // 取り出した控えの席は、これから表示するプロジェクトの元の席（予約席）として空けておく。
                // 押し出されるプロジェクトは自分の元の席・元の領域へ戻し、記憶が無ければ予約されていない別の空きへ入れる。
                // 単純な入れ替えで取り出した席を奪うのは、控え一覧にほかの空きが 1 つも無いときだけにする。
                returnedStoredPanel = FindStoredSlotForReturn(
                        outgoingIndex,
                        outgoingHeader,
                        outgoingStartPage,
                        targetSlot.Name,
                        keepFree: storedPanel)
                    ?? storedPanel;
                incomingSeatKept = !ReferenceEquals(returnedStoredPanel, storedPanel);
                ReleaseReservationOwnerCore(returnedStoredPanel, excludedSlot: targetSlot);
                returnedStoredPanel.LoadFrom(visibleSnapshot.PanelTitle, visibleSnapshot.WorkspacePath, visibleSnapshot.ApplicationId);
                ApplyApplicationMetadata(returnedStoredPanel);
                swappedVisiblePanel = true;
            }

            targetSlot.ClearWindow();
            targetSlot.ApplyAssignedPanel(storedSnapshot.PanelTitle, storedSnapshot.WorkspacePath, storedSnapshot.ApplicationId);
            // 元の席を入れ替えで明け渡した場合は、埋まった席を指し続けないよう番号は覚えず、領域（カテゴリー）だけ覚える。
            targetSlot.SetStoredReturnTarget(
                incomingSeatKept ? incomingIndex : null,
                incomingSection.Header,
                incomingSection.StartPageIndex);
            // 取り出した席の持ち主はこのスロットだけにする（古い記憶が残る別スロットと二重に予約しない）。
            ReleaseReservationOwnerCore(storedPanel, excludedSlot: targetSlot);
            ApplyApplicationMetadata(targetSlot);
            if (ShouldAutoAssignWorkspaceTitle(targetSlot))
            {
                var preferredTitle = !string.IsNullOrWhiteSpace(storedSnapshot.PanelTitle)
                    ? storedSnapshot.PanelTitle
                    : !string.IsNullOrWhiteSpace(storedSnapshot.WorkspacePath)
                        ? GetBaseTitleFromWorkspacePath(storedSnapshot.WorkspacePath)
                        : $"スロット{targetSlot.Name}";

                targetSlot.PanelTitle = MakeUniquePanelTitle(preferredTitle, targetSlot);
            }
        }
        finally
        {
            _suppressPersistence = false;
        }

        SavePanelStates();
        return true;
    }

    /// <summary>指定した控えスロットが現在属している区切り領域（セクション）を返す。</summary>
    public StoredSectionRange GetStoredSectionForSlot(StoredPanelSlot storedPanel)
    {
        var pageIndex = ((Math.Clamp(storedPanel.Index, 1, StoredPanels.Count) - 1) / StoredPanelsPerPage) + 1;
        return GetStoredSectionForPageIndex(pageIndex);
    }

    /// <summary>指定した行番号（1〜10）が現在属している区切り領域（セクション）を返す。</summary>
    public StoredSectionRange GetStoredSectionForPageIndex(int pageIndex1Based)
    {
        var rowIndex = Math.Clamp(pageIndex1Based - 1, 0, StoredPanelPages.Count - 1);
        var startRow = rowIndex;
        while (startRow > 0 && !StoredPanelPages[startRow].HasDivider)
        {
            startRow--;
        }

        var endRow = rowIndex;
        while (endRow + 1 < StoredPanelPages.Count && !StoredPanelPages[endRow + 1].HasDivider)
        {
            endRow++;
        }

        var header = StoredPanelPages[startRow].HasDivider
            ? StoredPanelPages[startRow].CustomHeader
            : string.Empty;
        return new StoredSectionRange(startRow + 1, endRow + 1, header);
    }

    /// <summary>現在の区切り線設定にもとづき、全領域（セクション）を上から順に列挙する。</summary>
    public IReadOnlyList<StoredSectionRange> GetAllStoredSections()
    {
        var sections = new List<StoredSectionRange>();
        var row = 0;
        while (row < StoredPanelPages.Count)
        {
            var section = GetStoredSectionForPageIndex(row + 1);
            sections.Add(section);
            row = section.EndPageIndex;
        }

        return sections;
    }

    /// <summary>控えスロットの戻り先表示文言（区切り名があれば「仕事」の 6 番、無ければ 6 番）を組み立てる。</summary>
    public string FormatStoredDestinationLabel(StoredPanelSlot storedPanel)
    {
        var section = GetStoredSectionForSlot(storedPanel);
        return !string.IsNullOrEmpty(section.Header)
            ? $"「{section.Header}」の {storedPanel.Label} 番"
            : $"{storedPanel.Label} 番";
    }

    /// <summary>表スロットの戻り先（元の位置）に合わせて、控え一覧の空きスロットの予約表示を同期する。</summary>
    public void RefreshStoredSlotReservations()
    {
        var ownerByStoredIndex = new Dictionary<int, WindowSlot>();
        foreach (var slot in Slots)
        {
            if (slot.HasPanelContent
                && slot.ReturnStoredIndex is { } storedIndex
                && storedIndex >= 1
                && storedIndex <= StoredPanels.Count)
            {
                ownerByStoredIndex.TryAdd(storedIndex, slot);
            }
        }

        foreach (var storedPanel in StoredPanels)
        {
            if (!storedPanel.HasContent
                && ownerByStoredIndex.TryGetValue(storedPanel.Index, out var owner))
            {
                storedPanel.SetReservation(owner.Name, owner.DisplayTitle);
            }
            else
            {
                storedPanel.ClearReservation();
            }
        }
    }

    /// <summary>指定した控えスロットを元の位置として予約している表スロットを返す。無ければ null。</summary>
    public WindowSlot? FindReservingSlot(StoredPanelSlot storedPanel)
    {
        if (storedPanel.HasContent)
        {
            return null;
        }

        return Slots.FirstOrDefault(slot =>
            slot.HasPanelContent && slot.ReturnStoredIndex == storedPanel.Index);
    }

    /// <summary>
    /// 指定した控えスロットに紐づく予約（元の位置指定）だけを解除する。
    /// カテゴリー（ReturnSectionHeader / ReturnSectionStartPageIndex）の記憶は維持するため、
    /// 表スロットを控えに戻したときは同じカテゴリー内の空きへ戻れる。
    /// </summary>
    public bool ReleaseStoredSlotReservation(StoredPanelSlot storedPanel)
    {
        var owner = FindReservingSlot(storedPanel);
        if (owner is null)
        {
            return false;
        }

        _suppressPersistence = true;
        try
        {
            owner.ReturnStoredIndex = null;
        }
        finally
        {
            _suppressPersistence = false;
        }

        SavePanelStates();
        return true;
    }

    private void ReleaseReservationOwnerCore(StoredPanelSlot storedPanel, WindowSlot? excludedSlot = null)
    {
        foreach (var slot in Slots)
        {
            if (ReferenceEquals(slot, excludedSlot))
            {
                continue;
            }

            if (slot.ReturnStoredIndex == storedPanel.Index)
            {
                // 元の個別位置の予約だけを解き、カテゴリー記憶（ReturnSectionHeader / ReturnSectionStartPageIndex）は維持する。
                slot.ReturnStoredIndex = null;
            }
        }
    }

    /// <summary>
    /// 空きの控えが、戻ろうとしているスロット以外の表スロットの元の席（予約席）か。
    /// 画面表示用の IsReserved ではなく、表スロット側の戻り先記憶から直接判定する（表示の更新待ちに左右されない）。
    /// returningSlotName が null なら、どの表スロットの予約でも予約席とみなす。
    /// </summary>
    private bool IsReservedByAnotherSlot(StoredPanelSlot storedPanel, string? returningSlotName)
    {
        if (storedPanel.HasContent)
        {
            return false;
        }

        return Slots.Any(slot =>
            slot.HasPanelContent
            && slot.ReturnStoredIndex == storedPanel.Index
            && !string.Equals(slot.Name, returningSlotName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 控えへ戻すプロジェクトの置き場所を決める。他の表スロットの予約席（元の席）はできる限り使わない。
    /// 1. 元の区切り領域の中の、予約されていない空き（元の席 → 元の行 → 領域の先頭から）
    /// 2. 控え一覧全体の先頭から、予約されていない空き
    /// 3. 予約されていない空きが 1 つも無いときだけ、元の領域 → 全体の順に予約席も含めた空き
    /// keepFree の控え（入れ替えで今まさに取り出した席）は、どの段階でも選ばない。
    /// </summary>
    private StoredPanelSlot? FindStoredSlotForReturn(
        int? preferredStoredIndex,
        string? sectionHeader,
        int? sectionStartPageIndex,
        string? returningSlotName,
        StoredPanelSlot? keepFree = null)
    {
        bool IsEmptySeat(StoredPanelSlot candidate) =>
            !candidate.HasContent && !ReferenceEquals(candidate, keepFree);
        bool IsUnreservedSeat(StoredPanelSlot candidate) =>
            IsEmptySeat(candidate) && !IsReservedByAnotherSlot(candidate, returningSlotName);

        var section = ResolveTargetSection(preferredStoredIndex, sectionHeader, sectionStartPageIndex);
        if (section is { } homeSection
            && FindSeatInSection(homeSection, preferredStoredIndex, IsUnreservedSeat) is { } unreservedInSection)
        {
            return unreservedInSection;
        }

        if (StoredPanels.FirstOrDefault(IsUnreservedSeat) is { } unreservedAnywhere)
        {
            return unreservedAnywhere;
        }

        if (section is { } fallbackSection
            && FindSeatInSection(fallbackSection, preferredStoredIndex, IsEmptySeat) is { } reservedInSection)
        {
            return reservedInSection;
        }

        return StoredPanels.FirstOrDefault(IsEmptySeat);
    }

    private StoredSectionRange? ResolveTargetSection(
        int? preferredStoredIndex,
        string? sectionHeader,
        int? sectionStartPageIndex)
    {
        var normalizedHeader = (sectionHeader ?? string.Empty).Trim();
        var preferredPage = preferredStoredIndex is >= 1 and <= StoredPanelsPerPage * StoredPanelPageCount
            ? ((preferredStoredIndex.Value - 1) / StoredPanelsPerPage) + 1
            : sectionStartPageIndex is >= 1 and <= StoredPanelPageCount
                ? sectionStartPageIndex.Value
                : (int?)null;

        // 1. 区切り線に名前が付いていた場合は、同じ名前の領域を最優先で探す（区切り線の行移動にも追従）。
        if (!string.IsNullOrEmpty(normalizedHeader))
        {
            var matchedSections = GetAllStoredSections()
                .Where(section => string.Equals(section.Header, normalizedHeader, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (matchedSections.Count == 1)
            {
                return matchedSections[0];
            }

            if (matchedSections.Count > 1)
            {
                if (preferredPage is { } page)
                {
                    var containing = matchedSections.FirstOrDefault(section =>
                        page >= section.StartPageIndex && page <= section.EndPageIndex);
                    if (containing.StartPageIndex > 0)
                    {
                        return containing;
                    }

                    return matchedSections
                        .OrderBy(section => Math.Abs(section.StartPageIndex - page))
                        .First();
                }

                return matchedSections[0];
            }
        }

        // 2. 名前で見つからない場合（名前なし区切り線・名前変更後・区切り線削除後）は、元の番号や先頭行が属する現在の領域を使う。
        if (preferredStoredIndex is >= 1 and <= StoredPanelsPerPage * StoredPanelPageCount)
        {
            var pageIndex = ((preferredStoredIndex.Value - 1) / StoredPanelsPerPage) + 1;
            return GetStoredSectionForPageIndex(pageIndex);
        }

        if (sectionStartPageIndex is >= 1 and <= StoredPanelPageCount)
        {
            return GetStoredSectionForPageIndex(sectionStartPageIndex.Value);
        }

        return null;
    }

    /// <summary>区切り領域の中から、元の席 → 元の行 → 領域の先頭からの順で条件に合う控えを探す。</summary>
    private StoredPanelSlot? FindSeatInSection(
        StoredSectionRange section,
        int? preferredStoredIndex,
        Func<StoredPanelSlot, bool> isCandidate)
    {
        if (preferredStoredIndex is >= 1 and <= StoredPanelsPerPage * StoredPanelPageCount)
        {
            var preferredPageIndex = ((preferredStoredIndex.Value - 1) / StoredPanelsPerPage) + 1;
            if (preferredPageIndex >= section.StartPageIndex && preferredPageIndex <= section.EndPageIndex)
            {
                var preferredSlot = StoredPanels[preferredStoredIndex.Value - 1];
                if (isCandidate(preferredSlot))
                {
                    return preferredSlot;
                }

                if (StoredPanelPages[preferredPageIndex - 1].Slots.FirstOrDefault(isCandidate) is { } sameRow)
                {
                    return sameRow;
                }
            }
        }

        for (var pageIndex = section.StartPageIndex; pageIndex <= section.EndPageIndex; pageIndex++)
        {
            if (StoredPanelPages[pageIndex - 1].Slots.FirstOrDefault(isCandidate) is { } candidate)
            {
                return candidate;
            }
        }

        return null;
    }

    private static void ClearStoredReturnTargetIfWorkspaceChanged(WindowSlot slot, string newWorkspacePath)
    {
        if (!slot.HasStoredReturnTarget || string.IsNullOrWhiteSpace(newWorkspacePath))
        {
            return;
        }

        var previousPath = GetBestWorkspacePath(slot);
        if (string.IsNullOrWhiteSpace(previousPath))
        {
            return;
        }

        if (!string.Equals(
                GetComparableWorkspacePath(previousPath),
                GetComparableWorkspacePath(newWorkspacePath),
                StringComparison.OrdinalIgnoreCase))
        {
            slot.ClearStoredReturnTarget();
        }
    }

    public bool RegisterStoredPanelWorkspace(StoredPanelSlot storedPanel, string workspacePath)
    {
        if (string.IsNullOrWhiteSpace(workspacePath))
        {
            return false;
        }

        _suppressPersistence = true;
        try
        {
            ReleaseReservationOwnerCore(storedPanel);
            storedPanel.LoadFrom(string.Empty, workspacePath, Config.DefaultWorkspaceApplicationId);
            if (!storedPanel.HasContent)
            {
                storedPanel.Clear();
                return false;
            }

            storedPanel.PanelTitle = MakeUniquePanelTitle(
                GetBaseTitleFromWorkspacePath(storedPanel.WorkspacePath),
                storedPanel);
            ApplyApplicationMetadata(storedPanel);
        }
        finally
        {
            _suppressPersistence = false;
        }

        SavePanelStates();
        return true;
    }

    /// <summary>
    /// 登録済みの控えのフォルダだけを差し替える。利用者が付けた名前と選択アプリは残し、
    /// 旧フォルダ名から自動で付いた名前（重複時の連番付きを含む）だけを新しいフォルダ名にする。
    /// </summary>
    public bool ChangeStoredPanelWorkspace(StoredPanelSlot storedPanel, string workspacePath)
    {
        if (string.IsNullOrWhiteSpace(workspacePath) || !storedPanel.HasContent)
        {
            return false;
        }

        var previousPath = storedPanel.WorkspacePath;
        var hadAutoTitle = string.IsNullOrWhiteSpace(storedPanel.PanelTitle)
            || (!string.IsNullOrWhiteSpace(previousPath)
                && IsCopyTitleOf(storedPanel.PanelTitle, GetBaseTitleFromWorkspacePath(previousPath)));

        _suppressPersistence = true;
        try
        {
            storedPanel.WorkspacePath = workspacePath;
            if (string.IsNullOrWhiteSpace(storedPanel.WorkspacePath))
            {
                storedPanel.WorkspacePath = previousPath;
                return false;
            }

            if (hadAutoTitle)
            {
                storedPanel.PanelTitle = MakeUniquePanelTitle(
                    GetBaseTitleFromWorkspacePath(storedPanel.WorkspacePath),
                    storedPanel);
            }
        }
        finally
        {
            _suppressPersistence = false;
        }

        SavePanelStates();
        return true;
    }

    public void ClearStoredPanel(StoredPanelSlot storedPanel)
    {
        _suppressPersistence = true;

        try
        {
            storedPanel.Clear();
            ApplyApplicationMetadata(storedPanel);
        }
        finally
        {
            _suppressPersistence = false;
        }

        SavePanelStates();
    }

    public PanelStateRepairResult RepairPanelState()
    {
        var visiblePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var storedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var normalizedVisible = 0;
        var normalizedStored = 0;
        var clearedIncomplete = 0;
        var clearedDuplicates = 0;

        _suppressPersistence = true;
        try
        {
            foreach (var slot in Slots)
            {
                var workspacePath = GetBestWorkspacePath(slot);
                if (string.IsNullOrWhiteSpace(workspacePath))
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(slot.Path))
                {
                    slot.Path = workspacePath;
                    normalizedVisible++;
                }

                if (string.IsNullOrWhiteSpace(slot.SavedWorkspacePath))
                {
                    slot.SavedWorkspacePath = workspacePath;
                    normalizedVisible++;
                }

                if (!slot.SavedWorkspaceConfirmed)
                {
                    slot.SavedWorkspaceConfirmed = true;
                    normalizedVisible++;
                }

                var comparablePath = GetComparableWorkspacePath(workspacePath);
                if (!string.IsNullOrWhiteSpace(comparablePath))
                {
                    visiblePaths.Add(comparablePath);
                }
            }

            foreach (var storedPanel in StoredPanels)
            {
                if (!storedPanel.HasContent)
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(storedPanel.WorkspacePath))
                {
                    storedPanel.Clear();
                    ApplyApplicationMetadata(storedPanel);
                    clearedIncomplete++;
                    continue;
                }

                var comparablePath = GetComparableWorkspacePath(storedPanel.WorkspacePath);
                if (!string.IsNullOrWhiteSpace(comparablePath)
                    && (visiblePaths.Contains(comparablePath) || !storedPaths.Add(comparablePath)))
                {
                    storedPanel.Clear();
                    ApplyApplicationMetadata(storedPanel);
                    clearedDuplicates++;
                    continue;
                }

                if (string.IsNullOrWhiteSpace(storedPanel.PanelTitle))
                {
                    storedPanel.PanelTitle = GetBaseTitleFromWorkspacePath(storedPanel.WorkspacePath);
                    normalizedStored++;
                }
            }
        }
        finally
        {
            _suppressPersistence = false;
        }

        SavePanelStates();

        return new PanelStateRepairResult(
            normalizedVisible,
            normalizedStored,
            clearedIncomplete,
            clearedDuplicates);
    }

    public void SwapStoredPanels(StoredPanelSlot source, StoredPanelSlot target)
    {
        if (ReferenceEquals(source, target))
        {
            return;
        }

        _suppressPersistence = true;

        try
        {
            SwapStoredPanelContentsCore(source, target);
        }
        finally
        {
            _suppressPersistence = false;
        }

        SavePanelStates();
    }

    private void SwapStoredPanelContentsCore(StoredPanelSlot source, StoredPanelSlot target)
    {
        (source.PanelTitle, target.PanelTitle) = (target.PanelTitle, source.PanelTitle);
        (source.WorkspacePath, target.WorkspacePath) = (target.WorkspacePath, source.WorkspacePath);
        (source.ApplicationId, target.ApplicationId) = (target.ApplicationId, source.ApplicationId);
        ApplyApplicationMetadata(source);
        ApplyApplicationMetadata(target);
    }

    public bool MoveStoredPanelContents(StoredPanelSlot source, StoredPanelSlot target)
    {
        return MovePanelContents(StoredPanels, source, target, SwapStoredPanelContentsCore);
    }

    public bool MoveSlotContents(WindowSlot source, WindowSlot target)
    {
        return MovePanelContents(Slots, source, target, SwapSlotContentsCore);
    }

    // 位置の番号とコレクションは固定し、内容を隣接交換して挿入先まで移す。
    // 移動途中の不完全な並びは永続化せず、完成した並びを一度だけ保存する。
    private bool MovePanelContents<T>(IList<T> panels, T source, T target, Action<T, T> swap)
    {
        var sourceIndex = panels.IndexOf(source);
        var targetIndex = panels.IndexOf(target);
        if (sourceIndex < 0 || targetIndex < 0 || sourceIndex == targetIndex)
        {
            return false;
        }

        var previousSuppression = _suppressPersistence;
        _suppressPersistence = true;
        try
        {
            var step = sourceIndex < targetIndex ? 1 : -1;
            for (var index = sourceIndex; index != targetIndex; index += step)
            {
                swap(panels[index], panels[index + step]);
            }
        }
        finally
        {
            _suppressPersistence = previousSuppression;
        }

        SavePanelStates();
        return true;
    }

    /// <summary>
    /// 控え（全ページ通し）の空き隙間を前詰めする。9と11の間の10が空きなら11を10へ、
    /// ページをまたいで控え2の8が空きで控え3の9に内容があれば8へ、という具合に歯抜けを解消する。
    /// </summary>
    /// <returns>前へ移動した控えの件数。0なら歯抜けが無く何も変わっていない。</returns>
    public int CompactStoredPanels()
    {
        var contents = StoredPanels
            .Where(slot => slot.HasContent)
            .Select(slot => (slot.PanelTitle, slot.WorkspacePath, slot.ApplicationId))
            .ToList();

        // 既に前詰め済みなら（先頭から contents.Count 個がすべて中身あり）何もしない。
        var alreadyCompact = StoredPanels
            .Take(contents.Count)
            .All(slot => slot.HasContent);
        if (alreadyCompact)
        {
            return 0;
        }

        var movedCount = 0;
        _suppressPersistence = true;

        try
        {
            for (var i = 0; i < StoredPanels.Count; i++)
            {
                var slot = StoredPanels[i];
                var hadContent = slot.HasContent;

                if (i < contents.Count)
                {
                    var (title, path, applicationId) = contents[i];
                    slot.LoadFrom(title, path, applicationId);
                }
                else if (hadContent)
                {
                    slot.Clear();
                }

                ApplyApplicationMetadata(slot);

                if (!hadContent && slot.HasContent)
                {
                    movedCount++;
                }
            }
        }
        finally
        {
            _suppressPersistence = false;
        }

        SavePanelStates();
        return movedCount;
    }

    public bool TryMoveStoredPanelToPage(
        StoredPanelSlot source,
        StoredPanelPage targetPage,
        out StoredPanelSlot? targetSlot,
        out bool swapped)
    {
        targetSlot = null;
        swapped = false;

        if (!source.HasContent || targetPage.Slots.Contains(source))
        {
            return false;
        }

        // 指定行および同じ区切り領域の後続行から、まず予約されていない純粋な空きを優先して探す。
        var section = GetStoredSectionForPageIndex(targetPage.Index);
        targetSlot = targetPage.Slots.FirstOrDefault(slot => !slot.HasContent && !IsReservedByAnotherSlot(slot, null));
        if (targetSlot is null)
        {
            for (var pageIndex = targetPage.Index + 1; pageIndex <= section.EndPageIndex; pageIndex++)
            {
                var candidate = StoredPanelPages[pageIndex - 1].Slots
                    .FirstOrDefault(slot => !slot.HasContent && !IsReservedByAnotherSlot(slot, null) && !ReferenceEquals(slot, source));
                if (candidate is not null)
                {
                    targetSlot = candidate;
                    break;
                }
            }
        }

        // 純粋な空きが無ければ予約席も含めて空きを探し、完全に満杯のときだけ先頭と入れ替える。
        targetSlot ??= targetPage.Slots.FirstOrDefault(slot => !slot.HasContent);
        if (targetSlot is null)
        {
            for (var pageIndex = targetPage.Index + 1; pageIndex <= section.EndPageIndex; pageIndex++)
            {
                var candidate = StoredPanelPages[pageIndex - 1].Slots
                    .FirstOrDefault(slot => !slot.HasContent && !ReferenceEquals(slot, source));
                if (candidate is not null)
                {
                    targetSlot = candidate;
                    break;
                }
            }
        }

        targetSlot ??= targetPage.Slots.FirstOrDefault();
        if (targetSlot is null || ReferenceEquals(source, targetSlot))
        {
            return false;
        }

        swapped = targetSlot.HasContent;
        _suppressPersistence = true;
        try
        {
            if (!swapped)
            {
                ReleaseReservationOwnerCore(targetSlot);
            }

            SwapStoredPanelContentsCore(source, targetSlot);
        }
        finally
        {
            _suppressPersistence = false;
        }

        SavePanelStates();
        return true;
    }

    /// <summary>
    /// 控え一覧でのドラッグ移動。移動先に内容があれば入れ替え、移動先が空きならその位置へ移して
    /// 移動元を空きのまま残す。他の控えの配置位置は一切動かさない。
    /// </summary>
    public bool TryMoveStoredPanelInOverview(StoredPanelSlot source, StoredPanelSlot target, out bool swapped)
    {
        swapped = false;
        if (ReferenceEquals(source, target)
            || !source.HasContent
            || !StoredPanels.Contains(source)
            || !StoredPanels.Contains(target))
        {
            return false;
        }

        swapped = target.HasContent;
        _suppressPersistence = true;
        try
        {
            if (!swapped)
            {
                ReleaseReservationOwnerCore(target);
            }

            SwapStoredPanelContentsCore(source, target);
        }
        finally
        {
            _suppressPersistence = false;
        }

        SavePanelStates();
        return true;
    }

    public void SwapSlotContents(WindowSlot source, WindowSlot target)
    {
        if (ReferenceEquals(source, target))
        {
            return;
        }

        _suppressPersistence = true;

        try
        {
            SwapSlotContentsCore(source, target);
        }
        finally
        {
            _suppressPersistence = false;
        }

        SavePanelStates();
    }

    // 入れ替え中は IsFocused もウィンドウと一緒に移るだけで、利用者がフォーカスを切り替えたわけではない。
    public bool IsSwappingSlotContents { get; private set; }

    private void SwapSlotContentsCore(WindowSlot source, WindowSlot target)
    {
        IsSwappingSlotContents = true;
        try
        {
            SwapSlotContentsCoreUnguarded(source, target);
        }
        finally
        {
            IsSwappingSlotContents = false;
        }
    }

    private void SwapSlotContentsCoreUnguarded(WindowSlot source, WindowSlot target)
    {
        (source.PanelTitle, target.PanelTitle) = (target.PanelTitle, source.PanelTitle);
        (source.Path, target.Path) = (target.Path, source.Path);
        (source.ApplicationId, target.ApplicationId) = (target.ApplicationId, source.ApplicationId);
        (source.SavedWorkspacePath, target.SavedWorkspacePath) = (target.SavedWorkspacePath, source.SavedWorkspacePath);
        (source.SavedWorkspaceConfirmed, target.SavedWorkspaceConfirmed) = (target.SavedWorkspaceConfirmed, source.SavedWorkspaceConfirmed);
        (source.CurrentWorkspacePath, target.CurrentWorkspacePath) = (target.CurrentWorkspacePath, source.CurrentWorkspacePath);
        (source.RuntimeSlotName, target.RuntimeSlotName) = (target.RuntimeSlotName, source.RuntimeSlotName);
        (source.WindowHandle, target.WindowHandle) = (target.WindowHandle, source.WindowHandle);
        (source.WindowTitle, target.WindowTitle) = (target.WindowTitle, source.WindowTitle);
        (source.WindowStatus, target.WindowStatus) = (target.WindowStatus, source.WindowStatus);
        (source.IsFocused, target.IsFocused) = (target.IsFocused, source.IsFocused);
        // ディスプレイ割当はワークスペース側に付いて行く。これにより入替はカード上の象限だけを
        // 交換し、各ワークスペースは元のディスプレイ（とフォーカス/4 面の見え方）を維持する。
        (source.MonitorOverride, target.MonitorOverride) = (target.MonitorOverride, source.MonitorOverride);
        (source.WindowLayerMode, target.WindowLayerMode) = (target.WindowLayerMode, source.WindowLayerMode);
        (source.IsHidden, target.IsHidden) = (target.IsHidden, source.IsHidden);
        (source.PreferredLayout, target.PreferredLayout) = (target.PreferredLayout, source.PreferredLayout);
        (source.ReturnStoredIndex, target.ReturnStoredIndex) = (target.ReturnStoredIndex, source.ReturnStoredIndex);
        (source.ReturnSectionHeader, target.ReturnSectionHeader) = (target.ReturnSectionHeader, source.ReturnSectionHeader);
        (source.ReturnSectionStartPageIndex, target.ReturnSectionStartPageIndex) = (target.ReturnSectionStartPageIndex, source.ReturnSectionStartPageIndex);
        WindowSlot.SwapAiActivity(source, target);
        ApplyApplicationMetadata(source);
        ApplyApplicationMetadata(target);

        SwapDictEntry(_workspaceRefreshTimestamps, source.Name, target.Name);
    }

    public async Task RefreshWindowStatusesAsync(
        WindowEnumerator windowEnumerator,
        CancellationToken cancellationToken)
    {
        var refreshStartedAt = DateTimeOffset.UtcNow;
        var requests = Slots
            .Select(slot =>
            {
                var application = FindApplication(slot.ApplicationId);
                return new WindowSlotStatusSnapshot(
                    slot.Name,
                    slot.RuntimeSlotName,
                    slot.ApplicationId,
                    application?.ProcessNames ?? [],
                    slot.WindowHandle,
                    slot.WindowTitle,
                    slot.CurrentWorkspacePath,
                    _workspaceRefreshTimestamps.TryGetValue(slot.Name, out var refreshedAt) ? refreshedAt : null);
            })
            .ToList();

        var stopwatch = Stopwatch.StartNew();
        var results = await Task.Run(
            () => RefreshWindowStatusesInBackground(windowEnumerator, requests, refreshStartedAt, cancellationToken),
            cancellationToken);
        stopwatch.Stop();

        ApplyWindowStatusRefreshResults(results);
        if (stopwatch.ElapsedMilliseconds >= 250 && ShouldLogSlowRefresh(refreshStartedAt))
        {
            DiagnosticLog.Write($"Status refresh took {stopwatch.ElapsedMilliseconds}ms for {results.Count} slots.");
        }
    }

    private IReadOnlyList<WindowSlotStatusRefreshResult> RefreshWindowStatusesInBackground(
        WindowEnumerator windowEnumerator,
        IReadOnlyList<WindowSlotStatusSnapshot> requests,
        DateTimeOffset refreshStartedAt,
        CancellationToken cancellationToken)
    {
        var results = new WindowSlotStatusRefreshResult[requests.Count];
        var options = new ParallelOptions
        {
            CancellationToken = cancellationToken,
            MaxDegreeOfParallelism = Math.Min(2, Math.Max(1, requests.Count))
        };

        Parallel.For(0, requests.Count, options, index =>
        {
            options.CancellationToken.ThrowIfCancellationRequested();
            results[index] = RefreshWindowStatusInBackground(
                windowEnumerator,
                requests[index],
                refreshStartedAt,
                options.CancellationToken);
        });

        return results;
    }

    private WindowSlotStatusRefreshResult RefreshWindowStatusInBackground(
        WindowEnumerator windowEnumerator,
        WindowSlotStatusSnapshot request,
        DateTimeOffset refreshStartedAt,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            if (request.WindowHandle == IntPtr.Zero)
            {
                return new WindowSlotStatusRefreshResult(
                    request.Name,
                    request.WindowHandle,
                    WindowSlotRefreshState.NoWindow,
                    null,
                    null,
                    null,
                    stopwatch.ElapsedMilliseconds);
            }

            var window = windowEnumerator.TryGetWindow(request.WindowHandle, request.ProcessNames);
            if (window is null)
            {
                return new WindowSlotStatusRefreshResult(
                    request.Name,
                    request.WindowHandle,
                    WindowSlotRefreshState.Missing,
                    null,
                    null,
                    null,
                    stopwatch.ElapsedMilliseconds);
            }

            var snapshot = request with { WindowTitle = window.Title };
            string? workspacePath = null;
            DateTimeOffset? workspaceRefreshedAt = null;
            if (CanReadWorkspacePathFromApplication(request.ApplicationId)
                && ShouldRefreshWorkspacePath(snapshot, !string.Equals(request.WindowTitle, window.Title, StringComparison.Ordinal)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                workspacePath = VscodeWorkspaceState.TryReadCurrentWorkspacePath(
                    snapshot.ApplicationId,
                    snapshot.RuntimeSlotName,
                    window.Title,
                    Config);
                workspaceRefreshedAt = refreshStartedAt;
            }

            return new WindowSlotStatusRefreshResult(
                request.Name,
                request.WindowHandle,
                WindowSlotRefreshState.Ready,
                window,
                workspacePath,
                workspaceRefreshedAt,
                stopwatch.ElapsedMilliseconds);
        }
        finally
        {
            stopwatch.Stop();
            if (stopwatch.ElapsedMilliseconds >= 150 && ShouldLogSlowSlotProbe(request.Name, DateTimeOffset.UtcNow))
            {
                DiagnosticLog.Write($"Slot {request.Name} status probe took {stopwatch.ElapsedMilliseconds}ms.");
            }
        }
    }

    private bool ShouldLogSlowRefresh(DateTimeOffset now)
    {
        if (now - _lastSlowRefreshLogAt < SlowRefreshLogInterval)
        {
            return false;
        }

        _lastSlowRefreshLogAt = now;
        return true;
    }

    private bool ShouldLogSlowSlotProbe(string slotName, DateTimeOffset now)
    {
        var updated = _lastSlowSlotProbeLogAtBySlot.AddOrUpdate(
            slotName,
            now,
            (_, previous) => now - previous >= SlowSlotProbeLogInterval ? now : previous);

        return updated == now;
    }

    private void ApplyWindowStatusRefreshResults(IReadOnlyList<WindowSlotStatusRefreshResult> results)
    {
        foreach (var result in results)
        {
            var slot = FindSlot(result.SlotName);
            if (slot is null || slot.WindowHandle != result.WindowHandle)
            {
                continue;
            }

            switch (result.State)
            {
                case WindowSlotRefreshState.NoWindow:
                    _workspaceRefreshTimestamps.Remove(slot.Name);
                    slot.CurrentWorkspacePath = string.Empty;
                    slot.WindowStatus = SlotWindowStatus.Missing;
                    break;

                case WindowSlotRefreshState.Missing:
                    ClearWindow(slot);
                    break;

                case WindowSlotRefreshState.Ready:
                    if (result.Window is not null)
                    {
                        slot.WindowTitle = result.Window.Title;
                    }

                    slot.WindowStatus = SlotWindowStatus.Ready;

                    if (result.WorkspaceRefreshedAt.HasValue)
                    {
                        var workspacePath = result.CurrentWorkspacePath ?? string.Empty;
                        slot.CurrentWorkspacePath = workspacePath;
                        if (slot.DiscardRestoredAiCompletionIfWorkspaceChanged(workspacePath))
                        {
                            DiagnosticLog.Write(LogLevel.Info, $"AI completion discarded: slot {slot.Name} now shows another workspace.");
                        }

                        _workspaceRefreshTimestamps[slot.Name] = result.WorkspaceRefreshedAt.Value;
                        if (!string.IsNullOrWhiteSpace(workspacePath))
                        {
                            ClearStoredReturnTargetIfWorkspaceChanged(slot, workspacePath);
                            slot.Path = workspacePath;
                            slot.SavedWorkspacePath = workspacePath;
                            slot.SavedWorkspaceConfirmed = true;

                            if (ShouldAutoAssignWorkspaceTitle(slot))
                            {
                                slot.PanelTitle = MakeUniquePanelTitle(GetBaseTitleFromWorkspacePath(workspacePath), slot);
                            }
                        }
                    }

                    break;
            }
        }
    }

    private static bool ShouldRefreshWorkspacePath(WindowSlotStatusSnapshot slot, bool force)
    {
        if (force || string.IsNullOrWhiteSpace(slot.CurrentWorkspacePath))
        {
            return true;
        }

        return !slot.WorkspaceRefreshedAt.HasValue
            || DateTimeOffset.UtcNow - slot.WorkspaceRefreshedAt.Value >= WorkspaceRefreshInterval;
    }

    private void LoadSavedPanelStates()
    {
        var statePath = GetStatePath();
        if (!File.Exists(statePath))
        {
            return;
        }

        try
        {
            _suppressPersistence = true;
            var json = File.ReadAllText(statePath);
            if (string.IsNullOrWhiteSpace(json))
            {
                return;
            }

            if (json.TrimStart().StartsWith("[", StringComparison.Ordinal))
            {
                var legacyStates = JsonSerializer.Deserialize<List<SavedSlotState>>(json, JsonOptions) ?? [];
                ApplyVisibleStates(legacyStates);
                return;
            }

            var stateDocument = JsonSerializer.Deserialize<SavedPanelStateDocument>(json, JsonOptions) ?? new SavedPanelStateDocument();
            ApplyVisibleStates(stateDocument.VisibleSlots);
            ApplyStoredStates(stateDocument.StoredPanels);
            ApplyStoredPageStates(stateDocument.StoredPanelPages);
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write(ex);
            // このあとの自動保存で空の状態に上書きされるので、復旧できるよう元の内容を残す。
            AtomicFile.TryPreserveBroken(statePath);
        }
        finally
        {
            _suppressPersistence = false;
            RefreshStoredSlotReservations();
        }
    }

    private void SavePanelStates()
    {
        if (_suppressPersistence)
        {
            return;
        }

        RefreshStoredSlotReservations();

        try
        {
            Directory.CreateDirectory(Config.StateDirectory);
            var document = new SavedPanelStateDocument
            {
                VisibleSlots = Slots
                    .Select(slot =>
                    {
                        // まだ見ていない完了は、ウィンドウのあるスロットだけ保存する（ウィンドウが無ければ戻す先が無い）。
                        var pendingCompletion = slot.WindowHandle != IntPtr.Zero ? slot.GetPendingAiCompletion() : null;
                        return new SavedSlotState
                        {
                            Name = slot.Name,
                            RuntimeSlotName = slot.RuntimeSlotName,
                            PanelTitle = slot.PanelTitle,
                            AssignedPath = slot.Path,
                            ApplicationId = slot.ApplicationId,
                            SavedWorkspacePath = slot.SavedWorkspacePath,
                            SavedWorkspaceConfirmed = slot.SavedWorkspaceConfirmed,
                            WindowHandle = slot.WindowHandle.ToInt64(),
                            PreferredLayout = slot.PreferredLayout.HasAnyValue ? slot.PreferredLayout : null,
                            ReturnStoredIndex = slot.ReturnStoredIndex,
                            ReturnSectionHeader = string.IsNullOrEmpty(slot.ReturnSectionHeader) ? null : slot.ReturnSectionHeader,
                            ReturnSectionStartPageIndex = slot.ReturnSectionStartPageIndex,
                            AiDoneTool = pendingCompletion?.Tool,
                            AiDoneAt = pendingCompletion?.CompletedAt,
                            AiDoneDurationSeconds = pendingCompletion?.Duration?.TotalSeconds,
                            AiDoneWorkspacePath = pendingCompletion?.WorkspacePath
                        };
                    })
                    .ToList(),
                StoredPanels = StoredPanels
                    .Select(slot => new SavedStoredPanelState
                    {
                        Index = slot.Index,
                        PanelTitle = slot.PanelTitle,
                        WorkspacePath = slot.WorkspacePath,
                        ApplicationId = slot.ApplicationId
                    })
                    .ToList(),
                StoredPanelPages = StoredPanelPages
                    .Select(page => new SavedStoredPanelPageState
                    {
                        Index = page.Index,
                        CustomHeader = page.CustomHeader,
                        HasDivider = page.HasDivider
                    })
                    .ToList()
            };

            AtomicFile.WriteAllText(GetStatePath(), JsonSerializer.Serialize(document, JsonOptions));
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write(ex);
        }
    }

    private string GetStatePath()
    {
        return Path.Combine(Config.StateDirectory, "slots.json");
    }

    private void ApplyVisibleStates(IEnumerable<SavedSlotState> states)
    {
        foreach (var slot in Slots)
        {
            slot.PanelTitle = string.Empty;
            slot.RuntimeSlotName = slot.Name;
            slot.Path = string.Empty;
            slot.SavedWorkspacePath = string.Empty;
            slot.SavedWorkspaceConfirmed = false;
            slot.WindowHandle = IntPtr.Zero;
            slot.CurrentWorkspacePath = string.Empty;
            slot.WindowTitle = string.Empty;
            slot.WindowStatus = SlotWindowStatus.Missing;
            slot.PreferredLayout = VscodeLayoutPreference.Empty;
            slot.ClearStoredReturnTarget();
            slot.ApplicationId = Config.DefaultWorkspaceApplicationId;
            ApplyApplicationMetadata(slot);
        }

        foreach (var state in states)
        {
            var slot = Slots.FirstOrDefault(item => string.Equals(item.Name, state.Name, StringComparison.OrdinalIgnoreCase));
            if (slot is null)
            {
                continue;
            }

            slot.PanelTitle = state.PanelTitle ?? string.Empty;
            slot.RuntimeSlotName = state.RuntimeSlotName;

            if (!string.IsNullOrWhiteSpace(state.AssignedPath))
            {
                slot.Path = state.AssignedPath;
            }

            slot.ApplicationId = AppConfig.NormalizeApplicationId(state.ApplicationId, Config.DefaultWorkspaceApplicationId);
            ApplyApplicationMetadata(slot);

            if (!string.IsNullOrWhiteSpace(state.SavedWorkspacePath))
            {
                slot.SavedWorkspacePath = state.SavedWorkspacePath;
            }

            slot.SavedWorkspaceConfirmed = state.SavedWorkspaceConfirmed;
            slot.PreferredLayout = state.PreferredLayout ?? VscodeLayoutPreference.Empty;
            slot.SetStoredReturnTarget(
                state.ReturnStoredIndex,
                state.ReturnSectionHeader,
                state.ReturnSectionStartPageIndex);

            var restoredWorkspacePath = !string.IsNullOrWhiteSpace(slot.SavedWorkspacePath)
                ? slot.SavedWorkspacePath
                : slot.Path;
            if (!string.IsNullOrWhiteSpace(restoredWorkspacePath) && ShouldAutoAssignWorkspaceTitle(slot))
            {
                slot.PanelTitle = MakeUniquePanelTitle(GetBaseTitleFromWorkspacePath(restoredWorkspacePath), slot);
            }

            if (state.WindowHandle != 0)
            {
                slot.WindowHandle = new IntPtr(state.WindowHandle);

                // まだ見ていなかった完了（青）を戻す。そのウィンドウが閉じていれば周期更新で消え、
                // 別のフォルダを開いていれば DiscardRestoredAiCompletionIfWorkspaceChanged で消える。
                if (!string.IsNullOrWhiteSpace(state.AiDoneTool) && state.AiDoneAt is { } doneAt
                    && slot.RestoreAiCompletion(
                        state.AiDoneTool,
                        doneAt,
                        state.AiDoneWorkspacePath,
                        state.AiDoneDurationSeconds is { } seconds && double.IsFinite(seconds) && seconds >= 0 ? TimeSpan.FromSeconds(seconds) : null))
                {
                    DiagnosticLog.Write(LogLevel.Info, $"AI completion restored: slot {slot.Name} {state.AiDoneTool} {doneAt:O}");
                }
            }
        }

        EnsureUniqueRuntimeSlotNames();
    }

    private void ApplyStoredStates(IEnumerable<SavedStoredPanelState> states)
    {
        foreach (var storedPanel in StoredPanels)
        {
            storedPanel.Clear();
            ApplyApplicationMetadata(storedPanel);
        }

        foreach (var state in states)
        {
            var storedPanel = StoredPanels.FirstOrDefault(item => item.Index == state.Index);
            storedPanel?.LoadFrom(state.PanelTitle, state.WorkspacePath, state.ApplicationId);
            if (storedPanel is not null)
            {
                ApplyApplicationMetadata(storedPanel);
            }
        }
    }

    private void ApplyStoredPageStates(IEnumerable<SavedStoredPanelPageState> states)
    {
        foreach (var page in StoredPanelPages)
        {
            page.ResetHeader();
            page.HasDivider = false;
        }

        foreach (var state in states)
        {
            var page = StoredPanelPages.FirstOrDefault(item => item.Index == state.Index);
            if (page is not null)
            {
                page.CustomHeader = state.CustomHeader ?? string.Empty;
                // 区切り線の無かった頃に名前を付けた段は、その名前の区切り線として引き継ぐ。
                page.HasDivider = state.HasDivider || page.HasCustomHeader;
            }
        }
    }

    /// <summary>控え一覧で、段の上の区切り線を引く／消す。消すときは区切り線の名前も消す。</summary>
    public void SetStoredPanelPageDivider(StoredPanelPage page, bool hasDivider)
    {
        if (!StoredPanelPages.Contains(page))
        {
            return;
        }

        page.HasDivider = hasDivider;
        if (!hasDivider)
        {
            page.ResetHeader();
        }

        SavePanelStates();
    }

    /// <summary>控えタブの名前を変更する。空文字なら既定名に戻る。</summary>
    public void RenameStoredPanelPage(StoredPanelPage page, string? header)
    {
        if (!StoredPanelPages.Contains(page))
        {
            return;
        }

        var previousHeader = page.CustomHeader;
        page.CustomHeader = header ?? string.Empty;
        // 名前は区切り線に出すので、名前を付けた段には区切り線を引く。
        if (page.HasCustomHeader)
        {
            page.HasDivider = true;
        }

        // この区切り領域から表に出ているスロットの記憶名も最新の名前に追従させる。
        foreach (var slot in Slots)
        {
            if (!slot.HasStoredReturnTarget)
            {
                continue;
            }

            var matchesStartPage = slot.ReturnSectionStartPageIndex == page.Index;
            var matchesPreviousName = !string.IsNullOrEmpty(previousHeader)
                && string.Equals(slot.ReturnSectionHeader, previousHeader, StringComparison.OrdinalIgnoreCase);
            if (matchesStartPage && (string.IsNullOrEmpty(slot.ReturnSectionHeader) || matchesPreviousName))
            {
                slot.ReturnSectionHeader = page.CustomHeader;
            }
        }

        SavePanelStates();
    }

    /// <summary>控えタブの名前を既定に戻す。</summary>
    public void ResetStoredPanelPageHeader(StoredPanelPage page)
    {
        RenameStoredPanelPage(page, string.Empty);
    }

    private void EnsureUniqueRuntimeSlotNames()
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var slot in Slots)
        {
            if (string.IsNullOrWhiteSpace(slot.RuntimeSlotName) || !used.Add(slot.RuntimeSlotName))
            {
                slot.RuntimeSlotName = Slots
                    .Select(candidate => candidate.Name)
                    .FirstOrDefault(candidate => !used.Contains(candidate)) ?? slot.Name;
                used.Add(slot.RuntimeSlotName);
            }
        }
    }

    private static PanelSnapshot CreateSnapshot(WindowSlot slot)
    {
        var workspacePath = slot.CurrentWorkspacePath;
        if (string.IsNullOrWhiteSpace(workspacePath))
        {
            workspacePath = slot.SavedWorkspaceConfirmed && !string.IsNullOrWhiteSpace(slot.SavedWorkspacePath)
                ? slot.SavedWorkspacePath
                : slot.Path;
        }

        var panelTitle = IsMeaningfulPanelTitle(slot)
            || (slot.WindowHandle != IntPtr.Zero && !string.IsNullOrWhiteSpace(slot.PanelTitle))
                ? slot.PanelTitle
                : string.Empty;
            return new PanelSnapshot(panelTitle, workspacePath, slot.ApplicationId);
    }

    private static PanelSnapshot CreateSnapshot(StoredPanelSlot slot)
    {
        return new PanelSnapshot(slot.PanelTitle, slot.WorkspacePath, slot.ApplicationId);
    }

    private static string GetBestWorkspacePath(WindowSlot slot)
    {
        if (!string.IsNullOrWhiteSpace(slot.CurrentWorkspacePath))
        {
            return slot.CurrentWorkspacePath;
        }

        if (!string.IsNullOrWhiteSpace(slot.SavedWorkspacePath))
        {
            return slot.SavedWorkspacePath;
        }

        return slot.Path;
    }

    private static string GetComparableWorkspacePath(string? workspacePath)
    {
        if (string.IsNullOrWhiteSpace(workspacePath))
        {
            return string.Empty;
        }

        var trimmed = workspacePath.Trim();
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) && !uri.IsFile)
        {
            return uri.AbsoluteUri.TrimEnd('/').ToLowerInvariant();
        }

        // "C:" のように末尾区切りを先に削ってから Path.GetFullPath に渡すと、
        // Windows では C:\ ではなくカレントディレクトリに展開されてしまうため、
        // 先にフルパス化してからドライブルートより長い場合だけ末尾区切りを削る。
        if (trimmed.Length == 2 && char.IsLetter(trimmed[0]) && trimmed[1] == ':')
        {
            trimmed += Path.DirectorySeparatorChar;
        }

        try
        {
            var fullPath = Path.GetFullPath(trimmed);
            var root = Path.GetPathRoot(fullPath) ?? string.Empty;
            return fullPath.Length > root.Length
                ? fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                : fullPath;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return trimmed.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }

    public string MakeUniqueTitle(string desiredTitle, params object?[] excludedItems)
    {
        return MakeUniquePanelTitle(desiredTitle, excludedItems);
    }

    private string MakeUniquePanelTitle(string desiredTitle, params object?[] excludedItems)
    {
        var baseTitle = string.IsNullOrWhiteSpace(desiredTitle) ? "スロット" : desiredTitle.Trim();
        var usedTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var slot in Slots)
        {
            if (excludedItems.Any(item => ReferenceEquals(item, slot)) || string.IsNullOrWhiteSpace(slot.PanelTitle))
            {
                continue;
            }

            usedTitles.Add(slot.PanelTitle.Trim());
        }

        foreach (var storedPanel in StoredPanels)
        {
            if (excludedItems.Any(item => ReferenceEquals(item, storedPanel)) || string.IsNullOrWhiteSpace(storedPanel.PanelTitle))
            {
                continue;
            }

            usedTitles.Add(storedPanel.PanelTitle.Trim());
        }

        if (!usedTitles.Contains(baseTitle))
        {
            return baseTitle;
        }

        for (var index = 1; ; index++)
        {
            var candidate = $"{baseTitle}({index})";
            if (!usedTitles.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    private static string GetBaseTitleFromWorkspacePath(string workspacePath)
    {
        var trimmed = workspacePath.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (trimmed.Length == 2 && char.IsLetter(trimmed[0]) && trimmed[1] == ':')
        {
            return $"{char.ToUpperInvariant(trimmed[0])}ドライブ";
        }

        var fileName = Path.GetFileName(trimmed);
        return string.IsNullOrWhiteSpace(fileName) ? "スロット" : fileName;
    }

    private static bool IsMeaningfulPanelTitle(WindowSlot slot)
    {
        return !string.IsNullOrWhiteSpace(slot.PanelTitle)
            && !string.Equals(slot.PanelTitle.Trim(), slot.DefaultPanelTitle, StringComparison.OrdinalIgnoreCase);
    }

    private static bool ShouldAutoAssignWorkspaceTitle(WindowSlot slot)
    {
        return string.IsNullOrWhiteSpace(slot.PanelTitle)
            || string.Equals(slot.PanelTitle.Trim(), slot.DefaultPanelTitle, StringComparison.OrdinalIgnoreCase)
            || IsGeneratedLaunchTitle(slot.PanelTitle, slot.Name);
    }

    private static bool IsGeneratedLaunchTitle(string? title, string slotName)
    {
        return IsCopyTitleOf(title, $"スロット{slotName}");
    }

    private static bool IsCopyTitleOf(string? title, string baseTitle)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return false;
        }

        var normalized = title.Trim();
        if (string.Equals(normalized, baseTitle, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!normalized.StartsWith(baseTitle, StringComparison.OrdinalIgnoreCase)
            || normalized.Length <= baseTitle.Length + 2
            || normalized[baseTitle.Length] != '('
            || normalized[^1] != ')')
        {
            return false;
        }

        return int.TryParse(normalized.AsSpan(baseTitle.Length + 1, normalized.Length - baseTitle.Length - 2), out _);
    }

    private void Slot_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_suppressPersistence)
        {
            return;
        }

        if (e.PropertyName is nameof(WindowSlot.PanelTitle)
            or nameof(WindowSlot.Path)
            or nameof(WindowSlot.SavedWorkspacePath)
            or nameof(WindowSlot.SavedWorkspaceConfirmed)
            or nameof(WindowSlot.ApplicationId)
            or nameof(WindowSlot.RuntimeSlotName))
        {
            if (sender is WindowSlot slot && e.PropertyName == nameof(WindowSlot.ApplicationId))
            {
                ApplyApplicationMetadata(slot);
            }

            SavePanelStates();
        }
    }

    private void StoredPanel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_suppressPersistence)
        {
            return;
        }

        if (e.PropertyName is nameof(StoredPanelSlot.PanelTitle) or nameof(StoredPanelSlot.WorkspacePath) or nameof(StoredPanelSlot.ApplicationId))
        {
            if (sender is StoredPanelSlot storedPanel && e.PropertyName == nameof(StoredPanelSlot.ApplicationId))
            {
                ApplyApplicationMetadata(storedPanel);
            }

            SavePanelStates();
        }
    }

    private void SetNetworkField(ref string field, string value, [CallerMemberName] string? propertyName = null)
    {
        if (string.Equals(field, value, StringComparison.Ordinal))
        {
            return;
        }

        field = value;
        OnPropertyChanged(propertyName);
    }

    /// <summary>
    /// 全スロットの AI 作業中・完了表示を待機状態へリセットし、状態が変わったスロット数を返す。
    /// </summary>
    public int ResetAllAiActivity()
    {
        var resetCount = 0;
        foreach (var slot in Slots)
        {
            if (slot.AiTracker.Reset())
            {
                slot.NotifyAiActivityChanged();
                resetCount++;
            }
        }

        if (resetCount > 0)
        {
            SavePanelStates();
        }

        return resetCount;
    }

    // まだ見ていない完了（青）が付いた・消えたときに保存し、カルテットハブを再起動しても戻せるようにする。
    public void SaveAiCompletionState() => SavePanelStates();

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    private static void SwapDictEntry<TKey, TValue>(Dictionary<TKey, TValue> dict, TKey keyA, TKey keyB)
        where TKey : notnull
    {
        var hasA = dict.Remove(keyA, out var valueA);
        var hasB = dict.Remove(keyB, out var valueB);
        if (hasA) dict[keyB] = valueA!;
        if (hasB) dict[keyA] = valueB!;
    }
}

// 控え一覧の区切り線で分割された 1 つの領域（セクション）。行番号は 1 始まり。
public readonly record struct StoredSectionRange(
    int StartPageIndex,
    int EndPageIndex,
    string Header);

// 不整合修復の結果。件数の内訳と「何か直したか」を保持し、結果ダイアログの文面に使う。
public sealed record PanelStateRepairResult(
    int NormalizedVisible,
    int NormalizedStored,
    int ClearedIncomplete,
    int ClearedDuplicates)
{
    public int TotalChanges => NormalizedVisible + NormalizedStored + ClearedIncomplete + ClearedDuplicates;

    public bool HasChanges => TotalChanges > 0;

    // 状態バー向けの一行サマリー（従来と同じ文面）。
    public string Summary => HasChanges
        ? $"修復完了: 表の補正 {NormalizedVisible} 件、控えの補正 {NormalizedStored} 件、不完全な控えの削除 {ClearedIncomplete} 件、重複控えの削除 {ClearedDuplicates} 件。"
        : "不整合は見つかりませんでした。";
}
