using System.Windows;
using System.Windows.Controls;
using DesktopCalendarWidget.Core.Editing;

namespace DesktopCalendarWidget.Views;

/// <summary>반복 일정 범위 묻기: 이 일정 / 이 일정 및 이후 일정 / 모든 일정 (구글 캘린더와 같은 문구)</summary>
internal static class ScopeDialog
{
    public static EditScope? Ask(Window owner, string title, bool allowThis)
    {
        var w = new Window
        {
            Title = title,
            Owner = owner,
            Width = 300,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Topmost = true,
            FontFamily = owner.FontFamily,
            FontSize = owner.FontSize,
        };
        var panel = new StackPanel { Margin = new Thickness(16) };
        var rThis = new RadioButton { Content = "이 일정", Margin = new Thickness(0, 0, 0, 6), IsEnabled = allowThis, IsChecked = allowThis };
        var rFollowing = new RadioButton { Content = "이 일정 및 이후 일정", Margin = new Thickness(0, 0, 0, 6), IsChecked = !allowThis };
        var rAll = new RadioButton { Content = "모든 일정" };
        panel.Children.Add(rThis);
        panel.Children.Add(rFollowing);
        panel.Children.Add(rAll);
        panel.Children.Add(new TextBlock
        {
            Text = "\"이 일정 및 이후 일정\"을 고르면 구글에서 반복 일정이 둘로 나뉩니다. 그 뒤 \"모든 일정\"은 고른 회차가 속한 쪽에만 적용됩니다.",
            Foreground = System.Windows.Media.Brushes.Gray, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0),
        });
        if (!allowThis)
            panel.Children.Add(new TextBlock { Text = "반복 규칙을 바꾸면 \"이 일정\"만 바꿀 수 없습니다.", Foreground = System.Windows.Media.Brushes.Gray, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var ok = new Button { Content = "확인", IsDefault = true, MinWidth = 72, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 6, 0) };
        var cancel = new Button { Content = "취소", IsCancel = true, MinWidth = 72, Padding = new Thickness(10, 3, 10, 3) };
        ok.Click += (_, _) => w.DialogResult = true;
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        w.Content = panel;

        if (w.ShowDialog() != true) return null;
        return rThis.IsChecked == true ? EditScope.This : rFollowing.IsChecked == true ? EditScope.Following : EditScope.All;
    }
}
