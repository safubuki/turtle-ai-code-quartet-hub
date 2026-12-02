using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using TurtleAIQuartetHub.Panel.Models;

namespace TurtleAIQuartetHub.Panel;

/// <summary>
/// AI が作業中の間だけ、カード 1px 枠線（角丸含む）の中心線上を
/// 緑の LED 光が滑らかに周回する軽量ビジュアル要素。作業中の会話 1 つにつき 1 筋（最大 <see cref="MaxTrails"/> 筋）を回す。
/// </summary>
/// <remarks>
/// <para>
/// 従来の Path + StrokeDashArray + 巨大 BlurEffect 方式では、太いストロークが角丸の内側で潰れ、
/// Shape.GetLayoutClip やオフスクリーン効果境界によりカード周囲に四角いクリップ角が露出していた。
/// </para>
/// <para>
/// 本クラスでは <see cref="DrawingVisual"/> 上に直線と正確な円弧（ArcTo）による高密度グラデーション・トレイルを
/// 枠線中心（inset 0.5 DIP, 角丸半径 R - 0.5）へ直接描画することで、角丸への完全な追従・クリップ角の根絶・
/// 段差のない滑らかな LED 発光を両立している。
/// </para>
/// <para>
/// 同じウィンドウで複数の会話が動いているときは、<see cref="SessionCount"/> の数だけ同じ軌道上に光の筋を回す（2026-12-03 追加）。
/// あとから始まった会話の筋は、そのとき始点（左上の角の先）からふわっと現れて走り出すため、筋どうしは会話を始めた
/// タイミングの分だけずれて追いかけ合う（重なりそうなときは、いちばん広い隙間に置く）。会話が終わった筋はふわっと消え、
/// 残りの筋は位置を変えずに回り続ける。筋が増えるほど 1 本を短くして、枠が光で埋まらないようにする。
/// 完了（Done）の間も、まだ作業中の会話があればその数だけ回し続ける（完了の青と同時に見える）。
/// </para>
/// </remarks>
public sealed class AiCardOrbitGlow : FrameworkElement
{
    public static readonly DependencyProperty ActivityProperty = DependencyProperty.Register(
        nameof(Activity),
        typeof(AiActivityState),
        typeof(AiCardOrbitGlow),
        new FrameworkPropertyMetadata(AiActivityState.Idle, OnTrailDemandChanged));

    /// <summary>
    /// 作業中の会話の数。会話 1 つにつき 1 筋の光を回す（最大 <see cref="MaxTrails"/> 筋）。
    /// 作業中（Working）は 0 でも 1 筋回す（数を渡さない使い方との互換）。完了（Done）の間は、まだ作業中の会話の数だけ回す。
    /// </summary>
    public static readonly DependencyProperty SessionCountProperty = DependencyProperty.Register(
        nameof(SessionCount),
        typeof(int),
        typeof(AiCardOrbitGlow),
        new FrameworkPropertyMetadata(0, OnTrailDemandChanged));

    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(
        nameof(CornerRadius),
        typeof(double),
        typeof(AiCardOrbitGlow),
        new FrameworkPropertyMetadata(8d, OnMetricChanged));

    /// <summary>
    /// 1 周の秒数に掛ける倍率（既定 1.0）。周長から決まる標準の周期を、用途ごとにゆっくり（1 より大きく）できる。
    /// 光の太さ・尾の長さ・加速カーブ・フレームレートは変えないため、ゆっくりにしても滑らかさと見た目の大きさはそのまま。
    /// </summary>
    public static readonly DependencyProperty CycleDurationScaleProperty = DependencyProperty.Register(
        nameof(CycleDurationScale),
        typeof(double),
        typeof(AiCardOrbitGlow),
        new FrameworkPropertyMetadata(1.0, OnCycleDurationScaleChanged),
        value => value is double scale && double.IsFinite(scale) && scale > 0.0);

    public static readonly DependencyProperty PhaseProperty = DependencyProperty.Register(
        nameof(Phase),
        typeof(double),
        typeof(AiCardOrbitGlow),
        new FrameworkPropertyMetadata(0d, OnPhaseChanged));

    /// <summary>1px 枠線（BorderThickness="1"）の中心線オフセット。</summary>
    internal const double BorderCenterInset = 0.5;

    /// <summary>同時に回す光の筋の上限。これより多くの会話が動いていても、この本数で見せる（数はツールチップで分かる）。</summary>
    internal const int MaxTrails = 4;

    // あとから始まった会話の筋が現れる時間と、終わった会話の筋が消える時間（秒）。
    private const double TrailFadeInSeconds = 0.6;
    private const double TrailFadeOutSeconds = 0.7;

    // 筋の本数が変わったときに、1 本の長さを新しい長さへなじませる時定数（秒）。長さが急に跳ねないようにする。
    private const double TrailLengthEaseSeconds = 0.35;

    // 光の筋の出し入れ（ふわっと現れる・消える）に使う単調な時計。
    private static readonly Stopwatch TrailClock = Stopwatch.StartNew();

    private const double MinSize = 8.0;
    private const int DesiredAnimationFrameRate = 60;
    private const int GlowSliceCount = 18;
    private const int CoreSliceCount = 10;

    private static readonly Color TailAuraColor = Color.FromRgb(0x45, 0xD4, 0x83);
    private static readonly Color HeadBodyColor = Color.FromRgb(0x7F, 0xF3, 0xB4);
    private static readonly Color CoreTailColor = Color.FromRgb(0x98, 0xFF, 0xC8);
    private static readonly Color CoreHeadColor = Color.FromRgb(0xC8, 0xFF, 0xE2);

    private readonly DrawingVisual _visual = new();
    private RoundedPerimeter? _perimeter;
    private CachedSlicePen[]? _cachedSlices;
    private double _builtWidth = -1;
    private double _builtHeight = -1;
    private double _builtRadius = -1;
    private bool _motionRunning;

    // 回している光の筋（会話 1 つにつき 1 筋）。消えかけの筋も、消え終わるまでここに残す。
    private readonly List<OrbitTrail> _trails = [];
    private double _trailLengthScale = 1.0;
    private double? _lastTrailRenderSeconds;

    public AiCardOrbitGlow()
    {
        AddVisualChild(_visual);
        IsHitTestVisible = false;
        Focusable = false;
        ClipToBounds = false;
        Visibility = Visibility.Collapsed;

        Loaded += (_, _) => SyncMotionWithVisibility();
        Unloaded += (_, _) => StopAnimationClockOnly();
        IsVisibleChanged += (_, _) => SyncMotionWithVisibility();
    }

    public AiActivityState Activity
    {
        get => (AiActivityState)GetValue(ActivityProperty);
        set => SetValue(ActivityProperty, value);
    }

    public int SessionCount
    {
        get => (int)GetValue(SessionCountProperty);
        set => SetValue(SessionCountProperty, value);
    }

    /// <summary>いま回すべき光の筋の本数（作業中は最低 1 筋、完了の間はまだ作業中の会話の数、待機は 0）。</summary>
    internal int TargetTrailCount => Activity switch
    {
        AiActivityState.Working => Math.Clamp(SessionCount, 1, MaxTrails),
        AiActivityState.Done => Math.Clamp(SessionCount, 0, MaxTrails),
        _ => 0
    };

    /// <summary>消えかけを除いた、いま回っている光の筋の本数（テスト用）。</summary>
    internal int ActiveTrailCount => _trails.Count(trail => !trail.Removing);

    /// <summary>回っている各光の筋の位相のずれ（0.0〜1.0、テスト用）。</summary>
    internal IReadOnlyList<double> ActiveTrailOffsets => _trails.Where(trail => !trail.Removing).Select(trail => trail.Offset).ToList();

    public double CornerRadius
    {
        get => (double)GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    public double CycleDurationScale
    {
        get => (double)GetValue(CycleDurationScaleProperty);
        set => SetValue(CycleDurationScaleProperty, value);
    }

    /// <summary>現在の周長と <see cref="CycleDurationScale"/> から決まる 1 周の秒数（周長が未確定なら 0）。</summary>
    internal double CurrentCycleDurationSeconds =>
        _perimeter is null ? 0.0 : ComputeDurationSeconds(_perimeter.Length) * CycleDurationScale;

    /// <summary>周回アニメーションの正規化時間位相（0.0〜1.0）。テスト時は直接設定して任意位置を描画できる。</summary>
    public double Phase
    {
        get => (double)GetValue(PhaseProperty);
        set => SetValue(PhaseProperty, value);
    }

    internal void SetStaticPhase(double phase)
    {
        StopAnimationClockOnly();
        Phase = phase;
        RenderFrame();
    }

    /// <summary>光の筋の出し入れ（ふわっと現れる・消える）と長さのなじませを終わった状態にして描き直す（テスト用）。</summary>
    internal void SettleTrailsForTesting()
    {
        _trails.RemoveAll(trail => trail.Removing);
        foreach (var trail in _trails)
        {
            trail.SettleVisible();
        }

        if (_perimeter is not null)
        {
            _trailLengthScale = ComputeTrailLengthScale(_perimeter.Length, Math.Max(1, ActiveTrailCount));
        }

        RenderFrame();
    }

    internal Rect GetVisualContentBounds() => _visual.ContentBounds;

    protected override int VisualChildrenCount => 1;

    protected override Visual GetVisualChild(int index) => _visual;

    protected override Size MeasureOverride(Size availableSize) => new(0, 0);

    protected override Size ArrangeOverride(Size finalSize)
    {
        RebuildAndRender(finalSize);
        return finalSize;
    }

    private static void OnMetricChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var self = (AiCardOrbitGlow)d;
        self._builtWidth = -1;
        self.InvalidateArrange();
    }

    // 状態や作業中の会話の数が変わった。回っている筋の位置（時計）は張り直さず、筋の出し入れだけをする
    // （作業中→完了で残りの会話の筋が回り続けるとき、筋が始点へ飛ばないようにする）。
    private static void OnTrailDemandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((AiCardOrbitGlow)d).SyncVisibility();
    }

    private static void OnCycleDurationScaleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var self = (AiCardOrbitGlow)d;
        // 回っている最中に変わったときだけ、新しい周期で張り直す（止まっているときは次の開始で反映される）。
        if (self._motionRunning && self._perimeter is not null)
        {
            self.StartMotionClock(self._perimeter.Length);
        }
    }

    private static void OnPhaseChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var self = (AiCardOrbitGlow)d;
        self.RenderFrame();
    }

    private void SyncVisibility()
    {
        if (TargetTrailCount > 0)
        {
            SyncTrails();
            if (Visibility != Visibility.Visible)
            {
                Visibility = Visibility.Visible;
            }
            else
            {
                InvalidateArrange();
                RenderFrame();
            }

            return;
        }

        StopAll();
        Visibility = Visibility.Collapsed;
    }

    // 回す筋の本数を、いま作業中の会話の数に合わせる。
    private void SyncTrails()
    {
        var target = TargetTrailCount;
        var now = TrailClock.Elapsed.TotalSeconds;
        if (_trails.Count == 0 || _perimeter is null)
        {
            // 光が出ていないところから出すとき（作業の始まり、表示の切り替え）は、筋を等間隔に並べてすぐに出す。
            // 先頭の筋が始点から走り出し、残りの筋はその後ろを追いかける。まだ一度も描いていない間（状態と数が
            // 続けて届いた直後など）は、筋が見えていないので並べ直してよい。
            _trails.Clear();
            for (var i = 0; i < target; i++)
            {
                _trails.Add(OrbitTrail.CreateVisible(Frac(-i / (double)target)));
            }

            _trailLengthScale = _perimeter is null ? 1.0 : ComputeTrailLengthScale(_perimeter.Length, target);
            return;
        }

        var live = ActiveTrailCount;
        while (live < target)
        {
            // 消えかけの筋があれば、その筋を戻す（会話が終わってすぐ次の会話が始まっても、筋が点滅しない）。
            var fading = _trails.LastOrDefault(trail => trail.Removing);
            if (fading is not null)
            {
                fading.Revive(now);
            }
            else
            {
                // 新しく始まった会話の筋は、いま始点から走り出す位置に置き、ふわっと現れる。
                _trails.Add(OrbitTrail.CreateFadingIn(ChooseNewTrailOffset(target), now));
            }

            live++;
        }

        // 会話が終わった分は、最後に足した筋からふわっと消す。残りの筋は位置を変えずに回り続ける。
        for (var i = _trails.Count - 1; i >= 0 && live > target; i--)
        {
            if (!_trails[i].Removing)
            {
                _trails[i].BeginRemove(now);
                live--;
            }
        }
    }

    // 新しい筋の位相のずれ。いま始点から走り出す位置にし、ほかの筋と重なりそうなときは、いちばん広い隙間の真ん中に置く。
    private double ChooseNewTrailOffset(int targetCount)
    {
        var candidate = Frac(-Phase);
        var offsets = _trails.Where(trail => !trail.Removing).Select(trail => trail.Offset).ToList();
        if (offsets.Count == 0)
        {
            return candidate;
        }

        var minimumGap = Math.Min(0.30, 0.75 / Math.Max(2, targetCount));
        return offsets.All(offset => CircularDistance(offset, candidate) >= minimumGap)
            ? candidate
            : MidpointOfLargestGap(offsets);
    }

    internal static double CircularDistance(double a, double b)
    {
        var d = Math.Abs(Frac(a) - Frac(b));
        return Math.Min(d, 1.0 - d);
    }

    internal static double MidpointOfLargestGap(IReadOnlyList<double> offsets)
    {
        var sorted = offsets.Select(Frac).OrderBy(value => value).ToList();
        var bestStart = sorted[^1];
        var bestGap = (sorted[0] + 1.0) - sorted[^1];
        for (var i = 1; i < sorted.Count; i++)
        {
            var gap = sorted[i] - sorted[i - 1];
            if (gap > bestGap)
            {
                bestGap = gap;
                bestStart = sorted[i - 1];
            }
        }

        return Frac(bestStart + (bestGap * 0.5));
    }

    private static double Frac(double value) => value - Math.Floor(value);

    private void SyncMotionWithVisibility()
    {
        if (TargetTrailCount <= 0 || !IsVisible)
        {
            StopAnimationClockOnly();
            return;
        }

        if (_perimeter is not null && !_motionRunning)
        {
            StartMotionClock(_perimeter.Length);
        }
    }

    private void RebuildAndRender(Size size)
    {
        if (TargetTrailCount <= 0
            || size.Width < MinSize
            || size.Height < MinSize
            || !double.IsFinite(size.Width)
            || !double.IsFinite(size.Height))
        {
            if (TargetTrailCount <= 0)
            {
                StopAll();
            }
            else
            {
                ClearDrawing();
            }

            return;
        }

        var cornerInput = double.IsFinite(CornerRadius) ? Math.Max(0, CornerRadius) : 0;
        var needsRebuild = _perimeter is null
            || _cachedSlices is null
            || Math.Abs(size.Width - _builtWidth) >= 0.5
            || Math.Abs(size.Height - _builtHeight) >= 0.5
            || Math.Abs(cornerInput - _builtRadius) >= 0.01;

        if (needsRebuild)
        {
            var perimeter = CreatePerimeter(size, cornerInput);
            if (perimeter.Length < MinSize)
            {
                StopAll();
                return;
            }

            var firstBuild = _perimeter is null;
            _perimeter = perimeter;
            _cachedSlices = BuildTrailSlices(size);
            if (firstBuild)
            {
                _trailLengthScale = ComputeTrailLengthScale(perimeter.Length, Math.Max(1, ActiveTrailCount));
                _lastTrailRenderSeconds = null;
            }

            _builtWidth = size.Width;
            _builtHeight = size.Height;
            _builtRadius = cornerInput;

            // サイズが変わったときは周期を再計算して滑らかなアニメーションを張り直す。
            if (IsVisible)
            {
                StartMotionClock(perimeter.Length);
            }
        }
        else if (IsVisible && !_motionRunning && _perimeter is not null)
        {
            StartMotionClock(_perimeter.Length);
        }

        RenderFrame();
    }

    private void StartMotionClock(double perimeterLength)
    {
        var durationSeconds = ComputeDurationSeconds(perimeterLength) * CycleDurationScale;
        var animation = new DoubleAnimation(0.0, 1.0, new Duration(TimeSpan.FromSeconds(durationSeconds)))
        {
            RepeatBehavior = RepeatBehavior.Forever
        };
        Timeline.SetDesiredFrameRate(animation, DesiredAnimationFrameRate);

        BeginAnimation(PhaseProperty, null);
        BeginAnimation(PhaseProperty, animation);
        _motionRunning = true;
    }

    private void StopAnimationClockOnly()
    {
        if (!_motionRunning)
        {
            return;
        }

        BeginAnimation(PhaseProperty, null);
        _motionRunning = false;
    }

    private void StopAll()
    {
        StopAnimationClockOnly();
        _trails.Clear();
        _lastTrailRenderSeconds = null;
        _perimeter = null;
        _cachedSlices = null;
        _builtWidth = -1;
        _builtHeight = -1;
        _builtRadius = -1;
        ClearDrawing();
    }

    private void ClearDrawing()
    {
        using var dc = _visual.RenderOpen();
    }

    private void RenderFrame()
    {
        if (TargetTrailCount <= 0 || _perimeter is null || _cachedSlices is null || _trails.Count == 0)
        {
            ClearDrawing();
            return;
        }

        var now = TrailClock.Elapsed.TotalSeconds;
        _trails.RemoveAll(trail => trail.IsGone(now));
        EaseTrailLengthScale(now);

        using var dc = _visual.RenderOpen();
        foreach (var trail in _trails)
        {
            var alpha = trail.Alpha(now);
            if (alpha <= 0.003)
            {
                continue;
            }

            var (progress, speedFactor) = EvaluateMotion(Phase + trail.Offset);
            var headDist = progress * _perimeter.Length;
            var trailLength = ComputeTrailLength(_perimeter.Length, speedFactor) * _trailLengthScale;
            var faded = alpha < 0.997;
            if (faded)
            {
                dc.PushOpacity(alpha);
            }

            DrawTrail(dc, _perimeter, _cachedSlices, headDist, trailLength);
            if (faded)
            {
                dc.Pop();
            }
        }
    }

    private static void DrawTrail(DrawingContext dc, RoundedPerimeter perimeter, CachedSlicePen[] slices, double headDist, double trailLength)
    {
        for (int i = 0; i < slices.Length; i++)
        {
            var slice = slices[i];
            var sliceLen = trailLength * slice.LengthFraction;
            if (sliceLen < 0.8)
            {
                continue;
            }

            var geometry = perimeter.CreateSubGeometry(headDist - sliceLen, headDist);
            if (geometry is not null)
            {
                dc.DrawGeometry(null, slice.Pen, geometry);
            }
        }
    }

    // 筋の本数が変わったとき、1 本の長さを少しずつ新しい長さへなじませる（急に伸び縮みしない）。
    private void EaseTrailLengthScale(double now)
    {
        var target = ComputeTrailLengthScale(_perimeter!.Length, Math.Max(1, ActiveTrailCount));
        if (_lastTrailRenderSeconds is { } last)
        {
            var dt = Math.Clamp(now - last, 0.0, 0.25);
            _trailLengthScale += (target - _trailLengthScale) * (1.0 - Math.Exp(-dt / TrailLengthEaseSeconds));
        }
        else
        {
            _trailLengthScale = target;
        }

        _lastTrailRenderSeconds = now;
    }

    /// <summary>
    /// 筋が複数のときの 1 本の長さの倍率。本数が増えるほど短くし、光っている長さの合計を周長の半分までに抑える
    /// （枠が光で埋まって「回っている」ように見えなくなるのを防ぐ）。1 本のときは 1.0（従来どおり）。
    /// </summary>
    internal static double ComputeTrailLengthScale(double perimeterLength, int trailCount)
    {
        if (trailCount <= 1 || perimeterLength <= 0.0)
        {
            return 1.0;
        }

        var baseTrail = Math.Min(Math.Clamp(perimeterLength * 0.21, 48.0, 185.0), perimeterLength * 0.46);
        var byCount = 1.0 / (1.0 + (0.28 * (trailCount - 1)));
        var byBudget = perimeterLength * 0.5 / trailCount / (baseTrail * 1.10);
        return Math.Clamp(Math.Min(byCount, byBudget), 0.2, 1.0);
    }

    /// <summary>周長に応じた穏やかな 1 周秒数を返す（標準 ~3.60s / 縮小 ~2.77s / 極小 ~2.45s）。</summary>
    internal static double ComputeDurationSeconds(double perimeterLength) =>
        Math.Clamp(2.35 + ((perimeterLength - 120.0) * 0.0016), 2.45, 3.60);

    /// <summary>周長と現在速度係数に応じた LED トレイル長を返す。</summary>
    internal static double ComputeTrailLength(double perimeterLength, double speedFactor)
    {
        var baseTrail = Math.Min(Math.Clamp(perimeterLength * 0.21, 48.0, 185.0), perimeterLength * 0.46);
        return baseTrail * (0.92 + (0.18 * Math.Clamp(speedFactor, 0.0, 1.0)));
    }

    /// <summary>
    /// 1 周の経過位相（0..1）から、周回進捗（0..1）と正規化速度係数（0..1）を返す。
    /// 前半〜中盤はふわっとゆっくり巡り、終盤（0.80 付近）に向けて心地よく少しだけ加速し、
    /// 始点・終点で速度と位置が連続に繋がるため周回の境目でカクつかない。
    /// </summary>
    internal static (double Progress, double SpeedFactor) EvaluateMotion(double phase)
    {
        if (!double.IsFinite(phase))
        {
            return (0.0, 0.0);
        }

        var t = phase - Math.Floor(phase);
        const int steps = MotionTable.Steps;
        var scaled = t * steps;
        var index = Math.Clamp((int)scaled, 0, steps - 1);
        var frac = scaled - index;
        var p0 = MotionTable.Cumulative[index];
        var p1 = MotionTable.Cumulative[index + 1];
        var s0 = MotionTable.SpeedNorm[index];
        var s1 = MotionTable.SpeedNorm[index + 1];
        return (p0 + ((p1 - p0) * frac), s0 + ((s1 - s0) * frac));
    }

    internal static RoundedPerimeter CreatePerimeter(Size size, double cardCornerRadius)
    {
        var width = Math.Max(1.0, size.Width - (BorderCenterInset * 2));
        var height = Math.Max(1.0, size.Height - (BorderCenterInset * 2));
        var radius = Math.Min(Math.Max(0.0, cardCornerRadius - BorderCenterInset), Math.Min(width, height) * 0.5);
        return new RoundedPerimeter(BorderCenterInset, BorderCenterInset, width, height, radius);
    }

    private static CachedSlicePen[] BuildTrailSlices(Size size)
    {
        // カード短辺に合わせて線の太さをスケールし、縮小・極小モードでも隣カードや外枠境界を汚さない。
        var shortSide = Math.Min(size.Width, size.Height);
        var scale = Math.Clamp((shortSide - 22.0) / 48.0, 0.0, 1.0);

        var outerMaxW = Lerp(4.20, 7.20, scale);
        var bodyMinW = Lerp(1.50, 2.20, scale);
        var coreMaxW = Lerp(1.10, 1.45, scale);
        var coreMinW = Lerp(0.95, 1.15, scale);

        var slices = new CachedSlicePen[GlowSliceCount + CoreSliceCount];

        // 1. 外側オーラ〜中間ボディ（18 段で高精細ディスプレイでも段差の見えない連続フェードを生成）
        for (int i = 0; i < GlowSliceCount; i++)
        {
            var u = i / (double)(GlowSliceCount - 1);
            var fraction = 1.0 - (0.93 * Math.Pow(u, 0.88));
            var strokeWidth = Lerp(outerMaxW, bodyMinW, Math.Pow(u, 0.90));
            var alpha = Lerp(0.011, 0.050, Math.Pow(u, 1.35));
            var color = LerpColor(TailAuraColor, HeadBodyColor, u);
            slices[i] = CreateCachedSlice(fraction, strokeWidth, alpha, color);
        }

        // 2. LED 芯（先頭 32% の区間に 10 段を重ねて枠線上の鋭い輝きを表現）
        for (int i = 0; i < CoreSliceCount; i++)
        {
            var u = i / (double)(CoreSliceCount - 1);
            var fraction = 0.32 * (1.0 - (0.86 * u));
            var strokeWidth = Lerp(coreMaxW, coreMinW, u);
            var alpha = Lerp(0.032, 0.115, Math.Pow(u, 1.25));
            var color = LerpColor(CoreTailColor, CoreHeadColor, u);
            slices[GlowSliceCount + i] = CreateCachedSlice(fraction, strokeWidth, alpha, color);
        }

        return slices;
    }

    private static CachedSlicePen CreateCachedSlice(double fraction, double strokeWidth, double alpha, Color color)
    {
        var alphaByte = (byte)Math.Clamp((int)Math.Round(alpha * 255.0), 0, 255);
        var brush = new SolidColorBrush(Color.FromArgb(alphaByte, color.R, color.G, color.B));
        brush.Freeze();

        var pen = new Pen(brush, strokeWidth)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();
        return new CachedSlicePen(fraction, pen);
    }

    private static Color LerpColor(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Clamp((int)Math.Round(Lerp(a.R, b.R, t)), 0, 255),
        (byte)Math.Clamp((int)Math.Round(Lerp(a.G, b.G, t)), 0, 255),
        (byte)Math.Clamp((int)Math.Round(Lerp(a.B, b.B, t)), 0, 255));

    private static double Lerp(double a, double b, double t) => a + ((b - a) * t);

    private readonly record struct CachedSlicePen(double LengthFraction, Pen Pen);

    // 光の筋 1 本（会話 1 つ）。位相のずれと、ふわっと現れる・消えるの透明度を持つ。
    private sealed class OrbitTrail
    {
        private double _fadeStartSeconds;
        private double _alphaAtFadeStart;
        private bool _settled;

        private OrbitTrail(double offset)
        {
            Offset = offset;
        }

        public double Offset { get; }

        public bool Removing { get; private set; }

        public static OrbitTrail CreateVisible(double offset) => new(offset) { _settled = true, _alphaAtFadeStart = 1.0 };

        public static OrbitTrail CreateFadingIn(double offset, double now) => new(offset) { _fadeStartSeconds = now, _alphaAtFadeStart = 0.0 };

        public double Alpha(double now)
        {
            if (_settled)
            {
                return Removing ? 0.0 : 1.0;
            }

            var duration = Removing ? TrailFadeOutSeconds : TrailFadeInSeconds;
            var t = SmoothStep(Math.Clamp((now - _fadeStartSeconds) / duration, 0.0, 1.0));
            return Removing
                ? _alphaAtFadeStart * (1.0 - t)
                : _alphaAtFadeStart + ((1.0 - _alphaAtFadeStart) * t);
        }

        public bool IsGone(double now) => Removing && (_settled || now - _fadeStartSeconds >= TrailFadeOutSeconds);

        public void BeginRemove(double now)
        {
            _alphaAtFadeStart = Alpha(now);
            _fadeStartSeconds = now;
            _settled = false;
            Removing = true;
        }

        public void Revive(double now)
        {
            _alphaAtFadeStart = Alpha(now);
            _fadeStartSeconds = now;
            _settled = false;
            Removing = false;
        }

        public void SettleVisible()
        {
            _settled = true;
            _alphaAtFadeStart = 1.0;
        }

        private static double SmoothStep(double t) => t * t * (3.0 - (2.0 * t));
    }

    private static class MotionTable
    {
        public const int Steps = 256;
        public static readonly double[] Cumulative = new double[Steps + 1];
        public static readonly double[] SpeedNorm = new double[Steps + 1];
        public static readonly double[] SpeedRatio = new double[Steps + 1];

        static MotionTable()
        {
            var raw = new double[Steps + 1];
            double total = 0.0;
            for (int i = 0; i <= Steps; i++)
            {
                var u = i / (double)Steps;
                // 終盤（u = 0.80 付近）を山にしたガウス状加速バンプ。周期端（0 と 1）を跨いで滑らかに接続する。
                var d = u - 0.80;
                if (d > 0.5) d -= 1.0;
                if (d < -0.5) d += 1.0;
                var accelBump = Math.Exp(-(d * d) / (2.0 * 0.14 * 0.14));
                raw[i] = 0.72 + (0.76 * accelBump);
                if (i > 0)
                {
                    total += 0.5 * (raw[i - 1] + raw[i]) / Steps;
                }
            }

            Cumulative[0] = 0.0;
            for (int i = 1; i <= Steps; i++)
            {
                Cumulative[i] = Cumulative[i - 1] + (0.5 * (raw[i - 1] + raw[i]) / Steps / total);
            }

            Cumulative[Steps] = 1.0;

            double minV = double.MaxValue;
            double maxV = double.MinValue;
            for (int i = 0; i <= Steps; i++)
            {
                var v = raw[i] / total;
                SpeedRatio[i] = v;
                if (v < minV) minV = v;
                if (v > maxV) maxV = v;
            }

            var span = maxV - minV;
            for (int i = 0; i <= Steps; i++)
            {
                SpeedNorm[i] = span > 0 ? (SpeedRatio[i] - minV) / span : 0.0;
            }
        }
    }

    /// <summary>角丸矩形の厳密な弧長パラメータ化モデル。</summary>
    internal sealed class RoundedPerimeter
    {
        private readonly double _left;
        private readonly double _top;
        private readonly double _right;
        private readonly double _bottom;
        private readonly double _radius;
        private readonly double _straightX;
        private readonly double _straightY;
        private readonly double _quarterArc;
        private readonly double[] _segmentLengths;

        public RoundedPerimeter(double left, double top, double width, double height, double radius)
        {
            _left = left;
            _top = top;
            _right = left + width;
            _bottom = top + height;
            _radius = Math.Min(Math.Max(0.0, radius), Math.Min(width, height) * 0.5);
            _straightX = Math.Max(0.0, width - (2.0 * _radius));
            _straightY = Math.Max(0.0, height - (2.0 * _radius));
            _quarterArc = Math.PI * 0.5 * _radius;
            _segmentLengths = [_straightX, _quarterArc, _straightY, _quarterArc, _straightX, _quarterArc, _straightY, _quarterArc];
            Length = (2.0 * _straightX) + (2.0 * _straightY) + (4.0 * _quarterArc);
        }

        public double Length { get; }

        public Point EvaluateAtDistance(double distance)
        {
            if (Length <= 0.0)
            {
                return new Point(_left, _top);
            }

            var d = distance % Length;
            if (d < 0.0)
            {
                d += Length;
            }

            var cursor = 0.0;
            for (int seg = 0; seg < 8; seg++)
            {
                var segLen = _segmentLengths[seg];
                if (segLen <= 1e-6)
                {
                    continue;
                }

                if (d <= cursor + segLen || seg == 7)
                {
                    return EvaluateSegment(seg, d - cursor, segLen);
                }

                cursor += segLen;
            }

            return EvaluateSegment(0, 0.0, _segmentLengths[0]);
        }

        public StreamGeometry? CreateSubGeometry(double startDist, double endDist)
        {
            if (Length <= 0.0 || endDist <= startDist)
            {
                return null;
            }

            var span = Math.Min(endDist - startDist, Length * 0.99);
            var s = startDist % Length;
            if (s < 0.0)
            {
                s += Length;
            }

            var e = s + span;
            var geom = new StreamGeometry();
            using var ctx = geom.Open();

            var started = false;
            var cursor = 0.0;
            for (int lap = 0; lap < 2; lap++)
            {
                for (int seg = 0; seg < 8; seg++)
                {
                    var segLen = _segmentLengths[seg];
                    if (segLen <= 1e-6)
                    {
                        continue;
                    }

                    var segStart = cursor;
                    var segEnd = cursor + segLen;
                    cursor = segEnd;

                    if (segEnd <= s)
                    {
                        continue;
                    }

                    if (segStart >= e)
                    {
                        geom.Freeze();
                        return started ? geom : null;
                    }

                    var localStart = Math.Max(0.0, s - segStart);
                    var localEnd = Math.Min(segLen, e - segStart);
                    if (localEnd <= localStart + 1e-6)
                    {
                        continue;
                    }

                    if (!started)
                    {
                        ctx.BeginFigure(EvaluateSegment(seg, localStart, segLen), isFilled: false, isClosed: false);
                        started = true;
                    }

                    var endPt = EvaluateSegment(seg, localEnd, segLen);
                    if ((seg & 1) == 0)
                    {
                        ctx.LineTo(endPt, isStroked: true, isSmoothJoin: true);
                    }
                    else
                    {
                        ctx.ArcTo(endPt, new Size(_radius, _radius), 0.0, isLargeArc: false, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: true);
                    }
                }
            }

            geom.Freeze();
            return started ? geom : null;
        }

        private Point EvaluateSegment(int seg, double localDist, double segLen)
        {
            var t = segLen > 0.0 ? Math.Clamp(localDist / segLen, 0.0, 1.0) : 0.0;
            return seg switch
            {
                0 => new Point(_left + _radius + (_straightX * t), _top),
                1 => ArcPoint(_right - _radius, _top + _radius, -Math.PI * 0.5 + (Math.PI * 0.5 * t)),
                2 => new Point(_right, _top + _radius + (_straightY * t)),
                3 => ArcPoint(_right - _radius, _bottom - _radius, Math.PI * 0.5 * t),
                4 => new Point(_right - _radius - (_straightX * t), _bottom),
                5 => ArcPoint(_left + _radius, _bottom - _radius, Math.PI * 0.5 + (Math.PI * 0.5 * t)),
                6 => new Point(_left, _bottom - _radius - (_straightY * t)),
                7 => ArcPoint(_left + _radius, _top + _radius, Math.PI + (Math.PI * 0.5 * t)),
                _ => default
            };
        }

        private Point ArcPoint(double cx, double cy, double angle) =>
            new(cx + (_radius * Math.Cos(angle)), cy + (_radius * Math.Sin(angle)));
    }
}
