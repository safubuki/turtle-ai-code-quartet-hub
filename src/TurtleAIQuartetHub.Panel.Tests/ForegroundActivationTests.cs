using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using TurtleAIQuartetHub.Panel.Services;

// ブラウザ等の外部アプリ前面時・極小表示（WS_EX_NOACTIVATE）から呼び出した場合でも、
// フォアグラウンドロックによるタスクバー点滅や背面残留を起こさず確実に前面化できることを検証する。
// あわせて、前面化で対象（VS Code）の入力キューへ AttachThreadInput しないことを検証する。
// 結合すると VS Code 側の IME が壊れ、日本語の変換中文字列がチャット欄ではなく画面左上の別枠に出る。
internal static class ForegroundActivationTests
{
    public const int Count = 6;

    // テスト自身を「最後の入力を注入した別プロセス」として起動するときの引数（Program.cs が解釈する）。
    public const string NoOpInputHelperArgument = "--foreground-test-inject-noop-input";
    private const uint INPUT_MOUSE = 0;

    private const int WS_OVERLAPPEDWINDOW = 0x00CF0000;
    private const int WS_VISIBLE = 0x10000000;
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const uint LWA_ALPHA = 0x00000002;
    private const uint WM_CLOSE = 0x0010;
    private const uint WM_DESTROY = 0x0002;
    private const uint WM_QUIT = 0x0012;
    private const int SW_MINIMIZE = 6;

    public static async Task RunAsync(List<string> failures)
    {
        await RunCaseAsync("無効ハンドルでは TryActivateForegroundWindow / StopWindowFlashing が安全に false を返す", TestInvalidHandlesReturnFalseAsync, failures);
        await RunCaseAsync("別スレッドの外部窓より背後に置かれた対象窓を TryActivateForegroundWindow で前面へ引き出せる", TestBehindExternalWindowBroughtAboveAsync, failures);
        await RunCaseAsync("最小化状態の対象窓を TryActivateForegroundWindow で復元して前面へ出せる", TestMinimizedWindowRestoredAndActivatedAsync, failures);
        await RunCaseAsync("FocusMaximizedOnMonitorAsync で背後窓を最大化し外部窓より前面へ出せる", TestFocusMaximizedOnMonitorBringsAboveExternalAsync, failures);
        await RunCaseAsync("フォアグラウンドロック中でも入力キューを結合せずに（空入力の SendInput で）前面化できる", TestForegroundLockRecoveredWithoutAttachingInputAsync, failures);
        await RunCaseAsync("ソース構成：全フォーカス経路が TryActivateForegroundWindow・点滅停止・4画面前面突破を備え、IME を壊す AttachThreadInput を使わない", TestSourceGuardsAsync, failures);
    }

    // 補助プロセスとして起動されたときの本体。空のマウス入力を 1 件注入して終了する。
    public static int InjectNoOpInputAsHelperProcess()
    {
        var inputs = new INPUT[1];
        inputs[0].type = INPUT_MOUSE;
        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) == (uint)inputs.Length ? 0 : 2;
    }

    // 別プロセスに「最後の入力」を注入させてこのプロセスのフォアグラウンド権限を失わせ、
    // 素の SetForegroundWindow が拒否される状態（ブラウザ操作中・極小表示から押した状態と同じ）を作る。
    // その状態でも TryActivateForegroundWindow が対象を前面化できることを確認する。
    // 前面ウィンドウが無い・自プロセスが前面・ロックが掛からない環境（CI 等）では前提を作れないので検証しない。
    private static async Task TestForegroundLockRecoveredWithoutAttachingInputAsync()
    {
        var originalForeground = GetForegroundWindow();
        if (originalForeground == IntPtr.Zero || IsOwnProcessWindow(originalForeground))
        {
            return;
        }

        var arranger = new WindowArranger();
        using var target = new IsolatedTestWindow("ForegroundLockedTarget", 100, 100, 300, 200);
        try
        {
            // 検証窓の生成時に前面を取ってしまった環境では、利用者の元の前面ウィンドウへ戻してから始める。
            if (GetForegroundWindow() != originalForeground)
            {
                _ = arranger.TryActivateForegroundWindow(originalForeground);
                if (GetForegroundWindow() != originalForeground)
                {
                    return;
                }
            }

            if (!await RunNoOpInputHelperProcessAsync())
            {
                return;
            }

            // 前提：素の SetForegroundWindow は拒否される（＝旧実装が AttachThreadInput へ進んでいた状態）。
            if (SetForegroundWindow(target.Handle) || GetForegroundWindow() == target.Handle)
            {
                return;
            }

            if (!arranger.TryActivateForegroundWindow(target.Handle))
            {
                throw new InvalidOperationException("フォアグラウンドロック中に TryActivateForegroundWindow が false を返しました。");
            }

            if (GetForegroundWindow() != target.Handle)
            {
                throw new InvalidOperationException("フォアグラウンドロック中に対象窓が前面（アクティブ）になりませんでした。");
            }
        }
        finally
        {
            // 利用者の作業中ウィンドウへ前面を返す。
            if (IsWindow(originalForeground) && GetForegroundWindow() != originalForeground)
            {
                _ = arranger.TryActivateForegroundWindow(originalForeground);
            }
        }
    }

    private static async Task<bool> RunNoOpInputHelperProcessAsync()
    {
        var processPath = Environment.ProcessPath;
        if (string.IsNullOrEmpty(processPath))
        {
            return false;
        }

        var startInfo = new ProcessStartInfo(processPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        // `dotnet xxx.dll` で起動されている場合は dll を先頭引数に渡す。
        if (string.Equals(Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            startInfo.ArgumentList.Add(typeof(ForegroundActivationTests).Assembly.Location);
        }

        startInfo.ArgumentList.Add(NoOpInputHelperArgument);
        using var helper = Process.Start(startInfo);
        if (helper is null)
        {
            return false;
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            await helper.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            helper.Kill();
            return false;
        }

        return helper.ExitCode == 0;
    }

    private static bool IsOwnProcessWindow(IntPtr handle)
    {
        _ = GetWindowThreadProcessId(handle, out var processId);
        return processId == (uint)Environment.ProcessId;
    }

    private static async Task RunCaseAsync(string name, Func<Task> check, List<string> failures)
    {
        try
        {
            await check();
        }
        catch (Exception ex)
        {
            failures.Add($"フォアグラウンド前面化・ロック突破 [{name}]: {ex.Message}");
        }
    }

    private static Task TestInvalidHandlesReturnFalseAsync()
    {
        var arranger = new WindowArranger();
        if (arranger.TryActivateForegroundWindow(IntPtr.Zero))
        {
            throw new InvalidOperationException("IntPtr.Zero で true が返りました。");
        }

        if (arranger.StopWindowFlashing(IntPtr.Zero))
        {
            throw new InvalidOperationException("IntPtr.Zero で StopWindowFlashing が true を返りました。");
        }

        return Task.CompletedTask;
    }

    private static async Task TestBehindExternalWindowBroughtAboveAsync()
    {
        var arranger = new WindowArranger();
        using var target = new IsolatedTestWindow("Target", 40, 40, 320, 220);
        using var external = new IsolatedTestWindow("ExternalBrowser", 40, 40, 320, 220);

        // 擬似ブラウザ（external）を対象（target）より上に置く。
        arranger.PlaceDirectlyBehind(target.Handle, external.Handle);
        await WaitUntilAsync(() => arranger.IsAbove(external.Handle, target.Handle), 300);
        if (!arranger.IsAbove(external.Handle, target.Handle))
        {
            throw new InvalidOperationException("事前条件（external > target）を整えられませんでした。");
        }

        _ = arranger.TryActivateForegroundWindow(target.Handle);
        await WaitUntilAsync(() => arranger.IsAbove(target.Handle, external.Handle), 500);
        if (!arranger.IsAbove(target.Handle, external.Handle))
        {
            throw new InvalidOperationException("TryActivateForegroundWindow 後も target が external より上へ出ていません。");
        }
    }

    private static async Task TestMinimizedWindowRestoredAndActivatedAsync()
    {
        var arranger = new WindowArranger();
        using var target = new IsolatedTestWindow("MinimizedTarget", 60, 60, 300, 200);

        _ = ShowWindowAsync(target.Handle, SW_MINIMIZE);
        await WaitUntilAsync(() => arranger.IsMinimized(target.Handle), 400);
        if (!arranger.IsMinimized(target.Handle))
        {
            throw new InvalidOperationException("事前条件（最小化）を整えられませんでした。");
        }

        _ = arranger.TryActivateForegroundWindow(target.Handle);
        await WaitUntilAsync(() => !arranger.IsMinimized(target.Handle), 600);
        if (arranger.IsMinimized(target.Handle))
        {
            throw new InvalidOperationException("TryActivateForegroundWindow 後も最小化のままです。");
        }
    }

    private static async Task TestFocusMaximizedOnMonitorBringsAboveExternalAsync()
    {
        var arranger = new WindowArranger();
        using var target = new IsolatedTestWindow("MaxTarget", 80, 80, 320, 220);
        using var external = new IsolatedTestWindow("ExternalCover", 80, 80, 320, 220);

        arranger.PlaceDirectlyBehind(target.Handle, external.Handle);
        await WaitUntilAsync(() => arranger.IsAbove(external.Handle, target.Handle), 300);

        var ok = await arranger.FocusMaximizedOnMonitorAsync(target.Handle, 0);
        if (!ok)
        {
            throw new InvalidOperationException("FocusMaximizedOnMonitorAsync が false を返しました。");
        }

        await WaitUntilAsync(() => IsZoomed(target.Handle) && arranger.IsAbove(target.Handle, external.Handle), 500);
        if (!IsZoomed(target.Handle))
        {
            throw new InvalidOperationException("対象ウィンドウが最大化されていません。");
        }

        if (!arranger.IsAbove(target.Handle, external.Handle))
        {
            throw new InvalidOperationException("最大化後も対象ウィンドウが external より前面に出ていません。");
        }
    }

    private static Task TestSourceGuardsAsync()
    {
        var repoRoot = FindRepoRoot();
        var arrangerText = File.ReadAllText(Path.Combine(repoRoot, "src", "TurtleAIQuartetHub.Panel", "Services", "WindowArranger.cs"));
        var mainWindowText = File.ReadAllText(Path.Combine(repoRoot, "src", "TurtleAIQuartetHub.Panel", "MainWindow.xaml.cs"));

        var requiredArrangerTokens = new[]
        {
            "public bool TryActivateForegroundWindow(",
            "AllowSetForegroundWindow(",
            "SendInput(",
            "FlashWindowEx(",
            "FLASHW_STOP",
            "StopWindowFlashing("
        };
        foreach (var token in requiredArrangerTokens)
        {
            if (!arrangerText.Contains(token, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"WindowArranger.cs に必須要素 '{token}' が見つかりません。");
            }
        }

        var requiredMainTokens = new[]
        {
            "TryActivateForegroundWindow(",
            "HasAnyManagedSlotObscuredByExternalWindow()",
            "EnsureManagedTilesAboveExternalWindows()",
            "IsSelfOrChild(source, SlotCliPickerPopup.Child)",
            "IsSelfOrChild(source, StandardAiAppsPopup.Child)"
        };
        foreach (var token in requiredMainTokens)
        {
            if (!mainWindowText.Contains(token, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"MainWindow.xaml.cs に必須要素 '{token}' が見つかりません。");
            }
        }

        // AttachThreadInput で VS Code の入力キューと結合すると、VS Code 側の IME（TSF）の関連付けが外れ、
        // 日本語の変換中文字列がチャット欄ではなく画面左上の別枠に出る。パネルのどこからも呼ばせない。
        var attachThreadInputCall = new Regex(@"\bAttachThreadInput\s*\(", RegexOptions.CultureInvariant);
        var panelSourceRoot = Path.Combine(repoRoot, "src", "TurtleAIQuartetHub.Panel");
        foreach (var file in Directory.EnumerateFiles(panelSourceRoot, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(panelSourceRoot, file);
            if (relative.StartsWith("obj" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || relative.StartsWith("bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (attachThreadInputCall.IsMatch(File.ReadAllText(file)))
            {
                throw new InvalidOperationException(
                    $"{relative} が AttachThreadInput を呼んでいます。VS Code の IME（日本語入力）が画面左上の別枠になる不具合が再発します。");
            }
        }

        return Task.CompletedTask;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "TurtleAIQuartetHub.Panel", "Services", "WindowArranger.cs")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("リポジトリルートを検出できませんでした。");
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, int timeoutMs)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromMilliseconds(timeoutMs);
        while (!predicate() && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(12);
        }
    }

    // 各検証窓を別スレッド上に作成し、他スレッド／他プロセス相当の非同期メッセージキュー環境を再現する。
    // ManualMinimizeFocusSwitchTests からも使う。
    internal sealed class IsolatedTestWindow : IDisposable
    {
        private readonly Thread _thread;
        private readonly ManualResetEventSlim _ready = new(false);
        private WndProc? _wndProc;
        private Exception? _initException;

        public IntPtr Handle { get; private set; }

        public IsolatedTestWindow(string title, int x, int y, int width, int height)
        {
            _thread = new Thread(() => RunLoop(title, x, y, width, height)) { IsBackground = true };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            if (!_ready.Wait(TimeSpan.FromSeconds(5)))
            {
                throw new TimeoutException($"検証ウィンドウ '{title}' の生成がタイムアウトしました。");
            }

            if (_initException is not null)
            {
                throw _initException;
            }
        }

        private void RunLoop(string title, int x, int y, int width, int height)
        {
            var className = $"TurtleForegroundTest_{Guid.NewGuid():N}";
            try
            {
                _wndProc = WindowProc;
                var hInstance = GetModuleHandle(null);
                var wc = new WNDCLASSEXW
                {
                    cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                    lpfnWndProc = _wndProc,
                    hInstance = hInstance,
                    lpszClassName = className
                };
                if (RegisterClassExW(ref wc) == 0)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                }

                // 視覚的に画面を邪魔しない透明・クリックスルー・ツールウィンドウとして生成する。
                var exStyle = WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW;
                Handle = CreateWindowExW(
                    exStyle,
                    className,
                    title,
                    WS_OVERLAPPEDWINDOW | WS_VISIBLE,
                    x,
                    y,
                    width,
                    height,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    hInstance,
                    IntPtr.Zero);
                if (Handle == IntPtr.Zero)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                }

                _ = SetLayeredWindowAttributes(Handle, 0, 1, LWA_ALPHA);
                _ready.Set();

                while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
                {
                    _ = TranslateMessage(ref msg);
                    _ = DispatchMessageW(ref msg);
                }
            }
            catch (Exception ex)
            {
                _initException = ex;
                _ready.Set();
            }
            finally
            {
                _ = UnregisterClassW(className, GetModuleHandle(null));
            }
        }

        private static IntPtr WindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == WM_DESTROY)
            {
                PostQuitMessage(0);
                return IntPtr.Zero;
            }

            return DefWindowProcW(hWnd, msg, wParam, lParam);
        }

        public void Dispose()
        {
            if (Handle != IntPtr.Zero)
            {
                _ = PostMessage(Handle, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            }

            _thread.Join(TimeSpan.FromSeconds(2));
            _ready.Dispose();
        }
    }

    private delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public WndProc lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool UnregisterClassW(string lpClassName, IntPtr hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        int dwExStyle, string lpClassName, string lpWindowName, int dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessageW(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int nExitCode);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, [In] INPUT[] pInputs, int cbSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public MOUSEINPUT mi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }
}
