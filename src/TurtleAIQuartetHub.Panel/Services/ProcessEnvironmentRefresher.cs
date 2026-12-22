using System.Collections;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace TurtleAIQuartetHub.Panel.Services;

/// <summary>
/// ハブから起動するアプリへ、エクスプローラーやスタートメニューから開いたときと同じ環境変数を渡す。
///
/// 子プロセスはハブの環境変数を引き継ぐ。ハブは長く起動したままなので、起動後に PATH などを変えたり
/// ツールを入れたりしても、ハブから開いた VS Code だけが古い値のままになっていた。
/// また、ハブを VS Code のターミナルから起動すると、その VS Code 専用の変数まで伝わっていた。
/// 起動の直前にハブ自身の環境変数を Windows の現在値へ合わせる（エクスプローラーと同じ考え方）。
/// </summary>
internal static class ProcessEnvironmentRefresher
{
    private static readonly object Gate = new();

    // 親の VS Code / Electron / AI CLI が、自分の子だけに渡す変数。Windows の設定に無ければ引き継がない。
    private static readonly string[] LeakedPrefixes = ["VSCODE_", "ELECTRON_", "CLAUDE_CODE_", "TERM_PROGRAM"];
    private static readonly HashSet<string> LeakedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CLAUDECODE", "CHROME_CRASHPAD_PIPE_NAME", "NODE_OPTIONS", "GIT_ASKPASS"
    };

    private static IReadOnlyDictionary<string, string>? _previous;

    public static void Refresh()
    {
        lock (Gate)
        {
            try
            {
                var latest = ReadUserEnvironment();
                if (latest is null || latest.Count == 0)
                {
                    return;
                }

                var current = Environment.GetEnvironmentVariables()
                    .Cast<DictionaryEntry>()
                    .ToDictionary(entry => (string)entry.Key, entry => (string?)entry.Value ?? string.Empty, StringComparer.OrdinalIgnoreCase);
                var changes = ComputeChanges(current, latest, _previous);
                foreach (var (name, value) in changes)
                {
                    Environment.SetEnvironmentVariable(name, value);
                }

                _previous = latest;
                if (changes.Count > 0)
                {
                    // 値には認証情報が入り得るので、名前だけを残す。
                    DiagnosticLog.Write($"Refreshed environment for launched apps: {string.Join(", ", changes.Keys.Order(StringComparer.OrdinalIgnoreCase))}");
                }
            }
            catch (Exception ex)
            {
                // 更新できなくても、これまでどおりハブの環境変数で起動できる。
                DiagnosticLog.Write(ex);
            }
        }
    }

    /// <summary>変更すべき変数。値が null のものは削除を表す。</summary>
    internal static IReadOnlyDictionary<string, string?> ComputeChanges(
        IReadOnlyDictionary<string, string> current,
        IReadOnlyDictionary<string, string> latest,
        IReadOnlyDictionary<string, string>? previous)
    {
        var changes = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in latest)
        {
            if (!current.TryGetValue(name, out var existing) || !string.Equals(existing, value, StringComparison.Ordinal))
            {
                changes[name] = value;
            }
        }

        foreach (var name in current.Keys.Where(name => !latest.ContainsKey(name)))
        {
            // 前回は Windows の設定にあって今は無いもの（利用者が消した変数）と、親アプリから漏れたもの。
            if (previous?.ContainsKey(name) == true
                || LeakedNames.Contains(name)
                || LeakedPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            {
                changes[name] = null;
            }
        }

        return changes;
    }

    internal static IReadOnlyDictionary<string, string>? ReadUserEnvironment()
    {
        using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query | TokenAccessLevels.Duplicate);
        if (!CreateEnvironmentBlock(out var block, identity.Token, inherit: false))
        {
            DiagnosticLog.Write(LogLevel.Warn, $"CreateEnvironmentBlock failed: {Marshal.GetLastWin32Error()}.");
            return null;
        }

        try
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var pointer = block; ;)
            {
                var entry = Marshal.PtrToStringUni(pointer);
                if (string.IsNullOrEmpty(entry))
                {
                    return values;
                }

                pointer += (entry.Length + 1) * sizeof(char);
                var separator = entry.IndexOf('=', 1);
                if (separator > 0 && entry[0] != '=')
                {
                    values[entry[..separator]] = entry[(separator + 1)..];
                }
            }
        }
        finally
        {
            DestroyEnvironmentBlock(block);
        }
    }

    [DllImport("userenv.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateEnvironmentBlock(out IntPtr environment, IntPtr token, [MarshalAs(UnmanagedType.Bool)] bool inherit);

    [DllImport("userenv.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyEnvironmentBlock(IntPtr environment);
}
