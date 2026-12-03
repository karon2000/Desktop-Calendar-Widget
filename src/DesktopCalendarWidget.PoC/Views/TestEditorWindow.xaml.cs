using System;
using System.Windows;
using DesktopCalendarWidget.PoC.Infrastructure;

namespace DesktopCalendarWidget.PoC.Views;

public partial class TestEditorWindow : Window
{
    public TestEditorWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => TitleBox.Focus();
        Closed += (_, _) => PocLog.Info("입력 창 닫힘");
    }

    /// <summary>
    /// IsCancel 버튼은 ShowDialog()로 연 창에서만 창을 닫는다. 이 창은 Show()로 열기 때문에
    /// (위젯이 계속 클릭 통과로 동작하도록) Esc/취소 시 직접 닫아야 한다.
    /// </summary>
    private void OnCancel(object sender, RoutedEventArgs e)
    {
        PocLog.Info("입력 창 취소 (Esc 또는 취소 버튼)");
        Close();
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        // 개인 내용은 로그에 남기지 않음 — 글자 수만 기록
        PocLog.Info($"입력 창 저장: {TitleBox.Text.Length}글자 입력됨");
        Close();
    }
}
