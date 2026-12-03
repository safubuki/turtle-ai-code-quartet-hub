using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace TurtleAIQuartetHub.Panel;

/// <summary>
/// ツールチップの文字列を <see cref="ToolTipLineBreaker"/> の区切りで折り返して描く軽量テキスト要素。
/// </summary>
/// <remarks>
/// 行の割り付けを自前で行い、各行を <see cref="FormattedText"/> で直接描く。
/// TextBlock を並べる方式と違い、レイアウト丸めの誤差で末尾の語が勝手に次の行へ落ちることがない。
/// 文字色・書体はツールチップから継承する（TextBlock と同じ添付プロパティを共有）。
/// </remarks>
public sealed class WrappedToolTipText : FrameworkElement
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text),
        typeof(string),
        typeof(WrappedToolTipText),
        new FrameworkPropertyMetadata(
            string.Empty,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaxLineWidthProperty = DependencyProperty.Register(
        nameof(MaxLineWidth),
        typeof(double),
        typeof(WrappedToolTipText),
        new FrameworkPropertyMetadata(360.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty LineGapProperty = DependencyProperty.Register(
        nameof(LineGap),
        typeof(double),
        typeof(WrappedToolTipText),
        new FrameworkPropertyMetadata(3.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontFamilyProperty = TextElement.FontFamilyProperty.AddOwner(typeof(WrappedToolTipText));
    public static readonly DependencyProperty FontSizeProperty = TextElement.FontSizeProperty.AddOwner(typeof(WrappedToolTipText));
    public static readonly DependencyProperty FontStyleProperty = TextElement.FontStyleProperty.AddOwner(typeof(WrappedToolTipText));
    public static readonly DependencyProperty FontWeightProperty = TextElement.FontWeightProperty.AddOwner(typeof(WrappedToolTipText));
    public static readonly DependencyProperty FontStretchProperty = TextElement.FontStretchProperty.AddOwner(typeof(WrappedToolTipText));
    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(WrappedToolTipText));

    // 行の高さを決める見本。和文の代替フォントと欧文の両方の高さを含める。
    private const string LineHeightSample = "あAg";

    private IReadOnlyList<string> _lines = Array.Empty<string>();
    private double _lineHeight;

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>1 行の最大幅（DIP）。これを超える行は日本語の区切りで折り返す。</summary>
    public double MaxLineWidth
    {
        get => (double)GetValue(MaxLineWidthProperty);
        set => SetValue(MaxLineWidthProperty, value);
    }

    /// <summary>行と行の間に足す余白（DIP）。</summary>
    public double LineGap
    {
        get => (double)GetValue(LineGapProperty);
        set => SetValue(LineGapProperty, value);
    }

    public FontFamily FontFamily
    {
        get => (FontFamily)GetValue(FontFamilyProperty);
        set => SetValue(FontFamilyProperty, value);
    }

    public double FontSize
    {
        get => (double)GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    public FontStyle FontStyle
    {
        get => (FontStyle)GetValue(FontStyleProperty);
        set => SetValue(FontStyleProperty, value);
    }

    public FontWeight FontWeight
    {
        get => (FontWeight)GetValue(FontWeightProperty);
        set => SetValue(FontWeightProperty, value);
    }

    public FontStretch FontStretch
    {
        get => (FontStretch)GetValue(FontStretchProperty);
        set => SetValue(FontStretchProperty, value);
    }

    public Brush Foreground
    {
        get => (Brush)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    /// <summary>現在の割り付け結果（テスト・診断用）。</summary>
    internal IReadOnlyList<string> Lines => _lines;

    protected override Size MeasureOverride(Size availableSize)
    {
        var maxWidth = MaxLineWidth;
        if (!double.IsInfinity(availableSize.Width) && availableSize.Width > 0)
        {
            maxWidth = Math.Min(maxWidth, availableSize.Width);
        }

        var typeface = CreateTypeface();
        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var culture = GetCulture();
        double Measure(string value) =>
            CreateFormattedText(value, typeface, culture, pixelsPerDip, Brushes.Black).Width;

        _lines = ToolTipLineBreaker.BreakLines(Text, maxWidth, Measure);
        _lineHeight = Math.Ceiling(CreateFormattedText(LineHeightSample, typeface, culture, pixelsPerDip, Brushes.Black).Height);
        if (_lines.Count == 0)
        {
            return new Size(0, 0);
        }

        var width = 0.0;
        foreach (var line in _lines)
        {
            width = Math.Max(width, Measure(line));
        }

        var height = (_lines.Count * _lineHeight) + ((_lines.Count - 1) * Math.Round(LineGap));
        return new Size(Math.Ceiling(width), Math.Ceiling(height));
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (_lines.Count == 0)
        {
            return;
        }

        var typeface = CreateTypeface();
        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var culture = GetCulture();
        var brush = Foreground ?? Brushes.White;
        var step = _lineHeight + Math.Round(LineGap);
        for (var i = 0; i < _lines.Count; i++)
        {
            if (_lines[i].Length == 0)
            {
                continue;
            }

            var formatted = CreateFormattedText(_lines[i], typeface, culture, pixelsPerDip, brush);
            drawingContext.DrawText(formatted, new Point(0, i * step));
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new WrappedToolTipTextAutomationPeer(this);

    private Typeface CreateTypeface() => new(FontFamily, FontStyle, FontWeight, FontStretch);

    private CultureInfo GetCulture()
    {
        try
        {
            return Language.GetSpecificCulture();
        }
        catch (InvalidOperationException)
        {
            return CultureInfo.CurrentUICulture;
        }
    }

    private FormattedText CreateFormattedText(string value, Typeface typeface, CultureInfo culture, double pixelsPerDip, Brush brush) =>
        new(
            value,
            culture,
            FlowDirection.LeftToRight,
            typeface,
            FontSize,
            brush,
            null,
            TextOptions.GetTextFormattingMode(this),
            pixelsPerDip);

    private sealed class WrappedToolTipTextAutomationPeer(WrappedToolTipText owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override string GetNameCore() => ((WrappedToolTipText)Owner).Text ?? string.Empty;

        protected override string GetClassNameCore() => nameof(WrappedToolTipText);

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;
    }
}

/// <summary>
/// ツールチップの中身が文字列のときだけ <see cref="WrappedToolTipText"/> の表示テンプレートを選ぶ。
/// 中身が要素（StackPanel など）のときや、ToolTip 側で ContentTemplate を指定したときはそちらを優先する。
/// </summary>
public sealed class ToolTipContentTemplateSelector : DataTemplateSelector
{
    public DataTemplate? TextTemplate { get; set; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container) =>
        item is string && TextTemplate is not null ? TextTemplate : base.SelectTemplate(item, container);
}
