using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using TurtleAIQuartetHub.Panel.Models;

namespace TurtleAIQuartetHub.Panel.Services;

/// <summary>
/// 専用プロファイル（パネルごとの user-data）へ、いつもの VS Code の設定の変更を引き継ぐ。
///
/// 以前は初回だけハードリンクで共有していたが、VS Code は設定を「別ファイルへ書いて置き換える」方法で
/// 保存するため、どちらかで一度保存するとリンクが切れ、以後の変更がパネルへ届かなかった。
/// そこで前回引き継いだ時点の内容（基準）を残し、起動のたびに 3 点で比べる。
///   ・いつもの VS Code 側だけが変わった項目 → パネルへ反映する
///   ・パネル側で変えた項目 → そのまま残す（巻き戻さない）
/// いつもの VS Code の側のファイルは読むだけで、書き換えない。
/// </summary>
internal static class VscodeSettingsSync
{
    private const string BaselineDirectoryName = "quartet-sync";
    private const string SettingsFileName = "settings.json";

    // ファイル単位で引き継ぐもの。中身の項目までは合成しない。
    private static readonly string[] WholeFileNames = ["keybindings.json", "tasks.json", "mcp.json", "chatLanguageModels.json"];
    private static readonly string[] WholeFileDirectories = ["snippets", "prompts"];

    private static string GetBaselineDirectory(string slotUserDataDirectory) =>
        Path.Combine(slotUserDataDirectory, BaselineDirectoryName);

    public static bool HasSettingsBaseline(string slotUserDataDirectory) =>
        File.Exists(GetSettingsBaselinePath(slotUserDataDirectory));

    /// <summary>いつもの VS Code 側で変わった分だけをパネルへ反映する。反映した項目名・ファイル名を返す。</summary>
    public static IReadOnlyList<string> PullChanges(string slotUserDataDirectory, string? standardUserDataDirectory)
    {
        if (!TryGetUserDirectories(slotUserDataDirectory, standardUserDataDirectory, out var slotUser, out var standardUser))
        {
            return [];
        }

        var applied = new List<string>();
        PullSettings(slotUserDataDirectory, slotUser, standardUser, applied);
        PullWholeFiles(slotUserDataDirectory, slotUser, standardUser, applied);
        return applied;
    }

    /// <summary>現在のいつもの設定を、次回比べるときの基準として残す。</summary>
    public static void RecordSettingsBaseline(string slotUserDataDirectory, string? standardUserDataDirectory)
    {
        if (!TryGetUserDirectories(slotUserDataDirectory, standardUserDataDirectory, out _, out var standardUser))
        {
            return;
        }

        var standardPath = Path.Combine(standardUser, SettingsFileName);
        if (File.Exists(standardPath))
        {
            WriteIfChanged(GetSettingsBaselinePath(slotUserDataDirectory), File.ReadAllText(standardPath));
        }
    }

    /// <summary>パネルの設定を、いつもの VS Code と同じ内容へ揃える（利用者が明示的に選んだときだけ）。</summary>
    public static int AlignToStandard(string slotUserDataDirectory, string? standardUserDataDirectory, AppConfig config)
    {
        if (!TryGetUserDirectories(slotUserDataDirectory, standardUserDataDirectory, out var slotUser, out var standardUser))
        {
            return 0;
        }

        var changed = 0;
        var standardPath = Path.Combine(standardUser, SettingsFileName);
        var slotPath = Path.Combine(slotUser, SettingsFileName);
        if (File.Exists(standardPath)
            && !VscodeUserSettings.SharesInstalledSettingsFile(slotUserDataDirectory, standardUserDataDirectory))
        {
            var standardText = File.ReadAllText(standardPath);
            var aligned = JsoncObject.Set(
                standardText,
                VscodeUserSettings.RestoreWindowsKey,
                JsonSerializer.Serialize(VscodeUserSettings.RestoreWindowsNone));
            if (config.ManageVsCodeUserSettings)
            {
                aligned = VscodeUserSettings.WithNetworkSettings(aligned, VscodeUserSettings.NetworkSettings.FromConfig(config));
            }

            if (!File.Exists(slotPath) || !string.Equals(File.ReadAllText(slotPath), aligned, StringComparison.Ordinal))
            {
                BackUp(slotPath);
                AtomicFile.WriteAllText(slotPath, aligned);
                changed++;
            }

            WriteIfChanged(GetSettingsBaselinePath(slotUserDataDirectory), standardText);
        }

        var hashes = ReadHashes(slotUserDataDirectory);
        foreach (var relativePath in EnumerateWholeFiles(standardUser))
        {
            var source = Path.Combine(standardUser, relativePath);
            var target = Path.Combine(slotUser, relativePath);
            var sourceHash = Hash(source);
            if (!File.Exists(target) || Hash(target) != sourceHash)
            {
                BackUp(target);
                CopyFile(source, target);
                changed++;
            }

            hashes[relativePath] = sourceHash;
        }

        WriteHashes(slotUserDataDirectory, hashes);
        return changed;
    }

    /// <summary>いつもの VS Code と値が違う設定項目とファイル。ハブが管理する項目は含めない。</summary>
    public static IReadOnlyList<string> GetDifferences(string slotUserDataDirectory, string? standardUserDataDirectory)
    {
        if (!TryGetUserDirectories(slotUserDataDirectory, standardUserDataDirectory, out var slotUser, out var standardUser))
        {
            return [];
        }

        var differences = new List<string>();
        var slotPath = Path.Combine(slotUser, SettingsFileName);
        var standardPath = Path.Combine(standardUser, SettingsFileName);
        if (File.Exists(slotPath))
        {
            var slotValues = JsoncObject.ReadRawValues(File.ReadAllText(slotPath));
            var standardValues = File.Exists(standardPath)
                ? JsoncObject.ReadRawValues(File.ReadAllText(standardPath))
                : new Dictionary<string, string>();
            differences.AddRange(slotValues.Keys.Union(standardValues.Keys)
                .Where(key => key != VscodeUserSettings.RestoreWindowsKey)
                .Where(key => !JsoncObject.ValuesEqual(slotValues.GetValueOrDefault(key), standardValues.GetValueOrDefault(key)))
                .Order(StringComparer.Ordinal));

            differences.AddRange(EnumerateWholeFiles(standardUser)
                .Where(relativePath => !File.Exists(Path.Combine(slotUser, relativePath))
                    || Hash(Path.Combine(slotUser, relativePath)) != Hash(Path.Combine(standardUser, relativePath))));
        }

        return differences;
    }

    private static void PullSettings(string slotUserDataDirectory, string slotUser, string standardUser, List<string> applied)
    {
        var slotPath = Path.Combine(slotUser, SettingsFileName);
        var standardPath = Path.Combine(standardUser, SettingsFileName);
        var baselinePath = GetSettingsBaselinePath(slotUserDataDirectory);
        // 基準が無い（この仕組みより前から使っている）場合、どちらが新しい意図か判断できない。
        // 勝手に書き換えず、設定画面で違いを示して利用者に揃えてもらう。
        if (!File.Exists(slotPath)
            || !File.Exists(standardPath)
            || !File.Exists(baselinePath)
            || VscodeUserSettings.SharesInstalledSettingsFile(slotUserDataDirectory, Path.GetDirectoryName(standardUser)))
        {
            return;
        }

        var baselineText = File.ReadAllText(baselinePath);
        var standardText = File.ReadAllText(standardPath);
        if (string.Equals(baselineText, standardText, StringComparison.Ordinal))
        {
            return;
        }

        var slotText = File.ReadAllText(slotPath);
        var baseline = JsoncObject.ReadRawValues(baselineText);
        var standard = JsoncObject.ReadRawValues(standardText);
        var slot = JsoncObject.ReadRawValues(slotText);
        var merged = slotText;
        var keys = new List<string>();
        foreach (var key in baseline.Keys.Union(standard.Keys).Where(key => key != VscodeUserSettings.RestoreWindowsKey))
        {
            var before = baseline.GetValueOrDefault(key);
            var after = standard.GetValueOrDefault(key);
            var current = slot.GetValueOrDefault(key);
            if (JsoncObject.ValuesEqual(before, after)
                || !JsoncObject.ValuesEqual(before, current)
                || JsoncObject.ValuesEqual(after, current))
            {
                continue;
            }

            merged = after is null ? JsoncObject.Remove(merged, key) : JsoncObject.Set(merged, key, after);
            keys.Add(key);
        }

        // パネルで何も変えていなければ、コメントも含めていつもの設定の書き方のまま写す。
        if (keys.Count > 0 && Normalize(slotText) == Normalize(baselineText))
        {
            merged = JsoncObject.Set(
                standardText,
                VscodeUserSettings.RestoreWindowsKey,
                JsonSerializer.Serialize(VscodeUserSettings.RestoreWindowsNone));
        }

        if (!string.Equals(merged, slotText, StringComparison.Ordinal))
        {
            AtomicFile.WriteAllText(slotPath, merged);
        }

        AtomicFile.WriteAllText(baselinePath, standardText);
        applied.AddRange(keys);
    }

    private static void PullWholeFiles(string slotUserDataDirectory, string slotUser, string standardUser, List<string> applied)
    {
        var hashes = ReadHashes(slotUserDataDirectory);
        foreach (var relativePath in EnumerateWholeFiles(standardUser))
        {
            try
            {
                var source = Path.Combine(standardUser, relativePath);
                var target = Path.Combine(slotUser, relativePath);
                var sourceHash = Hash(source);
                var baselineHash = hashes.GetValueOrDefault(relativePath);
                // 無いファイルは写す。ただし一度写したあとパネル側で消したものは、元が変わるまで戻さない。
                var shouldCopy = File.Exists(target)
                    ? baselineHash is not null && baselineHash != sourceHash && Hash(target) == baselineHash
                    : baselineHash != sourceHash;
                if (shouldCopy)
                {
                    CopyFile(source, target);
                    applied.Add(relativePath);
                }

                hashes[relativePath] = sourceHash;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                DiagnosticLog.Write(ex);
            }
        }

        WriteHashes(slotUserDataDirectory, hashes);
    }

    private static IEnumerable<string> EnumerateWholeFiles(string standardUser)
    {
        foreach (var name in WholeFileNames.Where(name => File.Exists(Path.Combine(standardUser, name))))
        {
            yield return name;
        }

        foreach (var directoryName in WholeFileDirectories)
        {
            var directory = Path.Combine(standardUser, directoryName);
            if (!Directory.Exists(directory))
            {
                continue;
            }

            foreach (var path in Directory.EnumerateFiles(directory))
            {
                yield return Path.Combine(directoryName, Path.GetFileName(path));
            }
        }
    }

    private static bool TryGetUserDirectories(
        string slotUserDataDirectory,
        string? standardUserDataDirectory,
        out string slotUser,
        out string standardUser)
    {
        slotUser = Path.Combine(slotUserDataDirectory, "User");
        standardUser = string.IsNullOrWhiteSpace(standardUserDataDirectory)
            ? string.Empty
            : Path.Combine(standardUserDataDirectory, "User");
        return standardUser.Length > 0
            && Directory.Exists(standardUser)
            && !VscodeUserSettings.IsInstalledCodeUserDataDirectory(slotUserDataDirectory)
            && !string.Equals(slotUser, standardUser, StringComparison.OrdinalIgnoreCase);
    }

    private static string Normalize(string text)
    {
        var withoutHubKey = JsoncObject.Remove(text, VscodeUserSettings.RestoreWindowsKey);
        return string.Concat(withoutHubKey.Where(character => !char.IsWhiteSpace(character))).Replace(",}", "}", StringComparison.Ordinal);
    }

    private static string GetSettingsBaselinePath(string slotUserDataDirectory) =>
        Path.Combine(GetBaselineDirectory(slotUserDataDirectory), SettingsFileName);

    private static string GetHashesPath(string slotUserDataDirectory) =>
        Path.Combine(GetBaselineDirectory(slotUserDataDirectory), "files.json");

    private static Dictionary<string, string> ReadHashes(string slotUserDataDirectory)
    {
        try
        {
            var path = GetHashesPath(slotUserDataDirectory);
            var stored = File.Exists(path)
                ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))
                : null;
            return new Dictionary<string, string>(stored ?? [], StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            DiagnosticLog.Write(ex);
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static void WriteHashes(string slotUserDataDirectory, Dictionary<string, string> hashes)
    {
        if (hashes.Count > 0)
        {
            WriteIfChanged(GetHashesPath(slotUserDataDirectory), JsonSerializer.Serialize(hashes));
        }
    }

    private static void WriteIfChanged(string path, string text)
    {
        if (!File.Exists(path) || !string.Equals(File.ReadAllText(path), text, StringComparison.Ordinal))
        {
            AtomicFile.WriteAllText(path, text);
        }
    }

    private static string Hash(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static void CopyFile(string source, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(source, target, overwrite: true);
    }

    private static void BackUp(string path)
    {
        if (File.Exists(path))
        {
            File.Copy(path, path + ".quartet-bak", overwrite: true);
        }
    }
}
