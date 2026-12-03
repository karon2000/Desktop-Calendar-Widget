using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace DesktopCalendarWidget.Controls;

/// <summary>색 고르기: 견본 버튼(누르면 팔레트) + #RRGGBB 입력칸</summary>
internal sealed class ColorField : StackPanel
{
    private static readonly string[] Palette =
    {
        "#FFFFFF", "#E0E0E0", "#9E9E9E", "#616161", "#303030", "#000000",
        "#D50000", "#E67C73", "#F4511E", "#F6BF26", "#FFC24A", "#FFFFC0",
        "#33B679", "#0B8043", "#039BE5", "#2A7FA8", "#3F51B5", "#6D8FE0",
        "#7986CB", "#8E24AA", "#A0603A", "#795548", "#1E3A5F", "#3A5F3A",
    };

    private readonly Border _swatch;
    private readonly TextBox _text;
    private readonly Popup _popup;
    private string _value = "#FFFFFF";
    private bool _updating;

    /// <summary>올바른 색으로 바뀌었을 때만 발생</summary>
    public event Action<string>? ValueChanged;

    public ColorField()
    {
        Orientation = Orientation.Horizontal;
        _swatch = new Border
        {
            Width = 30, Height = 20, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
        };
        var button = new Button { Content = _swatch, Padding = new Thickness(2), ToolTip = "색 고르기" };
        _text = new TextBox { Width = 76, Margin = new Thickness(6, 0, 0, 0), VerticalContentAlignment = VerticalAlignment.Center };
        _text.TextChanged += (_, _) => OnTextChanged();

        var grid = new UniformGrid { Columns = 6, Margin = new Thickness(4) };
        foreach (string hex in Palette)
        {
            var b = new Button
            {
                Width = 24, Height = 24, Margin = new Thickness(2), ToolTip = hex,
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)),
                BorderBrush = Brushes.Gray,
            };
            b.Click += (_, _) => { _popup!.IsOpen = false; Value = hex; ValueChanged?.Invoke(hex); };
            grid.Children.Add(b);
        }
        _popup = new Popup
        {
            Child = new Border { Background = Brushes.White, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Child = grid },
            PlacementTarget = button, StaysOpen = false, AllowsTransparency = true,
        };
        button.Click += (_, _) => _popup.IsOpen = true;

        Children.Add(button);
        Children.Add(_text);
        Children.Add(_popup);
    }

    public string Value
    {
        get => _value;
        set
        {
            _value = Normalize(value) ?? _value;
            _updating = true;
            _text.Text = _value;
            _updating = false;
            _swatch.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(_value));
        }
    }

    private void OnTextChanged()
    {
        if (_updating) return;
        if (Normalize(_text.Text) is not { } hex) return;
        _value = hex;
        _swatch.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        ValueChanged?.Invoke(hex);
    }

    /// <summary>#RGB·#RRGGBB만 받아 대문자 #RRGGBB로</summary>
    private static string? Normalize(string? text)
    {
        string t = (text ?? "").Trim();
        if (!t.StartsWith('#')) t = "#" + t;
        if (t.Length == 4) t = $"#{t[1]}{t[1]}{t[2]}{t[2]}{t[3]}{t[3]}";
        if (t.Length != 7) return null;
        for (int i = 1; i < 7; i++)
            if (!Uri.IsHexDigit(t[i])) return null;
        return t.ToUpperInvariant();
    }
}
