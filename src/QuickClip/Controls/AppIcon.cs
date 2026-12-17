using System.Collections.Frozen;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace QuickClip.Controls;

/// <summary>
/// 统一 24×24 矢量图标控件（Lucide 线条风格）。
/// 单一轻量绘制节点，支持高 DPI 锐利缩放并自动继承父容器 Foreground。
/// </summary>
public sealed class AppIcon : FrameworkElement
{
    private const double ViewBoxSize = 24.0;

    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind),
        typeof(AppIconKind),
        typeof(AppIcon),
        new FrameworkPropertyMetadata(AppIconKind.Info, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(
        nameof(Size),
        typeof(double),
        typeof(AppIcon),
        new FrameworkPropertyMetadata(
            16.0,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeWidthProperty = DependencyProperty.Register(
        nameof(StrokeWidth),
        typeof(double),
        typeof(AppIcon),
        new FrameworkPropertyMetadata(1.85, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(
        typeof(AppIcon),
        new FrameworkPropertyMetadata(
            Brushes.Gray,
            FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    public AppIconKind Kind
    {
        get => (AppIconKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public double Size
    {
        get => (double)GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    public double StrokeWidth
    {
        get => (double)GetValue(StrokeWidthProperty);
        set => SetValue(StrokeWidthProperty, value);
    }

    public Brush Foreground
    {
        get => (Brush)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    static AppIcon()
    {
        FocusableProperty.OverrideMetadata(typeof(AppIcon), new FrameworkPropertyMetadata(false));
        HorizontalAlignmentProperty.OverrideMetadata(
            typeof(AppIcon),
            new FrameworkPropertyMetadata(System.Windows.HorizontalAlignment.Center));
        VerticalAlignmentProperty.OverrideMetadata(
            typeof(AppIcon),
            new FrameworkPropertyMetadata(VerticalAlignment.Center));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double w = double.IsNaN(Width) ? Size : Width;
        double h = double.IsNaN(Height) ? Size : Height;
        return new Size(Math.Min(w, availableSize.Width), Math.Min(h, availableSize.Height));
    }

    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth;
        double height = ActualHeight;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var brush = Foreground;
        if (brush == null)
        {
            return;
        }

        if (!TryGetSpec(Kind, out var spec))
        {
            return;
        }

        double scale = Math.Min(width, height) / ViewBoxSize;
        double offsetX = (width - ViewBoxSize * scale) * 0.5;
        double offsetY = (height - ViewBoxSize * scale) * 0.5;

        dc.PushTransform(new TranslateTransform(offsetX, offsetY));
        dc.PushTransform(new ScaleTransform(scale, scale));

        if (spec.StrokeGeometry != null)
        {
            var pen = new Pen(brush, StrokeWidth)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            pen.Freeze();
            dc.DrawGeometry(null, pen, spec.StrokeGeometry);
        }

        if (spec.FillGeometry != null)
        {
            dc.DrawGeometry(brush, null, spec.FillGeometry);
        }

        dc.Pop();
        dc.Pop();
    }

    internal static bool TryGetSpec(AppIconKind kind, out IconSpec spec) =>
        Specs.TryGetValue(kind, out spec!);

    internal sealed record IconSpec(Geometry? StrokeGeometry, Geometry? FillGeometry);

    private static readonly FrozenDictionary<AppIconKind, IconSpec> Specs = BuildSpecs();

    private static FrozenDictionary<AppIconKind, IconSpec> BuildSpecs()
    {
        var map = new Dictionary<AppIconKind, IconSpec>
        {
            [AppIconKind.Text] = Stroke(
                Path("M6 22a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h8a2.4 2.4 0 0 1 1.704.706l3.588 3.588A2.4 2.4 0 0 1 20 8v12a2 2 0 0 1-2 2z"),
                Path("M14 2v5a1 1 0 0 0 1 1h5M10 9H8m8 4H8m8 4H8")),

            [AppIconKind.Link] = Stroke(
                Path("M9 17H7A5 5 0 0 1 7 7h2m6 0h2a5 5 0 1 1 0 10h-2m-7-5h8")),

            [AppIconKind.Image] = Stroke(
                Rect(3, 3, 18, 18, 2),
                Circle(9, 9, 2),
                Path("m21 15l-3.086-3.086a2 2 0 0 0-2.828 0L6 21")),

            [AppIconKind.Folder] = Stroke(
                Path("M20 20a2 2 0 0 0 2-2V8a2 2 0 0 0-2-2h-7.9a2 2 0 0 1-1.69-.9L9.6 3.9A2 2 0 0 0 7.93 3H4a2 2 0 0 0-2 2v13a2 2 0 0 0 2 2Z")),

            [AppIconKind.Layers] = Stroke(
                Path("M12.83 2.18a2 2 0 0 0-1.66 0L2.6 6.08a1 1 0 0 0 0 1.83l8.58 3.91a2 2 0 0 0 1.66 0l8.58-3.9a1 1 0 0 0 0-1.83z"),
                Path("M2 12a1 1 0 0 0 .58.91l8.6 3.91a2 2 0 0 0 1.65 0l8.58-3.9A1 1 0 0 0 22 12"),
                Path("M2 17a1 1 0 0 0 .58.91l8.6 3.91a2 2 0 0 0 1.65 0l8.58-3.9A1 1 0 0 0 22 17")),

            [AppIconKind.Pin] = Stroke(
                Path("M12 17v5M9 10.76a2 2 0 0 1-1.11 1.79l-1.78.9A2 2 0 0 0 5 15.24V16a1 1 0 0 0 1 1h12a1 1 0 0 0 1-1v-.76a2 2 0 0 0-1.11-1.79l-1.78-.9A2 2 0 0 1 15 10.76V7a1 1 0 0 1 1-1a2 2 0 0 0 0-4H8a2 2 0 0 0 0 4a1 1 0 0 1 1 1z")),

            [AppIconKind.Settings] = Stroke(
                Path("M9.671 4.136a2.34 2.34 0 0 1 4.659 0a2.34 2.34 0 0 0 3.319 1.915a2.34 2.34 0 0 1 2.33 4.033a2.34 2.34 0 0 0 0 3.831a2.34 2.34 0 0 1-2.33 4.033a2.34 2.34 0 0 0-3.319 1.915a2.34 2.34 0 0 1-4.659 0a2.34 2.34 0 0 0-3.32-1.915a2.34 2.34 0 0 1-2.33-4.033a2.34 2.34 0 0 0 0-3.831A2.34 2.34 0 0 1 6.35 6.051a2.34 2.34 0 0 0 3.319-1.915"),
                Circle(12, 12, 3)),

            [AppIconKind.History] = Stroke(
                Path("M3 12a9 9 0 1 0 9-9a9.75 9.75 0 0 0-6.74 2.74L3 8"),
                Path("M3 3v5h5m4-1v5l4 2")),

            [AppIconKind.Bookmark] = Stroke(
                Path("M17 3a2 2 0 0 1 2 2v15a1 1 0 0 1-1.496.868l-4.512-2.578a2 2 0 0 0-1.984 0l-4.512 2.578A1 1 0 0 1 5 20V5a2 2 0 0 1 2-2z")),

            [AppIconKind.Trash] = Stroke(
                Path("M10 11v6m4-6v6m5-11v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6M3 6h18M8 6V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2")),

            [AppIconKind.Plus] = Stroke(
                Path("M5 12h14m-7-7v14")),

            [AppIconKind.ClipboardPaste] = Stroke(
                Path("M12 14h8M16 4h2a2 2 0 0 1 2 2v2.37M17 17l3-3l-3-3"),
                Path("M8 4H6a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-.37"),
                Rect(8, 2, 8, 4, 1)),

            [AppIconKind.ClipboardType] = Stroke(
                Rect(8, 2, 8, 4, 1),
                Path("M16 4h2a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2h2"),
                Path("M9 12v-1h6v1m-4 5h2m-1-6v6")),

            [AppIconKind.ClipboardList] = StrokeAndFill(
                [
                    Rect(8, 2, 8, 4, 1),
                    Path("M16 4h2a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2h2m4 7h4m-4 5h4")
                ],
                [Dot(8, 11), Dot(8, 16)]),

            [AppIconKind.Copy] = Stroke(
                Rect(8, 8, 14, 14, 2),
                Path("M4 16c-1.1 0-2-.9-2-2V4c0-1.1.9-2 2-2h10c1.1 0 2 .9 2 2")),

            [AppIconKind.FolderPath] = Stroke(
                Path("M2 9.35V5a2 2 0 0 1 2-2h3.9a2 2 0 0 1 1.69.9l.81 1.2a2 2 0 0 0 1.67.9H20a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2v-3a2 2 0 0 1 2-2h7"),
                Path("m8 16l3-3l-3-3")),

            [AppIconKind.QrCode] = StrokeAndFill(
                [
                    Rect(3, 3, 5, 5, 1),
                    Rect(16, 3, 5, 5, 1),
                    Rect(3, 16, 5, 5, 1),
                    Path("M21 16h-3a2 2 0 0 0-2 2v3M12 7v3a2 2 0 0 1-2 2H7M16 12h1M12 21v-1")
                ],
                [Dot(21, 21), Dot(3, 12), Dot(12, 3), Dot(12, 16), Dot(21, 12)]),

            [AppIconKind.ScanQrCode] = StrokeAndFill(
                [
                    Path("M17 12v4a1 1 0 0 1-1 1h-4m5-14h2a2 2 0 0 1 2 2v2m-4 1V7m4 10v2a2 2 0 0 1-2 2h-2M3 7V5a2 2 0 0 1 2-2h2M7 21H5a2 2 0 0 1-2-2v-2"),
                    Rect(7, 7, 5, 5, 1)
                ],
                [Dot(7, 17)]),

            [AppIconKind.ScanText] = Stroke(
                Path("M3 7V5a2 2 0 0 1 2-2h2m10 0h2a2 2 0 0 1 2 2v2m0 10v2a2 2 0 0 1-2 2h-2M7 21H5a2 2 0 0 1-2-2v-2m4-9h8m-8 4h10M7 16h6")),

            [AppIconKind.Translate] = Stroke(
                Path("m5 8l6 6m-7 0l6-6l2-3M2 5h12M7 2h1m14 20l-5-10l-5 10m2-4h6")),

            // 扫框 + 文/A：一眼区分「纯文本翻译」与「图片识别并翻译」
            [AppIconKind.ScanTranslate] = Stroke(
                Path("M3 7V5a2 2 0 0 1 2-2h2m10 0h2a2 2 0 0 1 2 2v2m0 10v2a2 2 0 0 1-2 2h-2M7 21H5a2 2 0 0 1-2-2v-2"),
                Path("M6.5 9.2h6M9.5 7.2v2M11.5 9.2c-.5 2.1-2 3.7-4.2 4.4M8 11c.8 1 1.9 1.9 3.3 2.5M12.5 17l2.5-5.6L17.5 17M13.4 15.2h3.2")),

            [AppIconKind.Download] = Stroke(
                Path("M12 15V3m9 12v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"),
                Path("m7 10l5 5l5-5")),

            [AppIconKind.FolderOpen] = Stroke(
                Path("m6 14l1.5-2.9A2 2 0 0 1 9.24 10H20a2 2 0 0 1 1.94 2.5l-1.54 6a2 2 0 0 1-1.95 1.5H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h3.9a2 2 0 0 1 1.69.9l.81 1.2a2 2 0 0 0 1.67.9H18a2 2 0 0 1 2 2v2")),

            [AppIconKind.PictureInPicture] = Stroke(
                Path("M21 9V6a2 2 0 0 0-2-2H4a2 2 0 0 0-2 2v10c0 1.1.9 2 2 2h4"),
                Rect(12, 13, 10, 7, 2)),

            [AppIconKind.Note] = Stroke(
                Path("M21 9a2.4 2.4 0 0 0-.706-1.706l-3.588-3.588A2.4 2.4 0 0 0 15 3H5a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h14a2 2 0 0 0 2-2z"),
                Path("M15 3v5a1 1 0 0 0 1 1h5")),

            [AppIconKind.ArrowUp] = Stroke(
                Path("m5 12l7-7l7 7m-7 7V5")),

            [AppIconKind.ArrowDown] = Stroke(
                Path("M12 5v14m7-7l-7 7l-7-7")),

            [AppIconKind.HelpCircle] = StrokeAndFill(
                [Circle(12, 12, 10), Path("M9 9.5a3 2.5 0 0 1 6 0c0 2-2 2-3 3.5")],
                [Dot(12, 17)]),

            [AppIconKind.FilePen] = Stroke(
                Path("M14.364 13.634a2 2 0 0 0-.506.854l-.837 2.87a.5.5 0 0 0 .62.62l2.87-.837a2 2 0 0 0 .854-.506l4.013-4.009a1 1 0 0 0-3.004-3.004zm.123-5.776A1 1 0 0 1 14 7V2"),
                Path("M20 19.645V20a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h8a2.4 2.4 0 0 1 1.704.706l2.516 2.516M8 18h1")),

            [AppIconKind.Pencil] = Stroke(
                Path("M21.174 6.812a1 1 0 0 0-3.986-3.987L3.842 16.174a2 2 0 0 0-.5.83l-1.321 4.352a.5.5 0 0 0 .623.622l4.353-1.32a2 2 0 0 0 .83-.497zM15 5l4 4")),

            [AppIconKind.Palette] = StrokeAndFill(
                [Path("M12 22a1 1 0 0 1 0-20a10 9 0 0 1 10 9a5 5 0 0 1-5 5h-2.25a1.75 1.75 0 0 0-1.4 2.8l.3.4a1.75 1.75 0 0 1-1.4 2.8z")],
                [Circle(13.5, 6.5, 1.0), Circle(17.5, 10.5, 1.0), Circle(6.5, 12.5, 1.0), Circle(8.5, 7.5, 1.0)]),

            [AppIconKind.Keyboard] = StrokeAndFill(
                [Rect(2, 4, 20, 16, 2), Path("M7 16h10")],
                [Dot(6, 8), Dot(10, 8), Dot(14, 8), Dot(18, 8), Dot(8, 12), Dot(12, 12), Dot(16, 12)]),

            [AppIconKind.Sliders] = Stroke(
                Path("M10 5H3m9 14H3M14 3v4m2 10v4m5-9h-9m9 7h-5m5-14h-7m-6 5v4m0-2H3")),

            [AppIconKind.Sparkles] = Stroke(
                Path("M11.017 2.814a1 1 0 0 1 1.966 0l1.051 5.558a2 2 0 0 0 1.594 1.594l5.558 1.051a1 1 0 0 1 0 1.966l-5.558 1.051a2 2 0 0 0-1.594 1.594l-1.051 5.558a1 1 0 0 1-1.966 0l-1.051-5.558a2 2 0 0 0-1.594-1.594l-5.558-1.051a1 1 0 0 1 0-1.966l5.558-1.051a2 2 0 0 0 1.594-1.594zM20 2v4m2-2h-4"),
                Circle(4, 20, 2)),

            [AppIconKind.Info] = StrokeAndFill(
                [Circle(12, 12, 10), Path("M12 16v-4")],
                [Dot(12, 8)]),

            [AppIconKind.AlertCircle] = StrokeAndFill(
                [Circle(12, 12, 10), Path("M12 8v4")],
                [Dot(12, 16)]),

            [AppIconKind.Split] = Stroke(
                Path("M16 3h5v5M8 3H3v5"),
                Path("M12 22v-8.3a4 4 0 0 0-1.172-2.872L3 3m12 6l6-6")),

            [AppIconKind.Close] = Stroke(
                Path("M18 6L6 18M6 6l12 12")),

            [AppIconKind.Save] = Stroke(
                Path("M15.2 3a2 2 0 0 1 1.4.6l3.8 3.8a2 2 0 0 1 .6 1.4V19a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2z"),
                Path("M17 21v-7a1 1 0 0 0-1-1H8a1 1 0 0 0-1 1v7M7 3v4a1 1 0 0 0 1 1h7")),

            [AppIconKind.RotateCcw] = Stroke(
                Path("M3 12a9 9 0 1 0 9-9a9.75 9.75 0 0 0-6.74 2.74L3 8"),
                Path("M3 3v5h5"))
        };

        return map.ToFrozenDictionary();
    }

    private static IconSpec Stroke(params Geometry[] strokes) =>
        new(FreezeGroup(strokes), null);

    private static IconSpec StrokeAndFill(Geometry[] strokes, Geometry[] fills) =>
        new(FreezeGroup(strokes), FreezeGroup(fills));

    private static Geometry FreezeGroup(Geometry[] items)
    {
        var group = new GeometryGroup();
        foreach (var item in items)
        {
            group.Children.Add(item);
        }

        group.Freeze();
        return group;
    }

    private static Geometry Path(string data)
    {
        var geometry = Geometry.Parse(data);
        geometry.Freeze();
        return geometry;
    }

    private static Geometry Rect(double x, double y, double width, double height, double radius = 0)
    {
        var geometry = new RectangleGeometry(new Rect(x, y, width, height), radius, radius);
        geometry.Freeze();
        return geometry;
    }

    private static Geometry Circle(double cx, double cy, double radius)
    {
        var geometry = new EllipseGeometry(new Point(cx, cy), radius, radius);
        geometry.Freeze();
        return geometry;
    }

    private static Geometry Dot(double cx, double cy) => Circle(cx, cy, 0.95);
}
