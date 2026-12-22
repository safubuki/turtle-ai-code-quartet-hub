using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using TurtleAIQuartetHub.Panel.Models;

namespace TurtleAIQuartetHub.Panel.Services;

/// <summary>
/// ウィンドウをすべて閉じたのに裏で残っている VS Code を見分ける。
/// 残ったプロセスは実行ファイルを掴み続けるため、VS Code の更新が失敗する原因になる。
/// 使用中の窓に属するプロセスは対象に含めず、迷うものは「使用中」とみなす。
/// </summary>
internal static class VscodeLingeringProcesses
{
    // 起動直後は、窓を描く前のプロセスが「窓なし」に見える。
    internal static readonly TimeSpan StartupGrace = TimeSpan.FromSeconds(60);

    // これらから直接起動された窓なしの VS Code は、code --wait などのコマンドとして使われている。
    private static readonly HashSet<string> CommandHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd", "powershell", "pwsh", "bash", "sh", "zsh", "git", "node", "windowsterminal", "openconsole", "conhost", "wsl"
    };

    internal readonly record struct ProcessNode(int ParentProcessId, string Name);

    public static IReadOnlySet<int> Find(IReadOnlyList<VscodeProcessInfo> vscodeProcesses)
    {
        return vscodeProcesses.Count == 0
            ? new HashSet<int>()
            : Classify(vscodeProcesses, SnapshotProcesses(), GetWindowOwnerProcessIds(), DateTime.UtcNow);
    }

    internal static IReadOnlySet<int> Classify(
        IReadOnlyList<VscodeProcessInfo> vscodeProcesses,
        IReadOnlyDictionary<int, ProcessNode> processes,
        IReadOnlySet<int> windowOwners,
        DateTime nowUtc)
    {
        var byId = vscodeProcesses.ToDictionary(process => process.ProcessId);
        return vscodeProcesses
            .GroupBy(process => FindRoot(process, byId, processes))
            .Where(family =>
                !family.Any(process => windowOwners.Contains(process.ProcessId))
                && family.All(process => nowUtc - process.StartTimeUtc >= StartupGrace)
                && !IsStartedByCommand(family.Key, processes))
            .SelectMany(family => family.Select(process => process.ProcessId))
            .ToHashSet();
    }

    // 間に cmd などを挟んでいても、最も上にある VS Code までたどる。
    private static int FindRoot(
        VscodeProcessInfo process,
        IReadOnlyDictionary<int, VscodeProcessInfo> vscode,
        IReadOnlyDictionary<int, ProcessNode> processes)
    {
        var root = process;
        var visited = new HashSet<int> { process.ProcessId };
        var current = process.ProcessId;
        while (processes.TryGetValue(current, out var node) && node.ParentProcessId > 0 && visited.Add(node.ParentProcessId))
        {
            current = node.ParentProcessId;
            if (vscode.TryGetValue(current, out var ancestor))
            {
                // 親の番号が、終了後に別のプロセスへ使い回されている場合は親ではない。
                if (ancestor.StartTimeUtc > root.StartTimeUtc)
                {
                    break;
                }

                root = ancestor;
            }
        }

        return root.ProcessId;
    }

    private static bool IsStartedByCommand(int rootProcessId, IReadOnlyDictionary<int, ProcessNode> processes)
    {
        return processes.TryGetValue(rootProcessId, out var root)
            && processes.TryGetValue(root.ParentProcessId, out var parent)
            && CommandHosts.Contains(parent.Name);
    }

    internal static IReadOnlyDictionary<int, ProcessNode> SnapshotProcesses()
    {
        var nodes = new Dictionary<int, ProcessNode>();
        var snapshot = CreateToolhelp32Snapshot(0x2, 0);
        if (snapshot == new IntPtr(-1))
        {
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }

        try
        {
            var entry = new ProcessEntry32 { Size = (uint)Marshal.SizeOf<ProcessEntry32>() };
            for (var found = Process32First(snapshot, ref entry); found; found = Process32Next(snapshot, ref entry))
            {
                nodes[(int)entry.ProcessId] = new ProcessNode(
                    (int)entry.ParentProcessId,
                    System.IO.Path.GetFileNameWithoutExtension(entry.ExeFile));
            }
        }
        finally
        {
            CloseHandle(snapshot);
        }

        return nodes;
    }

    // ハブの「非表示」で隠した窓も使用中として数えるため、可視かどうかは見ない。
    private static IReadOnlySet<int> GetWindowOwnerProcessIds()
    {
        var owners = new HashSet<int>();
        EnumWindows((handle, parameter) =>
        {
            if (GetWindowTextLength(handle) > 0)
            {
                var className = new StringBuilder(64);
                _ = GetClassName(handle, className, className.Capacity);
                if (className.ToString().StartsWith("Chrome_WidgetWin", StringComparison.Ordinal))
                {
                    _ = GetWindowThreadProcessId(handle, out var processId);
                    owners.Add((int)processId);
                }
            }

            return true;
        }, IntPtr.Zero);
        return owners;
    }

    private delegate bool EnumWindowsProc(IntPtr handle, IntPtr parameter);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public IntPtr DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int BasePriority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string ExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32First(IntPtr snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32NextW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLength(IntPtr handle);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr handle, StringBuilder className, int capacity);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);
}
