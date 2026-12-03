using System;
using System.Windows;
using System.Windows.Media;
using DesktopCalendarWidget.Core.Calendar;

namespace DesktopCalendarWidget.Controls;

/// <summary>
/// 달력 격자 위에 월 경계 굵은 선(계단 모양)을 그린다 (설계 문서 §1.3).
/// 칸 테두리와 분리해 그려야 계단 모양이 끊기지 않는다. 마우스 입력은 받지 않음.
/// "N월" 탭은 1일 칸의 머리 줄 오른쪽에 붙인다 (요일 머리·날짜 글자와 겹치지 않게).
/// </summary>
public sealed class MonthBoundaryOverlay : FrameworkElement
{
    public static readonly DependencyProperty GridProperty = DependencyProperty.Register(
        nameof(Grid), typeof(MonthGrid), typeof(MonthBoundaryOverlay),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LineBrushProperty = DependencyProperty.Register(
        nameof(LineBrush), typeof(Brush), typeof(MonthBoundaryOverlay),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    public MonthGrid? Grid
    {
        get => (MonthGrid?)GetValue(GridProperty);
        set => SetValue(GridProperty, value);
    }

    public Brush LineBrush
    {
        get => (Brush)GetValue(LineBrushProperty);
        set => SetValue(LineBrushProperty, value);
    }

    public MonthBoundaryOverlay()
    {
        IsHitTestVisible = false;
        ClipToBounds = false;
        SnapsToDevicePixels = true;
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == System.Windows.Documents.TextElement.FontSizeProperty) InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var grid = Grid;
        if (grid is null || ActualWidth <= 0 || ActualHeight <= 0) return;

        double cw = ActualWidth / 7.0;
        double ch = ActualHeight / grid.Rows;
        double thickness = Math.Max(2.0, TextElement.GetFontSize(this) / 6.0);

        var pen = new Pen(LineBrush, thickness) { StartLineCap = PenLineCap.Square, EndLineCap = PenLineCap.Square };
        pen.Freeze();
        foreach (var l in grid.Boundaries)
            dc.DrawLine(pen, new Point(l.X1 * cw, l.Y1 * ch), new Point(l.X2 * cw, l.Y2 * ch));
    }
}

/// <summary>상속된 글꼴 속성 읽기용</summary>
internal static class TextElement
{
    public static double GetFontSize(DependencyObject d) => System.Windows.Documents.TextElement.GetFontSize(d);
    public static FontFamily GetFontFamily(DependencyObject d) => System.Windows.Documents.TextElement.GetFontFamily(d);
}
