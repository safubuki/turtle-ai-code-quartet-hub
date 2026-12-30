using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace TurtleAIQuartetHub.Panel.Services;

// フォーカスしたスロットの名前を、そのスロットが最大化される対象ディスプレイの中央へ
// フワッと出して数秒で消すためのオーバーレイ。クリックスルー・非アクティブ・最前面で、
// 下の作業ウィンドウの操作も Alt+Tab の並びも一切邪魔しない。
// 表示中に別フォーカスへ切り替われば Show が後勝ちで差し替え、解除されれば Hide で即消す。
public sealed class FocusNameOverlay
{
    private static readonly TimeSpan FadeInDuration = TimeSpan.FromMilliseconds(160);
    private static readonly TimeSpan HoldDuration = TimeSpan.FromMilliseconds(2000);
    private static readonly TimeSpan FadeOutDuration = TimeSpan.FromMilliseconds(650);
    private static readonly TimeSpan FadeOutOnHideDuration = TimeSpan.FromMilliseconds(320);

    // カード出現時の初期オフセット（下から持ち上げる量）。初期 RenderTransform と揃える。
    private const double StartOffsetY = 10.0;

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_LAYERED = 0x00080000;

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_NOZORDER = 0x0004;

    private static readonly IntPtr HWND_TOPMOST = new(-1);

    private readonly WindowArranger _windowArranger;

    private OverlayWindow? _window;
    private TextBlock? _slotLabelText;
    private TextBlock? _titleText;
    private TextBlock? _appNameText;
    private Border? _card;
    private Storyboard? _activeStoryboard;

    // Show/Hide のたびに増やす世代トークン。アニメ完了ハンドラ（Storyboard.Stop でも
    // 発火する）は、登録時の世代と現在の世代が一致するときだけ後始末する。これにより
    // 「前のフォーカスのアニメ完了が、今出したばかりのカードを消す」誤発火を断つ。
    private int _generation;

    public FocusNameOverlay(WindowArranger windowArranger)
    {
        _windowArranger = windowArranger;
    }

    // 表示中のオーバーレイ窓のハンドル。背面復元の一時シールド中に、
    // フォーカス名カードがフォーカス窓の後ろへ隠れないよう前面維持に使う。
    public IntPtr Handle => _window is not null && _window.Visibility == Visibility.Visible
        ? new WindowInteropHelper(_window).Handle
        : IntPtr.Zero;

    // 最初の表示だけは窓・文字・影・アニメーションの準備で UI スレッドが 0.2 秒ほど止まり、カードを押した瞬間に
    // 光の周回や点滅が固まる。起動後の手が空いたときに、本番と同じ表示を一度通して済ませておく。
    // 描画される前に同じ呼び出しの中で閉じ、カードも不透明度 0 のままなので、画面には何も見えない。
    public void WarmUp()
    {
        if (_window is not null)
        {
            return;
        }

        Show("パネル A", "Quartet", "VS Code", monitorIndex: 0);
        HideImmediate();
    }

    // スロット名（パネルD）・タイトル・アプリ名の 3 行を、monitorIndex（GetSlotMonitorIndex の
    // 正規化済みインデックス）の作業領域中央へ出す。極小表示などで avoidRectScreenPx が指定され、
    // 同じディスプレイ上に重なる場合は被らないよう下側（下に空きが無ければ上側）へ配置する。
    public void Show(string slotLabel, string title, string appName, int monitorIndex, Rect? avoidRectScreenPx = null)
    {
        EnsureWindow();
        if (_window is null || _card is null
            || _slotLabelText is null || _titleText is null || _appNameText is null)
        {
            return;
        }

        _slotLabelText.Text = slotLabel;
        _titleText.Text = title;
        _appNameText.Text = appName;
        _slotLabelText.Visibility = string.IsNullOrWhiteSpace(slotLabel) ? Visibility.Collapsed : Visibility.Visible;
        _titleText.Visibility = string.IsNullOrWhiteSpace(title) ? Visibility.Collapsed : Visibility.Visible;
        _appNameText.Visibility = string.IsNullOrWhiteSpace(appName) ? Visibility.Collapsed : Visibility.Visible;

        // 走っているアニメ（前フォーカスの表示・保持・消えかけ、または Hide の解除フェード）を
        // 止め、いま画面に見えている Opacity / Y を確定させる。ここで現在値を起点にできるので、
        // 連続切り替えでもカードを一度 0 に飛ばさず滑らかに繋げる。
        StopActiveAnimation();
        var startOpacity = _card.Opacity;
        var startY = (_card.RenderTransform as TranslateTransform)?.Y ?? StartOffsetY;

        // 表示の瞬間に左上の既定位置でカードが一瞬見えてチラつくのを防ぐため、
        // Show() する前にハンドルを確保してレイアウトを測り、対象ディスプレイ上の
        // 配置先を確定させてから可視化する。
        var positioned = PositionOnMonitor(monitorIndex, avoidRectScreenPx);
        _window.Show();
        // ハンドルが取れずに事前配置できなかった場合のみ、表示後に測り直して配置する。
        if (!positioned)
        {
            PositionOnMonitor(monitorIndex, avoidRectScreenPx);
        }

        var storyboard = new Storyboard();

        // フェードイン量は「今どこから始めるか」で決める。すでに見えている途中から
        // 呼ばれたら残り時間だけで 1.0 へ詰める（カクつき防止）。
        var fadeInTime = TimeSpan.FromMilliseconds(FadeInDuration.TotalMilliseconds * (1.0 - startOpacity));

        var fade = new DoubleAnimationUsingKeyFrames();
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(startOpacity, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        fade.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(fadeInTime))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
        });
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(fadeInTime + HoldDuration)));
        // 消えるときは緩やかに入って緩やかに抜ける S 字カーブで、ふわっと溶けるように消す。
        fade.KeyFrames.Add(new EasingDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(fadeInTime + HoldDuration + FadeOutDuration))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
        });
        Storyboard.SetTarget(fade, _card);
        Storyboard.SetTargetProperty(fade, new PropertyPath(UIElement.OpacityProperty));
        storyboard.Children.Add(fade);

        // 出るときは少し下から持ち上げ、消えるときはそのまま少し上へ抜けて余韻を出す。
        var move = new DoubleAnimationUsingKeyFrames();
        move.KeyFrames.Add(new EasingDoubleKeyFrame(startY, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        move.KeyFrames.Add(new EasingDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(fadeInTime))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
        });
        move.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(fadeInTime + HoldDuration)));
        move.KeyFrames.Add(new EasingDoubleKeyFrame(-8.0, KeyTime.FromTimeSpan(fadeInTime + HoldDuration + FadeOutDuration))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
        });
        Storyboard.SetTarget(move, _card);
        Storyboard.SetTargetProperty(move, new PropertyPath("RenderTransform.Y"));
        storyboard.Children.Add(move);

        BeginManagedStoryboard(storyboard);
    }

    // フォーカス解除時に呼ぶ。表示中ならサッと（ごく短いフェードで）消す。
    // 解除フェードも Show と同じ世代管理下の Storyboard に乗せる。こうしないと、
    // この解除フェードの完了が、直後に別スロットが出したカードを誤って消してしまう。
    public void Hide()
    {
        if (_window is null || _card is null || _window.Visibility != Visibility.Visible)
        {
            return;
        }

        StopActiveAnimation();
        var startOpacity = _card.Opacity;
        var startY = (_card.RenderTransform as TranslateTransform)?.Y ?? 0.0;

        var storyboard = new Storyboard();

        var fade = new DoubleAnimation(startOpacity, 0.0, FadeOutOnHideDuration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(fade, _card);
        Storyboard.SetTargetProperty(fade, new PropertyPath(UIElement.OpacityProperty));
        storyboard.Children.Add(fade);

        // 消えるときは現在位置から少し上へ抜けて余韻を残す。
        var move = new DoubleAnimation(startY, startY - 8.0, FadeOutOnHideDuration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(move, _card);
        Storyboard.SetTargetProperty(move, new PropertyPath("RenderTransform.Y"));
        storyboard.Children.Add(move);

        BeginManagedStoryboard(storyboard);
    }

    // Storyboard を世代トークン付きで開始する。完了ハンドラ（Stop() でも発火する）は、
    // 開始時の世代が今も現役のときだけ後始末する。連続 Show/Hide で前のアニメを止めても、
    // その古い完了が今のカードを消さないようにするための一元的な仕組み。
    private void BeginManagedStoryboard(Storyboard storyboard)
    {
        var generation = ++_generation;
        storyboard.Completed += (_, _) =>
        {
            if (generation == _generation)
            {
                HideImmediate();
            }
        };
        _activeStoryboard = storyboard;
        storyboard.Begin();
    }

    public void Close()
    {
        StopActiveAnimation();
        _window?.Close();
        _window = null;
    }

    private void HideImmediate()
    {
        StopActiveAnimation();
        if (_card is not null)
        {
            _card.BeginAnimation(UIElement.OpacityProperty, null);
            _card.Opacity = 0.0;
        }

        _window?.Hide();
    }

    private void StopActiveAnimation()
    {
        // 世代を進めておく。これから Stop() が前アニメの Completed を発火させても、
        // 世代が一致しなくなるので誤った後始末（HideImmediate）は走らない。
        _generation++;

        // Stop() は対象プロパティを基準値（Opacity=0, Y=10）へ戻してしまう。次の Show は
        // 「いま見えている値」を起点に滑らかに繋ぎたいので、Stop() の前に現在値を控え、
        // Stop() でアニメを完全に外したあと、その値をローカル値として書き戻して固定する。
        double? opacity = _card?.Opacity;
        double? translateY = (_card?.RenderTransform as TranslateTransform)?.Y;

        if (_activeStoryboard is not null)
        {
            _activeStoryboard.Stop();
            _activeStoryboard = null;
        }

        if (_card is not null)
        {
            _card.BeginAnimation(UIElement.OpacityProperty, null);
            _card.Opacity = opacity ?? 0.0;

            if (_card.RenderTransform is TranslateTransform translate)
            {
                translate.BeginAnimation(TranslateTransform.YProperty, null);
                translate.Y = translateY ?? StartOffsetY;
            }
        }
    }

    private void EnsureWindow()
    {
        if (_window is not null)
        {
            return;
        }

        // 1 段目: スロット名（パネルD）。アクセント緑で見出し的に控えめなサイズ。
        _slotLabelText = new TextBlock
        {
            FontSize = 22,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x45, 0xD4, 0x83)),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.NoWrap,
        };

        // 2 段目: タイトル。最大・白で主役。
        _titleText = new TextBlock
        {
            FontSize = 42,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(0xEE, 0xF4, 0xEF)),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.NoWrap,
            Margin = new Thickness(0, 8, 0, 0),
        };

        // 3 段目: アプリ名（VS Code 等）。ミュート色で小さく添える。
        _appNameText = new TextBlock
        {
            FontSize = 20,
            FontWeight = FontWeights.Normal,
            Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0xA5, 0x9E)),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.NoWrap,
            Margin = new Thickness(0, 10, 0, 0),
        };

        var stack = new StackPanel { Orientation = Orientation.Vertical };
        stack.Children.Add(_slotLabelText);
        stack.Children.Add(_titleText);
        stack.Children.Add(_appNameText);

        _card = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xD8, 0x10, 0x12, 0x11)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0x45, 0xD4, 0x83)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(44, 28, 44, 30),
            Opacity = 0.0,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = new TranslateTransform(0, StartOffsetY),
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 28,
                ShadowDepth = 0,
                Opacity = 0.55,
            },
            Child = stack,
        };

        _window = new OverlayWindow
        {
            Content = _card,
        };

        _window.SourceInitialized += (_, _) => ApplyClickThroughStyles();
    }

    private void ApplyClickThroughStyles()
    {
        if (_window is null)
        {
            return;
        }

        var handle = new WindowInteropHelper(_window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        var exStyle = GetWindowLong(handle, GWL_EXSTYLE);
        exStyle |= WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_LAYERED;
        SetWindowLong(handle, GWL_EXSTYLE, exStyle);
    }

    // 対象ディスプレイの作業領域へ、物理ピクセル指定で置く。WindowArranger の座標は
    // ネイティブ px なので、DIP 変換を挟まず SetWindowPos で直接合わせるのが確実。
    // 極小表示と同一モニタで重なる場合（avoidRectScreenPx 指定時）は極小表示の下側へ出す。
    private bool PositionOnMonitor(int monitorIndex, Rect? avoidRectScreenPx)
    {
        if (_window is null)
        {
            return false;
        }

        // Show() 前でもウィンドウハンドルを生成しておき、事前に位置を確定できるようにする。
        var handle = new WindowInteropHelper(_window).EnsureHandle();
        if (handle == IntPtr.Zero
            || !_windowArranger.TryGetMonitorWorkArea(monitorIndex, out var work)
            || work.Width <= 0 || work.Height <= 0)
        {
            return false;
        }

        // 自然サイズを測ってから位置を確定する。
        _window.UpdateLayout();
        _card?.UpdateLayout();

        var dpi = VisualTreeHelper.GetDpi(_window);
        var widthPx = (int)Math.Ceiling(_window.ActualWidth * dpi.DpiScaleX);
        var heightPx = (int)Math.Ceiling(_window.ActualHeight * dpi.DpiScaleY);
        if (widthPx <= 0 || heightPx <= 0)
        {
            return false;
        }

        var (left, top) = ComputeOverlayPosition(work, widthPx, heightPx, avoidRectScreenPx, dpi.DpiScaleY);

        // SWP_NOSIZE で WPF が計算した実サイズを尊重しつつ、位置だけ確定先へ合わせる。
        SetWindowPos(handle, HWND_TOPMOST, left, top, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOZORDER);
        return true;
    }

    internal static (int Left, int Top) ComputeOverlayPosition(
        WindowArranger.WindowBounds work,
        int widthPx,
        int heightPx,
        Rect? avoidRectScreenPx,
        double dpiScaleY = 1.0)
    {
        var scaleY = dpiScaleY > 0 ? dpiScaleY : 1.0;
        var left = work.Left + ((work.Width - widthPx) / 2);
        var centeredTop = work.Top + ((work.Height - heightPx) / 2);

        if (avoidRectScreenPx is not { Width: > 0, Height: > 0 } avoid)
        {
            return (left, centeredTop);
        }

        var workRect = new Rect(work.Left, work.Top, work.Width, work.Height);
        if (!workRect.IntersectsWith(avoid))
        {
            // 別ディスプレイ上のフォーカス通知なのでそのまま作業領域中央へ出す。
            return (left, centeredTop);
        }

        var gapPx = (int)Math.Ceiling(16.0 * scaleY);
        var marginPx = (int)Math.Ceiling(12.0 * scaleY);
        var belowTop = (int)Math.Ceiling(avoid.Bottom + gapPx);
        var maxTop = work.Top + work.Height - heightPx - marginPx;

        int top;
        if (belowTop <= maxTop)
        {
            // 極小表示の下側へ被らないように表示する（既定）。
            top = belowTop;
        }
        else
        {
            // 極小表示が画面下端付近へ寄っていて下に収まらないときだけ上側へ退避する。
            var aboveTop = (int)Math.Floor(avoid.Top - gapPx - heightPx);
            var minTop = work.Top + marginPx;
            top = aboveTop >= minTop
                ? aboveTop
                : Math.Clamp(belowTop, work.Top, Math.Max(work.Top, work.Top + work.Height - heightPx));
        }

        var clampedLeft = Math.Clamp(left, work.Left, Math.Max(work.Left, work.Left + work.Width - widthPx));
        return (clampedLeft, top);
    }

    // ShowActivated=false で前面を奪わず出すための薄い Window。
    private sealed class OverlayWindow : Window
    {
        public OverlayWindow()
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            SizeToContent = SizeToContent.WidthAndHeight;
            IsHitTestVisible = false;
            Focusable = false;
            UseLayoutRounding = true;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
}
