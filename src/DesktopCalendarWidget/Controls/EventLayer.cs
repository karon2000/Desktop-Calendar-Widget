using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using DesktopCalendarWidget.Core.Calendar;
using DesktopCalendarWidget.ViewModels;

namespace DesktopCalendarWidget.Controls;

/// <summary>
/// 날짜 칸 위에 그리는 층: 칸 사이 얇은 선 + 일정·할 일 색 막대(구글 캘린더처럼 막대 안에 글자) + "+N".
/// 칸마다 컨트롤을 만들지 않고 한 번에 그려서 가볍다. 마우스 입력은 받지 않음 — 칸 클릭 처리에서 HitTest로 막대를 찾음.
/// </summary>
public sealed class EventLayer : FrameworkElement
{
    private const double CellPadTop = 1;      // 칸 템플릿의 DockPanel Margin 위쪽과 같게
    private const double ChipInset = 2;       // 막대 끝과 칸 경계 사이
    private const double TextPad = 4;

    public static readonly DependencyProperty LayoutProperty = DependencyProperty.Register(
        nameof(Layout), typeof(MonthLayout), typeof(EventLayer),
        new FrameworkPropertyMetadata(MonthLayout.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty RowsProperty = DependencyProperty.Register(
        nameof(Rows), typeof(int), typeof(EventLayer),
        new FrameworkPropertyMetadata(5, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LineHeightProperty = DependencyProperty.Register(
        nameof(LineHeight), typeof(double), typeof(EventLayer),
        new FrameworkPropertyMetadata(16.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty GridLineBrushProperty = DependencyProperty.Register(
        nameof(GridLineBrush), typeof(Brush), typeof(EventLayer),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontSizeProperty =
        System.Windows.Documents.TextElement.FontSizeProperty.AddOwner(typeof(EventLayer),
            new FrameworkPropertyMetadata(12.0, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontFamilyProperty =
        System.Windows.Documents.TextElement.FontFamilyProperty.AddOwner(typeof(EventLayer),
            new FrameworkPropertyMetadata(SystemFonts.MessageFontFamily, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ForegroundProperty =
        System.Windows.Documents.TextElement.ForegroundProperty.AddOwner(typeof(EventLayer),
            new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    public MonthLayout Layout { get => (MonthLayout)GetValue(LayoutProperty); set => SetValue(LayoutProperty, value); }
    public int Rows { get => (int)GetValue(RowsProperty); set => SetValue(RowsProperty, value); }
    public double LineHeight { get => (double)GetValue(LineHeightProperty); set => SetValue(LineHeightProperty, value); }
    public Brush? GridLineBrush { get => (Brush?)GetValue(GridLineBrushProperty); set => SetValue(GridLineBrushProperty, value); }
    public double FontSize { get => (double)GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
    public FontFamily FontFamily { get => (FontFamily)GetValue(FontFamilyProperty); set => SetValue(FontFamilyProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    public EventLayer()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;
    }

    private double CellW => ActualWidth / 7.0;
    private double CellH => ActualHeight / Math.Max(1, Rows);

    /// <summary>막대 하나의 사각형 (칸 경계에서 ChipInset만큼 안쪽, 이어지는 쪽은 경계까지)</summary>
    private Rect ChipRect(RowLayout row, LaneItem item)
    {
        double lh = LineHeight;
        double top = row.Row * CellH + CellPadTop + lh * (row.HasHolidayLine ? 2 : 1) + item.Lane * lh;
        double left = item.Column * CellW + (item.ContinuesLeft ? 0 : ChipInset);
        double right = (item.Column + item.Span) * CellW - (item.ContinuesRight ? 0 : ChipInset);
        return new Rect(left, top + 1, Math.Max(0, right - left), Math.Max(0, lh - 2));
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        double cw = CellW, ch = CellH;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // 칸 사이 얇은 선 (반투명 흰색)
        if (GridLineBrush is { } lineBrush)
        {
            var pen = new Pen(lineBrush, 1);
            pen.Freeze();
            double half = 0.5;   // 1px 선을 픽셀 경계에 맞춤
            for (int c = 1; c < 7; c++)
            {
                double x = Math.Round(c * cw) + half;
                dc.DrawLine(pen, new Point(x, 0), new Point(x, ActualHeight));
            }
            for (int r = 1; r < Rows; r++)
            {
                double y = Math.Round(r * ch) + half;
                dc.DrawLine(pen, new Point(0, y), new Point(ActualWidth, y));
            }
        }

        var layout = Layout;
        if (layout is null) return;
        var typeface = new Typeface(FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var bold = new Typeface(FontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        double fontSize = FontSize * 0.95;

        foreach (var row in layout.Rows)
        {
            foreach (var item in row.Items)
            {
                Rect r = ChipRect(row, item);
                if (r.Width < 4 || r.Height < 4) continue;
                var fill = DayItemViewModel.BrushFor(item.Item.ColorHex);
                bool completed = item.Item.IsCompleted;

                if (completed) dc.PushOpacity(0.55);
                // 이어지는 쪽은 모서리를 둥글게 하지 않음: 둥근 사각형을 그쪽으로 늘린 뒤 잘라냄
                double radius = Math.Min(4, r.Height / 3);
                var drawRect = new Rect(
                    r.X - (item.ContinuesLeft ? radius : 0), r.Y,
                    r.Width + (item.ContinuesLeft ? radius : 0) + (item.ContinuesRight ? radius : 0), r.Height);
                dc.PushClip(new RectangleGeometry(r));
                dc.DrawRoundedRectangle(fill, null, drawRect, radius, radius);

                var textBrush = TextOn(item.Item.ColorHex);
                string label = item.Item.Kind == DayItemKind.Task
                    ? $"{(completed ? "☑" : "☐")} {item.Label}"
                    : item.Label;
                var ft = new FormattedText(label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, fontSize, textBrush, dpi)
                {
                    MaxTextWidth = Math.Max(1, r.Width - TextPad * 2),
                    MaxLineCount = 1,
                    Trimming = TextTrimming.CharacterEllipsis,
                };
                if (completed) ft.SetTextDecorations(TextDecorations.Strikethrough);
                dc.DrawText(ft, new Point(r.X + TextPad, r.Y + (r.Height - ft.Height) / 2));
                dc.Pop();
                if (completed) dc.Pop();
            }

            // "+N": 그 칸의 마지막 줄
            for (int c = 0; c < row.Overflow.Count; c++)
            {
                int n = row.Overflow[c];
                if (n <= 0) continue;
                int lane = Math.Max(0, row.Lanes - 1);
                double top = row.Row * ch + CellPadTop + LineHeight * (row.HasHolidayLine ? 2 : 1) + lane * LineHeight;
                var ft = new FormattedText($"+{n}", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, bold, fontSize, Foreground, dpi);
                dc.DrawText(ft, new Point(c * cw + TextPad + ChipInset, top + (LineHeight - ft.Height) / 2));
            }
        }
    }

    /// <summary>막대 색에 따라 흰 글자 / 검은 글자 (밝은 색 막대에서도 읽히게)</summary>
    private static Brush TextOn(string hex)
    {
        var c = DayItemViewModel.BrushFor(hex).Color;
        double lum = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;
        return lum > 0.68 ? DarkText : Brushes.White;
    }

    private static readonly Brush DarkText = Freeze(new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x20)));
    private static Brush Freeze(Brush b) { b.Freeze(); return b; }

    /// <summary>점 p(이 층 기준)에 있는 막대와, 할 일의 ☐ 부분을 눌렀는지</summary>
    public (LaneItem? Item, bool OnCheck) HitTest(Point p)
    {
        var layout = Layout;
        if (layout is null) return (null, false);
        foreach (var row in layout.Rows)
            foreach (var item in row.Items)
            {
                Rect r = ChipRect(row, item);
                if (!r.Contains(p)) continue;
                bool onCheck = item.Item.Kind == DayItemKind.Task && p.X <= r.X + TextPad + FontSize * 1.4;
                return (item, onCheck);
            }
        return (null, false);
    }
}
