using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using TurtleAIQuartetHub.Panel.Models;
using TurtleAIQuartetHub.Panel.Services;

namespace TurtleAIQuartetHub.Panel;

// 縮小表示のスロットカードの右クリックメニュー。縮小表示に無い標準表示のボタン
// （IDE / CLI の切り替え、フォルダ・GitHub を開く、ディスプレイ移動、控え移動、クリア）を
// 同じ処理で呼べるようにする。メニューは開くたびに作り直して最新の状態を反映する。
public partial class MainWindow
{
    private void CompactSlotCard_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: WindowSlot slot } card)
        {
            return;
        }

        // 名前の編集中は、入力欄の切り取り・貼り付けメニューを優先する。
        if (FindAncestorOrSelf<TextBox>(e.OriginalSource as DependencyObject) is { IsReadOnly: false })
        {
            return;
        }

        e.Handled = true;
        if (_isBusy || IsStoredAssignArmed)
        {
            return;
        }

        SuppressFocusedSlotReassertForPanelInput();
        slot.RefreshWorkspaceLinks();
        var menu = BuildCompactSlotContextMenu(slot, card);
        menu.PlacementTarget = card;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    private ContextMenu BuildCompactSlotContextMenu(WindowSlot slot, FrameworkElement card)
    {
        var menu = new ContextMenu();
        if (TryFindResource("PanelContextMenuStyle") is Style style)
        {
            menu.Style = style;
        }

        PopulateSlotContextMenuItems(menu, slot, card, includePowerAction: false);
        return menu;
    }

    // 縮小表示の中央「非／表」ボタンの右クリックメニュー。
    // 極小表示の中央ボタンと同じ「一括起動（Launch Quartet）」「すべて閉じる...」を表示する。
    private void CompactVisibilityButton_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement button)
        {
            return;
        }

        e.Handled = true;
        if (_isBusy || IsStoredAssignArmed)
        {
            return;
        }

        CloseSlotCliPickerPopup();
        SuppressFocusedSlotReassertForPanelInput();
        var menu = BuildCompactCenterContextMenu();
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    internal ContextMenu BuildCompactCenterContextMenu()
    {
        var menu = new ContextMenu();
        if (TryFindResource("PanelContextMenuStyle") is Style style)
        {
            menu.Style = style;
        }

        AddMicroBulkActionMenuItems(menu);
        return menu;
    }

    // 標準表示の GitHub ボタン右クリックメニュー。
    // 左クリックはデフォルトの Code を開き、右クリックでは Code に加えて Issues / Pull Requests / Actions / Projects / Settings へ直接アクセスできる。
    private void OpenSlotGitHubButton_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: WindowSlot slot } button)
        {
            return;
        }

        e.Handled = true;
        if (_isBusy || IsStoredAssignArmed)
        {
            return;
        }

        CloseSlotCliPickerPopup();
        SuppressFocusedSlotReassertForPanelInput();
        slot.RefreshWorkspaceLinks();
        if (!slot.CanOpenGitHub)
        {
            _statusStore.Message = slot.GitHubToolTip;
            return;
        }

        var menu = BuildSlotGitHubContextMenu(slot);
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    internal ContextMenu BuildSlotGitHubContextMenu(WindowSlot slot)
    {
        var menu = new ContextMenu();
        if (TryFindResource("PanelContextMenuStyle") is Style style)
        {
            menu.Style = style;
        }

        AddGitHubRepositoryMenuItems(
            menu.Items,
            slot.GitHubWebUrl,
            slot.CanOpenGitHub,
            section => OpenSlotGitHubPage(slot, section));
        return menu;
    }

    // 縮小表示・極小表示・控え一覧の「GitHub を開く」サブメニュー。
    // 子メニューに Code（デフォルト）＋ Issues / Pull Requests / Actions / Projects / Settings を並べる。
    internal MenuItem CreateGitHubRepositorySubmenu(
        bool canOpenGitHub,
        string repositoryWebUrl,
        string toolTip,
        Action<GitHubRepositorySection> onOpenSection)
    {
        var submenu = new MenuItem
        {
            Header = "GitHub を開く",
            Icon = CreateStoredMenuGitHubIcon(),
            IsEnabled = canOpenGitHub,
            ToolTip = toolTip
        };
        if (canOpenGitHub)
        {
            AddGitHubRepositoryMenuItems(submenu.Items, repositoryWebUrl, isEnabled: true, onOpenSection);
        }

        return submenu;
    }

    private void AddGitHubRepositoryMenuItems(
        ItemCollection items,
        string repositoryWebUrl,
        bool isEnabled,
        Action<GitHubRepositorySection> onOpenSection)
    {
        var codeUrl = GitHubRepositoryResolver.BuildSectionUrl(repositoryWebUrl, GitHubRepositorySection.Code);
        var codeItem = CreateStoredMenuItem(
            "Code",
            CreateStoredMenuGlyphIcon("\uE943", StoredMenuIconBrush),
            isEnabled,
            () => onOpenSection(GitHubRepositorySection.Code));
        codeItem.ToolTip = string.IsNullOrEmpty(codeUrl) ? null : $"GitHub で開く: {codeUrl}";
        items.Add(codeItem);

        items.Add(new Separator());

        foreach (var page in GitHubRepositoryResolver.SubPages)
        {
            var section = page.Section;
            var pageUrl = GitHubRepositoryResolver.BuildSectionUrl(repositoryWebUrl, section);
            var item = CreateStoredMenuItem(
                page.Label,
                CreateGitHubSectionMenuIcon(section),
                isEnabled,
                () => onOpenSection(section));
            item.ToolTip = string.IsNullOrEmpty(pageUrl) ? null : $"GitHub で開く: {pageUrl}";
            items.Add(item);
        }
    }

    private UIElement CreateGitHubSectionMenuIcon(GitHubRepositorySection section) => section switch
    {
        GitHubRepositorySection.Issues => CreateStoredMenuGlyphIcon("\uE946", StoredMenuIconBrush),
        GitHubRepositorySection.PullRequests => CreateStoredMenuPullRequestIcon(),
        GitHubRepositorySection.Actions => CreateStoredMenuGlyphIcon("\uE768", StoredMenuIconBrush),
        GitHubRepositorySection.Projects => CreateStoredMenuGlyphIcon("\uE8A9", StoredMenuIconBrush),
        GitHubRepositorySection.Settings => CreateStoredMenuGlyphIcon("\uE713", StoredMenuIconBrush),
        _ => CreateStoredMenuGlyphIcon("\uE943", StoredMenuIconBrush)
    };

    // 極小表示（円形オービット・ダイヤル）の右クリックメニュー。
    // 扇（スロット）上では先頭に「起動する／閉じる」を置き、続けて縮小表示と同じスロット操作一式を並べ、
    // 末尾に極小固有の「普段は透過する（10% 刻みサブメニュー）」「画面の中央へ戻す」を添える。
    // 扇以外（中央の「非／表」ボタン等）では、先頭に標準表示のフッターと同じ「一括起動（Launch Quartet）」
    // 「すべて閉じる...」を置き、続けて極小固有の 2 項目を表示する。
    internal ContextMenu BuildMicroDialContextMenu(
        WindowSlot? slot,
        bool ghostOpacityEnabled,
        int ghostOpacityPercent,
        Action<bool, int> onGhostOpacityChanged,
        Action onRecenter)
    {
        var menu = new ContextMenu();
        if (TryFindResource("PanelContextMenuStyle") is Style style)
        {
            menu.Style = style;
        }

        SuppressFocusedSlotReassertForPanelInput();
        if (slot is not null)
        {
            slot.RefreshWorkspaceLinks();
            var tagHost = new Border { Tag = slot };
            PopulateSlotContextMenuItems(menu, slot, tagHost, includePowerAction: true);
            menu.Items.Add(new Separator());
        }
        else
        {
            AddMicroBulkActionMenuItems(menu);
            menu.Items.Add(new Separator());
        }

        menu.Items.Add(CreateMicroGhostOpacitySubmenu(ghostOpacityEnabled, ghostOpacityPercent, onGhostOpacityChanged));

        var recenterItem = new MenuItem
        {
            Header = "画面の中央へ戻す",
            Icon = CreateStoredMenuGlyphIcon("\uE81D", StoredMenuIconBrush)
        };
        recenterItem.Click += (_, _) => onRecenter();
        menu.Items.Add(recenterItem);

        return menu;
    }

    // 標準表示のフッターの「Launch Quartet（一括起動）」「すべて閉じる」と同じ処理を極小表示から呼ぶ。
    internal const string MicroLaunchAllMenuHeader = "一括起動（Launch Quartet）";
    internal const string MicroCloseAllMenuHeader = "すべて閉じる...";

    private void AddMicroBulkActionMenuItems(ContextMenu menu)
    {
        var canLaunch = !_isBusy && HasLaunchableWorkspaceSlot();
        var launchItem = CreateStoredMenuItem(
            MicroLaunchAllMenuHeader,
            CreateStoredMenuGlyphIcon("\uE768", StoredMenuAccentBrush),
            canLaunch,
            async () => await LaunchAllMissingAsync());
        launchItem.ToolTip = canLaunch
            ? _statusStore.LaunchButtonToolTip
            : _isBusy
                ? "ほかの処理を実行中です。終わってからもう一度お試しください。"
                : "一括起動できるスロットがありません（起動するアプリが見つかりません）。";
        menu.Items.Add(launchItem);

        var closeTargets = CountCloseAllTargets();
        var closeAllItem = CreateStoredMenuItem(
            MicroCloseAllMenuHeader,
            CreateStoredMenuGlyphIcon("\uE7E8", StoredMenuDangerBrush),
            isEnabled: !_isBusy && closeTargets > 0,
            RequestCloseAllFromMicroDial);
        closeAllItem.Foreground = StoredMenuDangerBrush;
        closeAllItem.InputGestureText = closeTargets > 0 ? $"{closeTargets}個" : string.Empty;
        closeAllItem.ToolTip = closeTargets > 0
            ? "管理中のウィンドウをすべて閉じます（確認のあと、閉じる前にスロット設定を保存します）。"
            : "閉じる管理中ウィンドウがありません。";
        menu.Items.Add(closeAllItem);
    }

    private MenuItem CreateMicroGhostOpacitySubmenu(
        bool ghostOpacityEnabled,
        int ghostOpacityPercent,
        Action<bool, int> onGhostOpacityChanged)
    {
        var normalizedPercent = AppConfig.NormalizeMicroGhostOpacityPercent(ghostOpacityPercent);
        var submenu = new MenuItem
        {
            Header = "普段は透過する（ゴースト表示）",
            Icon = ghostOpacityEnabled ? CreateStoredMenuGlyphIcon("\uE73E", StoredMenuAccentBrush) : null,
            InputGestureText = ghostOpacityEnabled ? $"{normalizedPercent}%" : "OFF",
            ToolTip = "マウスが乗っていない間の極小表示の濃さ（不透明度）を 10% 刻みで選びます。"
        };

        for (var percent = AppConfig.MinMicroGhostOpacityPercent;
             percent <= AppConfig.MaxMicroGhostOpacityPercent;
             percent += AppConfig.MicroGhostOpacityStepPercent)
        {
            var targetPercent = percent;
            var isSelected = ghostOpacityEnabled && normalizedPercent == targetPercent;
            var item = CreateStoredMenuItem(
                FormatMicroGhostOpacityLabel(targetPercent),
                isSelected ? CreateStoredMenuGlyphIcon("\uE73E", StoredMenuAccentBrush) : new TextBlock(),
                isEnabled: true,
                () => onGhostOpacityChanged(true, targetPercent));
            if (isSelected)
            {
                item.InputGestureText = "選択中";
            }

            submenu.Items.Add(item);
        }

        submenu.Items.Add(new Separator());

        var disableSelected = !ghostOpacityEnabled;
        var disableItem = CreateStoredMenuItem(
            "透過しない（100%）",
            disableSelected ? CreateStoredMenuGlyphIcon("\uE73E", StoredMenuAccentBrush) : new TextBlock(),
            isEnabled: true,
            () => onGhostOpacityChanged(false, normalizedPercent));
        if (disableSelected)
        {
            disableItem.InputGestureText = "選択中";
        }

        submenu.Items.Add(disableItem);
        return submenu;
    }

    internal static string FormatMicroGhostOpacityLabel(int percent) => percent switch
    {
        10 => "10%（もっとも薄い）",
        20 => "20%（かなり薄い）",
        30 => "30%（標準・薄め）",
        50 => "50%（半透明）",
        90 => "90%（ほぼくっきり）",
        _ => $"{percent}%"
    };

    private void PopulateSlotContextMenuItems(
        ContextMenu menu,
        WindowSlot slot,
        FrameworkElement card,
        bool includePowerAction)
    {
        if (includePowerAction)
        {
            var powerItem = CreateSlotPowerMenuItem(slot, card);
            menu.Items.Add(powerItem);
            menu.Items.Add(new Separator());
        }

        menu.Items.Add(CreateSlotApplicationSubmenu("IDE", "", slot, slot.IdeApplicationOptions));
        menu.Items.Add(CreateSlotApplicationSubmenu("CLI", "", slot, slot.CliApplicationOptions));

        menu.Items.Add(new Separator());
        var openFolderItem = CreateStoredMenuItem(
            "エクスプローラーで開く",
            CreateStoredMenuGlyphIcon("", StoredMenuIconBrush),
            slot.CanOpenWorkspaceFolder,
            () => OpenSlotWorkspaceFolderButton_Click(card, new RoutedEventArgs(MenuItem.ClickEvent, card)));
        openFolderItem.ToolTip = slot.WorkspaceFolderToolTip;
        menu.Items.Add(openFolderItem);

        var gitHubItem = CreateGitHubRepositorySubmenu(
            slot.CanOpenGitHub,
            slot.GitHubWebUrl,
            slot.GitHubToolTip,
            section => OpenSlotGitHubPage(slot, section));
        menu.Items.Add(gitHubItem);

        var monitorCount = _windowArranger.GetMonitorCount();
        var displayItem = CreateStoredMenuItem(
            "次のディスプレイへ移動",
            CreateStoredMenuGlyphIcon("", StoredMenuIconBrush),
            slot.WindowStatus == SlotWindowStatus.Ready && monitorCount > 1,
            () => MoveSlotToNextDisplayButton_Click(card, new RoutedEventArgs(MenuItem.ClickEvent, card)));
        displayItem.InputGestureText = slot.HasDisplayBadge ? slot.DisplayBadgeText : string.Empty;
        displayItem.ToolTip = monitorCount <= 1
            ? "利用可能なディスプレイが1枚のため移動できません。"
            : slot.WindowStatus == SlotWindowStatus.Ready
                ? "このパネルだけ次のディスプレイへ移動（ベースに戻すまで巡回）"
                : "起動中のウィンドウがありません。";
        menu.Items.Add(displayItem);

        menu.Items.Add(new Separator());
        // 標準表示のカードでクリアの横に出す停止ボタンと同じ。作業中の会話がある（緑の光の筋が回っている）ときだけ出す。
        if (slot.HasAiWorkingSessions)
        {
            var stopAiItem = CreateStoredMenuItem(
                "AI の作業中の表示を止める",
                CreateStoredMenuGlyphIcon("\uE71A", StoredMenuIconBrush),
                isEnabled: true,
                () => StopSlotAiActivity(slot));
            stopAiItem.ToolTip = "AI の処理は止まりません。AI 側で停止したあとに押してください。";
            menu.Items.Add(stopAiItem);
        }

        var storeItem = CreateStoredMenuItem(
            "控えへ移動",
            CreateStoredMenuGlyphIcon("", StoredMenuIconBrush),
            slot.HasPanelContent,
            () => StoreSlotButton_Click(card, new RoutedEventArgs(MenuItem.ClickEvent, card)));
        storeItem.ToolTip = "ウィンドウを閉じて、このパネルの内容を控えに移します。";
        menu.Items.Add(storeItem);

        var clearItem = CreateStoredMenuItem(
            "登録内容をクリア...",
            CreateStoredMenuGlyphIcon("", StoredMenuDangerBrush),
            slot.HasPanelContent,
            () => ClearSlotPanelInfoButton_Click(card, new RoutedEventArgs(MenuItem.ClickEvent, card)));
        clearItem.Foreground = StoredMenuDangerBrush;
        clearItem.ToolTip = "このスロットの登録内容を空きに戻します（フォルダは削除されません）。";
        menu.Items.Add(clearItem);
    }

    private MenuItem CreateSlotPowerMenuItem(WindowSlot slot, FrameworkElement card)
    {
        if (slot.WindowStatus == SlotWindowStatus.Ready)
        {
            var closeItem = CreateStoredMenuItem(
                "閉じる",
                CreateStoredMenuGlyphIcon("\uE7E8", StoredMenuDangerBrush),
                isEnabled: !_isBusy,
                () => SlotMainActionButton_Click(card, new RoutedEventArgs(MenuItem.ClickEvent, card)));
            closeItem.Foreground = StoredMenuDangerBrush;
            closeItem.ToolTip = $"スロット {slot.Name} のウィンドウを閉じます。";
            return closeItem;
        }

        if (slot.WindowStatus == SlotWindowStatus.Launching)
        {
            var launchingItem = CreateStoredMenuItem(
                "起動中...",
                CreateStoredMenuGlyphIcon("\uE7E8", StoredMenuIconBrush),
                isEnabled: false,
                () => { });
            launchingItem.ToolTip = $"スロット {slot.Name} を起動しています。";
            return launchingItem;
        }

        var app = _statusStore.FindApplication(slot.ApplicationId);
        var canLaunch = !_isBusy && app is { IsAvailable: true };
        var launchItem = CreateStoredMenuItem(
            "起動する",
            CreateStoredMenuGlyphIcon("\uE768", StoredMenuAccentBrush),
            isEnabled: canLaunch,
            () => SlotMainActionButton_Click(card, new RoutedEventArgs(MenuItem.ClickEvent, card)));
        launchItem.ToolTip = canLaunch
            ? $"スロット {slot.Name} の {app!.DisplayName} を起動します。"
            : app?.ToolTip ?? $"スロット {slot.Name} の起動対象アプリが利用できません。";
        return launchItem;
    }

    private MenuItem CreateSlotApplicationSubmenu(
        string header,
        string glyph,
        WindowSlot slot,
        IEnumerable<SlotApplicationOption> options)
    {
        var submenu = new MenuItem
        {
            Header = header,
            Icon = CreateStoredMenuGlyphIcon(glyph, StoredMenuIconBrush)
        };

        // インストールされていない（未検出の）アプリは選べないので、メニューには出さない。
        foreach (var option in options.Where(option => option.IsAvailable))
        {
            var applicationId = option.ApplicationId;
            var item = CreateStoredMenuItem(
                option.ShortName,
                option.IsSelected ? CreateStoredMenuGlyphIcon("", StoredMenuAccentBrush) : new TextBlock(),
                isEnabled: true,
                async () => await SelectSlotWorkspaceApplicationAsync(slot, applicationId));
            item.ToolTip = option.ToolTip;
            if (option.IsSelected)
            {
                item.InputGestureText = "選択中";
                submenu.InputGestureText = option.ShortName;
            }

            submenu.Items.Add(item);
        }

        submenu.IsEnabled = submenu.Items.Count > 0;
        return submenu;
    }
}
