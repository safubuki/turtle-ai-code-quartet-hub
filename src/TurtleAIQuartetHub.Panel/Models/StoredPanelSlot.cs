using System.ComponentModel;
using System.Runtime.CompilerServices;
using TurtleAIQuartetHub.Panel.Services;

namespace TurtleAIQuartetHub.Panel.Models;

public sealed class StoredPanelSlot : INotifyPropertyChanged
{
    private string _panelTitle = string.Empty;
    private string _workspacePath = string.Empty;
    private string _applicationId = AppConfig.VsCodeApplicationId;
    private string _applicationShortName = "VS Code";
    private bool _isOverviewSelected;
    private bool _isDropTarget;
    private string? _gitHubResolutionFolder;
    private GitHubRepositoryResolver.Resolution _gitHubResolution;

    public StoredPanelSlot(int index)
    {
        Index = index;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public int Index { get; }

    public string Label => Index.ToString();

    public string PanelTitle
    {
        get => _panelTitle;
        set
        {
            if (SetField(ref _panelTitle, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(DisplayTitle));
                OnPropertyChanged(nameof(HasContent));
            }
        }
    }

    public string WorkspacePath
    {
        get => _workspacePath;
        set
        {
            if (SetField(ref _workspacePath, NormalizeWorkspacePath(value)))
            {
                OnPropertyChanged(nameof(ShortPath));
                OnPropertyChanged(nameof(DisplayTitle));
                OnPropertyChanged(nameof(HasContent));
                RefreshWorkspaceLinks();
            }
        }
    }

    public bool HasContent => !string.IsNullOrWhiteSpace(PanelTitle) || !string.IsNullOrWhiteSpace(WorkspacePath);

    public string DisplayTitle
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(PanelTitle))
            {
                return PanelTitle;
            }

            return HasContent ? ShortPath : "空き";
        }
    }

    public string ShortPath
    {
        get
        {
            if (string.IsNullOrWhiteSpace(WorkspacePath))
            {
                return "-";
            }

            return WorkspacePathDisplay.GetShortPath(WorkspacePath);
        }
    }

    public string ApplicationId
    {
        get => _applicationId;
        set
        {
            if (SetField(ref _applicationId, AppConfig.NormalizeApplicationId(value)))
            {
                OnPropertyChanged(nameof(ApplicationShortName));
            }
        }
    }

    public string ApplicationShortName
    {
        get => _applicationShortName;
        set => SetField(ref _applicationShortName, string.IsNullOrWhiteSpace(value) ? ApplicationId : value.Trim());
    }

    /// <summary>エクスプローラで開けるローカルフォルダ。リモートや存在しないパスなら空文字。</summary>
    public string ExplorerWorkspacePath => WindowSlot.GetExplorerWorkspacePath(WorkspacePath);

    public bool CanOpenWorkspaceFolder => !string.IsNullOrWhiteSpace(ExplorerWorkspacePath);

    /// <summary>ワークスペースに対応する GitHub リポジトリの Web URL。解決できなければ空文字。</summary>
    public string GitHubWebUrl => ResolveGitHub().WebUrl;

    public bool CanOpenGitHub => ResolveGitHub().IsResolved;

    public string GitHubToolTip => ResolveGitHub().Message;

    /// <summary>控え一覧で配置先待ちとして選ばれているか。保存対象ではない画面上の状態。</summary>
    public bool IsOverviewSelected
    {
        get => _isOverviewSelected;
        set => SetField(ref _isOverviewSelected, value);
    }

    /// <summary>ドラッグ＆ドロップの移動先候補になっているか。保存対象ではない画面上の状態。</summary>
    public bool IsDropTarget
    {
        get => _isDropTarget;
        set => SetField(ref _isDropTarget, value);
    }

    public void LoadFrom(string? panelTitle, string? workspacePath)
    {
        LoadFrom(panelTitle, workspacePath, ApplicationId);
    }

    public void LoadFrom(string? panelTitle, string? workspacePath, string? applicationId)
    {
        PanelTitle = panelTitle ?? string.Empty;
        WorkspacePath = workspacePath ?? string.Empty;
        ApplicationId = applicationId ?? AppConfig.VsCodeApplicationId;
    }

    public void Clear()
    {
        PanelTitle = string.Empty;
        WorkspacePath = string.Empty;
        ApplicationId = AppConfig.VsCodeApplicationId;
    }

    /// <summary>
    /// フォルダの有無や .git/config は外部で変わるため、右クリックメニューを開く直前に読み直す。
    /// </summary>
    public void RefreshWorkspaceLinks()
    {
        _gitHubResolutionFolder = null;
        OnPropertyChanged(nameof(ExplorerWorkspacePath));
        OnPropertyChanged(nameof(CanOpenWorkspaceFolder));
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
        }

        return path;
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

public sealed class StoredPanelPage : INotifyPropertyChanged
{
    private bool _isSelected;
    private bool _hasDivider;
    private string _customHeader = string.Empty;

    public StoredPanelPage(int index, IEnumerable<StoredPanelSlot> slots)
    {
        Index = index;
        Slots = new System.Collections.ObjectModel.ObservableCollection<StoredPanelSlot>(slots);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public int Index { get; }

    /// <summary>タブに出す既定の名前。ユーザーが未設定なら、この名前がそのまま使われる。</summary>
    public string DefaultHeader => $"控え{Index}";

    /// <summary>
    /// ユーザーが付けた名前。空文字なら既定名に戻る（＝「デフォルトに戻す」は空文字の代入で済む）。
    /// </summary>
    public string CustomHeader
    {
        get => _customHeader;
        set
        {
            var normalized = (value ?? string.Empty).Trim();

            // 既定名そのものを入力した場合は「未設定」と同じ扱いにして、
            // 既定名の変更（例: 表記ゆれの修正）に自動で追従できるようにする。
            if (string.Equals(normalized, DefaultHeader, StringComparison.Ordinal))
            {
                normalized = string.Empty;
            }

            if (_customHeader == normalized)
            {
                return;
            }

            _customHeader = normalized;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Header));
            OnPropertyChanged(nameof(HasCustomHeader));
        }
    }

    /// <summary>既定名から変更されているか。「デフォルトに戻す」ボタンの活性判定に使う。</summary>
    public bool HasCustomHeader => !string.IsNullOrEmpty(_customHeader);

    public string Header => HasCustomHeader ? _customHeader : DefaultHeader;

    /// <summary>控え一覧でのこの行（5 枚）の番号の範囲。例: 「6〜10」。</summary>
    public string RowRangeText => Slots.Count == 0
        ? string.Empty
        : $"{Slots[0].Index}〜{Slots[^1].Index}";

    /// <summary>この控えの名前を既定に戻す。</summary>
    public void ResetHeader()
    {
        CustomHeader = string.Empty;
    }

    /// <summary>
    /// 控え一覧で、この段（5 枚の行）の上に区切り線を引くか。区切り線には CustomHeader を名前として出す（空なら線だけ）。
    /// </summary>
    public bool HasDivider
    {
        get => _hasDivider;
        set
        {
            if (_hasDivider == value)
            {
                return;
            }

            _hasDivider = value;
            OnPropertyChanged();
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value)
            {
                return;
            }

            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public System.Collections.ObjectModel.ObservableCollection<StoredPanelSlot> Slots { get; }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
