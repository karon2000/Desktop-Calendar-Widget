using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using DesktopCalendarWidget.Core.Data;
using DesktopCalendarWidget.Core.Domain;
using DesktopCalendarWidget.Core.Google;
using DesktopCalendarWidget.Core.Sync;
using DesktopCalendarWidget.Infrastructure;

namespace DesktopCalendarWidget.Views;

/// <summary>② 기간 불러오기: 시작 월~끝 월 (최대 36개월), 진행률, 취소</summary>
public partial class RangeImportWindow : Window
{
    private readonly ICalendarDataSource _source;
    private CancellationTokenSource? _cts;

    internal RangeImportWindow(ICalendarDataSource source, YearMonth viewed)
    {
        InitializeComponent();
        _source = source;

        int thisYear = DateTime.Today.Year;
        var years = Enumerable.Range(thisYear - 5, 16).Select(y => $"{y}년").ToList();
        var months = Enumerable.Range(1, 12).Select(m => $"{m}월").ToList();
        FromYear.ItemsSource = years;
        ToYear.ItemsSource = years;
        FromMonth.ItemsSource = months;
        ToMonth.ItemsSource = months;

        Select(viewed, FromYear, FromMonth);
        Select(viewed.AddMonths(11), ToYear, ToMonth);
        Closing += (_, e) => { if (_cts is not null) { _cts.Cancel(); } };
        UpdateRangeText();

        void Select(YearMonth m, ComboBox y, ComboBox mo)
        {
            y.SelectedItem = $"{m.Year}년";
            mo.SelectedIndex = m.Month - 1;
        }
    }

    private YearMonth? Read(ComboBox year, ComboBox month) =>
        year.SelectedItem is string y && month.SelectedIndex >= 0
            ? new YearMonth(int.Parse(y.TrimEnd('년')), month.SelectedIndex + 1)
            : null;

    private void OnRangeChanged(object sender, SelectionChangedEventArgs e) => UpdateRangeText();

    private void UpdateRangeText()
    {
        if (RangeText is null || StartButton is null) return;
        if (Read(FromYear, FromMonth) is not { } from || Read(ToYear, ToMonth) is not { } to) return;
        if (to < from) (from, to) = (to, from);
        int count = (to.Year * 12 + to.Month) - (from.Year * 12 + from.Month) + 1;
        bool ok = count <= SyncWindowPlanner.MaxImportMonths;
        RangeText.Text = ok ? $"{from.Year}년 {from.Month}월 ~ {to.Year}년 {to.Month}월 ({count}개월)"
                            : $"{count}개월 — 최대 {SyncWindowPlanner.MaxImportMonths}개월까지 가능합니다";
        RangeText.Foreground = ok ? System.Windows.Media.Brushes.Black : System.Windows.Media.Brushes.Firebrick;
        StartButton.IsEnabled = ok && _cts is null;
    }

    private async void OnStart(object sender, RoutedEventArgs e)
    {
        if (Read(FromYear, FromMonth) is not { } from || Read(ToYear, ToMonth) is not { } to) return;
        if (!_source.Status.IsSignedIn)
        {
            MessageBox.Show(this, "먼저 상단 ④ 계정 아이콘에서 구글에 로그인하세요.", "기간 불러오기");
            return;
        }

        _cts = new CancellationTokenSource();
        StartButton.IsEnabled = false;
        SetInputsEnabled(false);
        CloseButton.Content = "취소";
        Progress.Value = 0;
        StatusText.Text = "받는 중…";
        var progress = new Progress<(int Done, int Total)>(p =>
        {
            Progress.Value = p.Total == 0 ? 1 : (double)p.Done / p.Total;
            StatusText.Text = $"받는 중… {p.Done}/{p.Total}";
        });

        try
        {
            await _source.ImportRangeAsync(from, to, progress, _cts.Token);
            Progress.Value = 1;
            StatusText.Text = "완료했습니다. 해당 달로 이동하면 바로 표시됩니다.";
            AppLog.Info("기간 불러오기 완료");
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "취소했습니다. 이미 받은 달은 보관됩니다.";
        }
        catch (OfflineException)
        {
            StatusText.Text = "오프라인 상태라 받을 수 없습니다.";
        }
        catch (AuthRequiredException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            AppLog.Error("기간 불러오기 실패", ex);
            StatusText.Text = "일부를 받지 못했습니다. 잠시 뒤 다시 시도하세요.";
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            CloseButton.Content = "닫기";
            SetInputsEnabled(true);
            UpdateRangeText();
        }
    }

    private void SetInputsEnabled(bool enabled)
    {
        FromYear.IsEnabled = FromMonth.IsEnabled = ToYear.IsEnabled = ToMonth.IsEnabled = enabled;
    }

    private void OnCloseOrCancel(object sender, RoutedEventArgs e)
    {
        if (_cts is not null) { _cts.Cancel(); return; }
        Close();
    }
}
