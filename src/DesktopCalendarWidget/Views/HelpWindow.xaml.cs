using System.Windows;
using System.Windows.Controls;
using DesktopCalendarWidget.Core.Settings;

namespace DesktopCalendarWidget.Views;

/// <summary>사용법 창. 조작 키는 현재 설정값으로 보여 준다.</summary>
public partial class HelpWindow : Window
{
    public HelpWindow(ModifierCombo combo)
    {
        InitializeComponent();
        bool first = true;
        foreach (string key in KeyNames(combo))
        {
            if (!first) KeyPanel.Children.Add(new TextBlock { Text = "+", FontSize = 16, Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center });
            first = false;
            KeyPanel.Children.Add(new Border
            {
                Style = (Style)FindResource("Key"),
                Child = new TextBlock { Text = key, FontSize = 16, FontWeight = FontWeights.Bold },
            });
        }
        KeyPanel.Children.Add(new TextBlock { Text = "누른 채로 클릭", FontSize = 15, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
    }

    private static System.Collections.Generic.IEnumerable<string> KeyNames(ModifierCombo combo)
    {
        if (combo.HasFlag(ModifierCombo.Ctrl)) yield return "Ctrl";
        if (combo.HasFlag(ModifierCombo.Alt)) yield return "왼쪽 Alt";
        if (combo.HasFlag(ModifierCombo.Shift)) yield return "Shift";
        if (combo.HasFlag(ModifierCombo.Win)) yield return "Win";
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
