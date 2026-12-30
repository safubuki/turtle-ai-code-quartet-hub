using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using TurtleAIQuartetHub.Panel.Services;

// パネルをクリックした瞬間に UI スレッドが止まり、作業中の光の周回や完了の点滅が固まる不具合（2026-12-30）の回帰を確認する。
internal static class ClickStallTests
{
    public const int Count = 8;

    private const int WmNcLButtonDown = 0x00A1;
    private const int WmSysCommand = 0x0112;
    private const int WmMouseMove = 0x0200;
    private const int WmLButtonUp = 0x0202;
    private const int HtCaption = 2;
    private const int HtClose = 20;

    public static void Run(List<string> failures)
    {
        RunOnStaThread(() => VerifyCaptionPress(failures));
        VerifyWiring(failures);
    }

    private static void VerifyCaptionPress(List<string> failures)
    {
        // 表示しないウィンドウへメッセージを直接送る。実際のマウスや前面のウィンドウには触れない。
        using var source = new HwndSource(new HwndSourceParameters("ClickStallTests") { Width = 400, Height = 300, WindowStyle = unchecked((int)0x80000000) });
        var hwnd = source.Handle;
        var starter = new CaptionDragStarter();
        source.AddHook((IntPtr window, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
        {
            handled = starter.TryHandle(window, msg, wParam, lParam);
            return IntPtr.Zero;
        });

        foreach (var (label, x, y) in new[] { ("通常", 200, 15), ("座標が負のディスプレイ", -1500, -300) })
        {
            _ = SetWindowPos(hwnd, IntPtr.Zero, x - 100, y - 15, 0, 0, 0x0001 | 0x0004 | 0x0010);

            var startedAt = Stopwatch.GetTimestamp();
            _ = SendMessage(hwnd, WmNcLButtonDown, HtCaption, Pack(x, y));
            var elapsed = Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
            Check(
                failures,
                $"タイトルバー({label}): 押しても Windows の 0.5 秒の待ちに入らない",
                elapsed < 250 && GetCapture() == hwnd && TakePosted(hwnd, WmSysCommand) is null,
                $"elapsed={elapsed:F0}ms, captured={GetCapture() == hwnd}");

            _ = SendMessage(hwnd, WmMouseMove, 1, Pack(101, 16));
            var movedByJitter = TakePosted(hwnd, WmSysCommand) is not null;
            _ = SendMessage(hwnd, WmLButtonUp, 0, Pack(101, 16));
            Check(
                failures,
                $"タイトルバー({label}): わずかな手ぶれでは移動を始めず、離すとマウスを放す",
                !movedByJitter && GetCapture() == IntPtr.Zero && TakePosted(hwnd, WmSysCommand) is null,
                $"movedByJitter={movedByJitter}, capture={GetCapture()}");

            _ = SendMessage(hwnd, WmNcLButtonDown, HtCaption, Pack(x, y));
            _ = SendMessage(hwnd, WmMouseMove, 1, Pack(130, 35));
            var command = TakePosted(hwnd, WmSysCommand);
            var move = TakePosted(hwnd, WmMouseMove);
            Check(
                failures,
                $"タイトルバー({label}): ドラッグになったら移動の開始とマウス移動を続けて積み、待たずに動き出す",
                command == (0xF012, Pack(x, y)) && move is not null && GetCapture() == IntPtr.Zero,
                $"command={command}, move={move}, capture={GetCapture()}");
        }

        Check(
            failures,
            "タイトルバー: タイトルバー以外の押下と、押していないときのマウス移動は横取りしない",
            !starter.TryHandle(hwnd, WmNcLButtonDown, HtClose, 0) && !starter.TryHandle(hwnd, WmMouseMove, 0, 0),
            "handled");
    }

    private static void VerifyWiring(List<string> failures)
    {
        var panel = Path.Combine(FindRepoRoot(), "src", "TurtleAIQuartetHub.Panel");
        var mainWindow = File.ReadAllText(Path.Combine(panel, "MainWindow.xaml.cs"));
        var jumpList = File.ReadAllText(Path.Combine(panel, "Services", "TaskbarJumpListService.cs"));
        Check(
            failures,
            "統合: 本体が CaptionDragStarter と名前表示の準備を使い、ジャンプリストを UI スレッド外で 1 回だけ反映する",
            mainWindow.Contains("_captionDragStarter.TryHandle(", StringComparison.Ordinal)
            && mainWindow.Contains("_focusNameOverlay.WarmUp()", StringComparison.Ordinal)
            && jumpList.Contains("ApplyInBackground(jumpList, signature);", StringComparison.Ordinal)
            && !jumpList.Contains("JumpList.SetJumpList(", StringComparison.Ordinal),
            "wiring missing");
    }

    private static IntPtr Pack(int x, int y) => ((y & 0xFFFF) << 16) | (x & 0xFFFF);

    private static (IntPtr WParam, IntPtr LParam)? TakePosted(IntPtr hwnd, int message) =>
        PeekMessage(out var msg, hwnd, message, message, 1) ? (msg.wParam, msg.lParam) : null;

    private static void Check(List<string> failures, string name, bool condition, string detail)
    {
        if (!condition)
        {
            failures.Add($"{name}: {detail}");
        }
    }

    private static string FindRepoRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "TurtleAIQuartetHub.sln")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("TurtleAIQuartetHub.sln");
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (captured is not null)
        {
            throw new InvalidOperationException("ClickStallTests", captured);
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool PeekMessage(out MSG lpMsg, IntPtr hWnd, int min, int max, int remove);

    [DllImport("user32.dll")]
    private static extern IntPtr GetCapture();

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
