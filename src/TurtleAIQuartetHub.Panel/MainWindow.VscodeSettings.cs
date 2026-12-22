using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using TurtleAIQuartetHub.Panel.Models;
using TurtleAIQuartetHub.Panel.Services;

namespace TurtleAIQuartetHub.Panel;

// 設定画面の「VS Code の設定」。どの設定ファイルが使われ、スロットごとに何が上書きしているかを示し、
// 「いつもの VS Code と同じ」と「パネルごとに分ける」を切り替える。
public partial class MainWindow
{
    private int _vscodeSettingsOverviewRequest;
    private bool _isDiscardKeptDataArmed;

    private async void RefreshVscodeSettingsOverview()
    {
        var request = ++_vscodeSettingsOverviewRequest;
        var config = _statusStore.Config;
        var standardDirectory = SlotUserDataPaths.GetInstalledUserDataDirectory(config);
        var dedicated = config.UseDedicatedUserDataDirs;

        SetPresetButtonSelected(UseStandardVscodeSettingsButton, !dedicated);
        SetPresetButtonSelected(UseDedicatedVscodeSettingsButton, dedicated);
        VscodeSettingsModeText.Text = dedicated
            ? "パネルごとに別の VS Code として動いています。拡張機能の状態・サインイン・AI のモデルやエフォートの選択（Copilot など）は、パネルごとに設定が必要です。いつもの設定で変えた項目は、次にパネルを開いたときに引き継ぎます。"
            : "パネルで開いても単体で開いても、同じ設定・拡張機能の状態・サインイン・AI のモデル選択を使います。どこで変えても、あとから開く窓に引き継がれます。";
        if (Environment.IsPrivilegedProcess)
        {
            // ユーザー版の VS Code は、管理者として動いている間は自動更新を行わない。
            VscodeSettingsModeText.Text += Environment.NewLine
                + "注意：ハブが管理者として動いているため、ここから開く VS Code も管理者になり、VS Code の自動更新が止まることがあります。ハブは通常の権限で起動してください。";
        }

        VscodeUserSettingsPathText.Text = standardDirectory is null
            ? "いつもの設定ファイルの場所を特定できません（VS Code 以外のコマンドが指定されています）。"
            : VscodeUserSettings.GetSettingsFilePath(standardDirectory);
        OpenVscodeUserSettingsButton.IsEnabled = standardDirectory is not null;
        AlignVscodeSettingsButton.Visibility = dedicated ? Visibility.Visible : Visibility.Collapsed;
        KeptVscodeDataPanel.Visibility = _statusStore.HasKeptDedicatedUserData ? Visibility.Visible : Visibility.Collapsed;
        _isDiscardKeptDataArmed = false;
        DiscardKeptVscodeDataButton.Content = "片付ける";
        VscodeProxyStatusText.Text = !config.ManageVsCodeUserSettings
            ? "ハブからは指定していません。いつもの VS Code の設定がそのまま使われます。"
            : config.VsCodeUseHttpProxy
                ? "ハブが指定中：プロキシ環境。単体で開いた VS Code とは違う値になることがあります。"
                : "ハブが指定中：オープンネットワーク（プロキシを使わない）。単体で開いた VS Code とは違う値になることがあります。";
        StopManagingVscodeProxyButton.IsEnabled = config.ManageVsCodeUserSettings;

        var requests = _statusStore.Slots
            .Where(slot => slot.IsVsCodeApplication)
            .Select(slot => new VscodeSlotSettingsRequest(
                slot.Name,
                slot.RuntimeSlotName,
                string.IsNullOrWhiteSpace(slot.CurrentWorkspacePath) ? slot.Path : slot.CurrentWorkspacePath))
            .ToArray();
        try
        {
            // ワークスペースがネットワーク上にあっても画面を止めない。
            var rows = await Task.Run(() => VscodeSettingsInspector.Inspect(requests, config, standardDirectory));
            if (request != _vscodeSettingsOverviewRequest)
            {
                return;
            }

            VscodeSlotSettingsList.ItemsSource = rows;
            VscodeSlotSettingsEmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            AlignVscodeSettingsButton.IsEnabled = rows.Any(row => row.DiffersFromStandard);
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write(ex);
        }
    }

    private void SetPresetButtonSelected(Button button, bool selected)
    {
        button.Tag = selected ? "Selected" : null;
        System.Windows.Automation.AutomationProperties.SetItemStatus(button, selected ? "選択中" : string.Empty);
    }

    private void ShowVscodeSettingsResult(string message)
    {
        _statusStore.Message = message;
        VscodeSettingsActionStatusText.Text = message;
        VscodeSettingsActionStatusText.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        SettingsConfigPathText.Text = AppConfig.GetUserConfigPath();
        RefreshVscodeSettingsOverview();
        RefreshAuxiliaryUi();
    }

    private void UseStandardVscodeSettingsButton_Click(object sender, RoutedEventArgs e) => SwitchVscodeSettingsMode(false);

    private void UseDedicatedVscodeSettingsButton_Click(object sender, RoutedEventArgs e) => SwitchVscodeSettingsMode(true);

    private void SwitchVscodeSettingsMode(bool useDedicated)
    {
        _ = _statusStore.TrySetDedicatedVsCodeUserData(useDedicated, out var message);
        if (message.Length > 0)
        {
            ShowVscodeSettingsResult(message);
        }
    }

    private void AlignVscodeSettingsButton_Click(object sender, RoutedEventArgs e) =>
        ShowVscodeSettingsResult(_statusStore.AlignDedicatedVsCodeSettings());

    private void StopManagingVscodeProxyButton_Click(object sender, RoutedEventArgs e) =>
        ShowVscodeSettingsResult(_statusStore.StopManagingVsCodeNetworkSettings());

    private void DiscardKeptVscodeDataButton_Click(object sender, RoutedEventArgs e)
    {
        // サインインやチャット履歴を含むので、1 回目は確認だけにする。
        if (!_isDiscardKeptDataArmed)
        {
            _isDiscardKeptDataArmed = true;
            DiscardKeptVscodeDataButton.Content = "もう一度押すと削除";
            return;
        }

        ShowVscodeSettingsResult(_statusStore.DiscardKeptDedicatedUserData());
    }

    private void OpenVscodeUserSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (SlotUserDataPaths.GetInstalledUserDataDirectory(_statusStore.Config) is { } directory)
        {
            OpenSettingsFile(VscodeUserSettings.GetSettingsFilePath(directory));
        }
    }

    private void OpenWorkspaceSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: VscodeSlotSettingsRow { WorkspaceSettingsPath: { } path } })
        {
            OpenSettingsFile(path);
        }
    }

    // エクスプローラーでファイルの場所を示す。拡張子の関連付けに頼ると、.code-workspace では
    // 管理外の VS Code の窓が開いてしまう。
    private void OpenSettingsFile(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                ShowVscodeSettingsResult($"設定ファイルはまだありません: {path}");
                return;
            }

            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{path}\"",
                UseShellExecute = false
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            DiagnosticLog.Write(ex);
            ShowVscodeSettingsResult($"設定ファイルの場所を開けませんでした: {path}");
        }
    }
}
