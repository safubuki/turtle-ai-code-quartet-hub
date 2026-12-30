using System.Runtime.InteropServices;

namespace TurtleAIQuartetHub.Panel.Services;

/// <summary>
/// タイトルバー（<c>HTCAPTION</c>）を押しただけで画面が固まるのを防ぎ、ドラッグになってから Windows の移動処理を始める。
/// </summary>
/// <remarks>
/// Windows の既定処理は、タイトルバーが押されるとドラッグかどうかを見極めるために UI スレッドを最大 0.5 秒
/// 止めて待つ。その間はメッセージが 1 つも処理されないため、作業中の光の周回や完了のホタル点滅が止まり、
/// 離した後に先の位置へ飛ぶ（2026-12-30 実測: 509〜520ms の停止）。
/// 押された時点では既定処理へ渡さずマウスだけを捕まえておき、ドラッグとみなす距離を動いたところで
/// 本来の移動処理（画面端へのスナップなども含む）へ引き継ぐ。動かさずに離せば、何も起こさず終わる。
/// </remarks>
internal sealed class CaptionDragStarter
{
    private const int WmNcLButtonDown = 0x00A1;
    private const int WmSysCommand = 0x0112;
    private const int WmMouseMove = 0x0200;
    private const int WmLButtonUp = 0x0202;
    private const int WmCaptureChanged = 0x0215;
    private const int HtCaption = 2;
    private const int MkLButton = 0x0001;
    // SC_MOVE | HTCAPTION。タイトルバーのドラッグとしての移動（既定処理が送るものと同じ）。
    private const int ScMoveByCaption = 0xF010 | HtCaption;
    private const int SmCxDrag = 68;
    private const int SmCyDrag = 69;

    private bool _isPressed;
    private IntPtr _pressPosition;

    /// <summary>ウィンドウプロシージャのフックから呼ぶ。true のときは既定処理へ渡さない。</summary>
    public bool TryHandle(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WmNcLButtonDown && wParam.ToInt64() == HtCaption)
        {
            _pressPosition = lParam;
            _isPressed = true;
            _ = SetCapture(hwnd);
            return true;
        }

        if (!_isPressed)
        {
            return false;
        }

        switch (msg)
        {
            case WmMouseMove:
                if ((wParam.ToInt64() & MkLButton) == 0)
                {
                    // 離した知らせを受け取れなかった（別のウィンドウの上で離れたなど）。押していない状態へ戻す。
                    EndPress();
                }
                else if (HasMovedEnoughToDrag(hwnd, lParam))
                {
                    EndPress();
                    BeginNativeMove(hwnd, lParam);
                }

                return true;
            case WmLButtonUp:
                EndPress();
                return true;
            case WmCaptureChanged:
                _isPressed = false;
                return false;
            default:
                return false;
        }
    }

    private void EndPress()
    {
        // ReleaseCapture が WM_CAPTURECHANGED を送ってくるので、先に下ろしておく。
        _isPressed = false;
        _ = ReleaseCapture();
    }

    private bool HasMovedEnoughToDrag(IntPtr hwnd, IntPtr clientPosition)
    {
        var current = ToPoint(clientPosition);
        _ = ClientToScreen(hwnd, ref current);
        var pressed = ToPoint(_pressPosition);
        return Math.Abs(current.X - pressed.X) >= GetSystemMetrics(SmCxDrag)
            || Math.Abs(current.Y - pressed.Y) >= GetSystemMetrics(SmCyDrag);
    }

    // 移動処理は、始まってから最初のマウス移動が届くまで同じ 0.5 秒の待ちに入る。そのため移動の開始と今のマウス移動を
    // 続けて積み、開始した直後に次の移動が届くようにして待ちをなくす。この場で SendMessage すると、積んだ移動では
    // 待ちが終わらない（実測 510ms。積む形なら 1〜3ms）。マウスを捕まえたままだと移動が始まらないので、先に放しておく。
    private void BeginNativeMove(IntPtr hwnd, IntPtr clientPosition)
    {
        _ = PostMessage(hwnd, WmSysCommand, ScMoveByCaption, _pressPosition);
        _ = PostMessage(hwnd, WmMouseMove, MkLButton, clientPosition);
    }

    // 左や上にあるディスプレイでは座標が負になるため、符号付き 16bit として取り出す。
    private static POINT ToPoint(IntPtr position)
    {
        var value = position.ToInt64();
        return new POINT { X = (short)(value & 0xFFFF), Y = (short)((value >> 16) & 0xFFFF) };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SetCapture(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
}
