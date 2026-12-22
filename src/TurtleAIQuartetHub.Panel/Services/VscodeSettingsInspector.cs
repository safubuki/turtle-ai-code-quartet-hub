using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using TurtleAIQuartetHub.Panel.Models;

namespace TurtleAIQuartetHub.Panel.Services;

/// <summary>
/// 各スロットで VS Code のどの設定が効くかを調べる（読み取りだけ）。
/// VS Code の優先順は ユーザー設定 ＜ リモート（接続先）設定 ＜ ワークスペース設定。
/// </summary>
internal static class VscodeSettingsInspector
{
    private const int MaxListedKeys = 12;

    public static IReadOnlyList<VscodeSlotSettingsRow> Inspect(
        IReadOnlyList<VscodeSlotSettingsRequest> requests,
        AppConfig config,
        string? standardUserDataDirectory)
    {
        return requests.Select(request => InspectSlot(request, config, standardUserDataDirectory)).ToArray();
    }

    private static VscodeSlotSettingsRow InspectSlot(
        VscodeSlotSettingsRequest request,
        AppConfig config,
        string? standardUserDataDirectory)
    {
        var summary = new List<string>();
        var detail = new List<string>();
        var differs = false;

        if (!config.UseDedicatedUserDataDirs)
        {
            summary.Add("いつもの設定");
        }
        else
        {
            var slotDirectory = SlotUserDataPaths.GetUserDataDirectory(request.RuntimeSlotName, config);
            var differences = TryRead(() => VscodeSettingsSync.GetDifferences(slotDirectory, standardUserDataDirectory));
            differs = differences is not { Count: 0 };
            summary.Add(differences switch
            {
                null => "パネル専用の設定（読めない項目あり）",
                { Count: 0 } => "パネル専用の設定（いつもの設定と同じ内容）",
                _ => $"パネル専用の設定（いつもの設定と {differences.Count} 項目違い）"
            });
            if (differences is { Count: > 0 })
            {
                detail.Add($"いつもの設定と違う項目: {FormatKeys(differences)}");
            }
        }

        var userDataDirectory = config.UseDedicatedUserDataDirs
            ? SlotUserDataPaths.GetUserDataDirectory(request.RuntimeSlotName, config)
            : standardUserDataDirectory;
        if (TryRead(() => FindAssociatedProfileName(userDataDirectory, request.WorkspacePath)) is { } profileName)
        {
            summary.Add($"VS Code プロファイル「{profileName}」");
            detail.Add("このフォルダには VS Code のプロファイルが割り当てられています。設定と拡張機能はそのプロファイルのものが使われます。");
        }

        string? workspaceSettingsPath = null;
        if (TryGetRemoteHost(request.WorkspacePath, out var remoteHost))
        {
            summary.Add($"接続先（{remoteHost}）の設定");
            detail.Add("リモートでは、接続先に保存された設定とワークスペース設定が上書きします。Claude / Codex のモデルなども接続先の設定が使われます。");
        }
        else if (!string.IsNullOrWhiteSpace(request.WorkspacePath))
        {
            var keys = TryRead(() => ReadWorkspaceSettingKeys(request.WorkspacePath, out workspaceSettingsPath));
            if (keys is null)
            {
                summary.Add("このフォルダの設定（読めません）");
            }
            else if (keys.Count > 0)
            {
                summary.Add($"このフォルダの設定 {keys.Count} 項目が優先");
                detail.Add($"このフォルダで上書きしている項目: {FormatKeys(keys)}");
            }
        }

        if (detail.Count == 0)
        {
            detail.Add("このフォルダだけの上書きはありません。");
        }

        return new VscodeSlotSettingsRow(
            request.SlotName,
            string.IsNullOrWhiteSpace(request.WorkspacePath) ? "（フォルダ未設定）" : WorkspaceDisplayName(request.WorkspacePath),
            string.Join(" ＋ ", summary),
            string.Join(Environment.NewLine, detail),
            workspaceSettingsPath,
            differs);
    }

    private static IReadOnlyList<string> ReadWorkspaceSettingKeys(string workspacePath, out string? settingsPath)
    {
        settingsPath = null;
        if (workspacePath.EndsWith(".code-workspace", StringComparison.OrdinalIgnoreCase))
        {
            if (!File.Exists(workspacePath))
            {
                return [];
            }

            settingsPath = workspacePath;
            return JsoncObject.ReadRawValues(File.ReadAllText(workspacePath)).TryGetValue("settings", out var settings)
                ? JsoncObject.ReadRawValues(settings).Keys.Order(StringComparer.Ordinal).ToArray()
                : [];
        }

        var path = Path.Combine(workspacePath, ".vscode", "settings.json");
        if (!File.Exists(path))
        {
            return [];
        }

        settingsPath = path;
        return JsoncObject.ReadRawValues(File.ReadAllText(path)).Keys.Order(StringComparer.Ordinal).ToArray();
    }

    // storage.json の profileAssociations は「フォルダの URI → プロファイルの場所」。既定のプロファイルは対象外。
    internal static string? FindAssociatedProfileName(string? userDataDirectory, string workspacePath)
    {
        if (string.IsNullOrWhiteSpace(userDataDirectory) || string.IsNullOrWhiteSpace(workspacePath))
        {
            return null;
        }

        var storagePath = Path.Combine(userDataDirectory, "User", "globalStorage", "storage.json");
        if (!File.Exists(storagePath)
            || JsonNode.Parse(File.ReadAllText(storagePath)) is not JsonObject root
            || root["userDataProfiles"] is not JsonArray { Count: > 0 } profiles
            || root["profileAssociations"]?["workspaces"] is not JsonObject workspaces)
        {
            return null;
        }

        var target = NormalizeLocation(workspacePath);
        var location = workspaces
            .FirstOrDefault(entry => string.Equals(NormalizeLocation(entry.Key), target, StringComparison.OrdinalIgnoreCase))
            .Value?.ToString();
        return location is null
            ? null
            : profiles.OfType<JsonObject>()
                .FirstOrDefault(profile => string.Equals(profile["location"]?.ToString(), location, StringComparison.Ordinal))
                ?["name"]?.ToString();
    }

    private static string NormalizeLocation(string value)
    {
        var decoded = Uri.UnescapeDataString(value);
        if (decoded.StartsWith("file:///", StringComparison.OrdinalIgnoreCase))
        {
            decoded = decoded["file:///".Length..];
        }

        return decoded.Replace('\\', '/').TrimEnd('/');
    }

    private static bool TryGetRemoteHost(string workspacePath, out string host)
    {
        host = string.Empty;
        var separator = workspacePath.IndexOf("://", StringComparison.Ordinal);
        if (separator <= 1 || workspacePath.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var authority = Uri.UnescapeDataString(workspacePath[(separator + 3)..].Split('/')[0]);
        host = authority.Contains('+') ? authority[(authority.IndexOf('+') + 1)..] : authority;
        return true;
    }

    private static string WorkspaceDisplayName(string workspacePath)
    {
        var name = Uri.UnescapeDataString(workspacePath).TrimEnd('/', '\\').Split('/', '\\')[^1];
        return string.IsNullOrWhiteSpace(name) ? workspacePath : name;
    }

    private static string FormatKeys(IReadOnlyList<string> keys)
    {
        return string.Join("、", keys.Take(MaxListedKeys))
            + (keys.Count > MaxListedKeys ? $" ほか {keys.Count - MaxListedKeys} 件" : string.Empty);
    }

    private static T? TryRead<T>(Func<T?> read) where T : class
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or ArgumentException)
        {
            DiagnosticLog.Write(LogLevel.Warn, $"VS Code settings could not be inspected: {ex.Message}");
            return null;
        }
    }
}
