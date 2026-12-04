using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DesktopCalendarWidget.Core.Domain;
using DesktopCalendarWidget.Core.Editing;
using DesktopCalendarWidget.Core.Google;
using DesktopCalendarWidget.Infrastructure;
using DesktopCalendarWidget.ViewModels;

namespace DesktopCalendarWidget.Views;

/// <summary>
/// 일정 등록·수정 (설계 §7.4): 제목, 캘린더, 종일, 시작·종료, 반복(+종료), 알림(최대 5), 장소, 메모.
/// 반복 일정을 저장·삭제할 때는 범위(이 일정 / 이후 / 모두)를 물음. Enter = 저장, Esc = 취소.
/// </summary>
public partial class EventEditorWindow : Window
{
    private static readonly CultureInfo Ko = CultureInfo.GetCultureInfo("ko-KR");

    /// <summary>캘린더 ID → 그 캘린더의 계정 편집기</summary>
    private readonly Func<string, CalendarEditor> _editorFor;
    private readonly EventEditContext? _ctx;
    private readonly EventDraft _original;
    private readonly ObservableCollection<ReminderRow> _reminders = new();
    private readonly string? _customRule;
    private TimeSpan _duration;
    private bool _loading = true;
    private bool _busy;

    internal EventEditorWindow(Func<string, CalendarEditor> editorFor, EventEditContext? ctx, EventDraft initial, IReadOnlyList<CalendarInfo> writable)
    {
        InitializeComponent();
        _editorFor = editorFor;
        _ctx = ctx;
        _original = initial;
        Title = ctx is null ? "새 일정" : "일정 수정";
        DeleteButton.Visibility = ctx is null ? Visibility.Collapsed : Visibility.Visible;

        // 캘린더 목록: 쓰기 가능한 것 (읽기 전용 캘린더의 일정이면 그 캘린더만 보여 주고 잠금)
        var calendars = writable.Select(c => new CalendarRow(c.Id, c.Name, DayItemViewModel.BrushFor(c.ColorHex))).ToList();
        bool readOnly = !calendars.Any(c => c.Id == initial.CalendarId);
        if (readOnly) calendars.Insert(0, new CalendarRow(initial.CalendarId, "(읽기 전용 캘린더)", Brushes.Gray));
        CalendarBox.ItemsSource = calendars;
        CalendarBox.SelectedItem = calendars.First(c => c.Id == initial.CalendarId);
        // 반복 일정의 회차는 다른 캘린더로 옮길 수 없음 (구글 제약)
        CalendarBox.IsEnabled = ctx?.IsRecurring != true;

        var times = Enumerable.Range(0, 48).Select(i => TimeSpan.FromMinutes(30 * i).ToString(@"hh\:mm")).ToList();
        StartTime.ItemsSource = times;
        EndTime.ItemsSource = times;

        TitleBox.Text = initial.Title;
        AllDayBox.IsChecked = initial.IsAllDay;
        StartDate.SelectedDate = initial.Start.Date;
        StartTime.Text = initial.Start.ToString("HH:mm");
        EndDate.SelectedDate = initial.IsAllDay ? initial.End.Date.AddDays(-1) : initial.End.Date;   // 종일: 마지막 날 (포함)
        EndTime.Text = initial.End.ToString("HH:mm");
        _duration = initial.End - initial.Start;
        LocationBox.Text = initial.Location ?? "";
        DescriptionBox.Text = initial.Description ?? "";

        _customRule = initial.Repeat.Frequency == RepeatFrequency.Custom ? initial.Repeat.Raw : null;
        FillRepeatItems(initial.Repeat.Frequency);
        RepeatEndBox.SelectedIndex = initial.Repeat.Until is not null ? 1 : initial.Repeat.Count is not null ? 2 : 0;
        UntilDate.SelectedDate = initial.Repeat.Until?.ToDateTime(TimeOnly.MinValue) ?? initial.Start.Date.AddYears(1);
        CountBox.Text = (initial.Repeat.Count ?? 10).ToString(CultureInfo.InvariantCulture);

        DefaultReminderBox.IsChecked = initial.Reminders.UseDefault;
        foreach (int m in initial.Reminders.Minutes) _reminders.Add(new ReminderRow(OptionsFor(initial.IsAllDay, m), m));
        ReminderList.ItemsSource = _reminders;

        if (readOnly || ctx?.Instance.EventType is "birthday" or "fromGmail")
        {
            ReadOnlyNote.Text = ctx?.Instance.EventType == "birthday"
                ? "생일 일정은 구글 연락처에서 바꿀 수 있습니다."
                : "읽기 전용 캘린더의 일정이라 볼 수만 있습니다.";
            ReadOnlyNote.Visibility = Visibility.Visible;
            Form.IsEnabled = false;
            SaveButton.Visibility = Visibility.Collapsed;
            DeleteButton.Visibility = Visibility.Collapsed;
            CancelButton.Content = "닫기";
        }

        _loading = false;
        UpdateVisibility();
        Loaded += (_, _) => { TitleBox.Focus(); TitleBox.SelectAll(); };
    }

    // ------------------------------------------------------------------ 화면 상태

    private bool AllDay => AllDayBox.IsChecked == true;

    private void UpdateVisibility()
    {
        StartTime.Visibility = EndTime.Visibility = AllDay ? Visibility.Collapsed : Visibility.Visible;
        var freq = SelectedFrequency;
        RepeatEndPanel.Visibility = freq is RepeatFrequency.None or RepeatFrequency.Custom ? Visibility.Collapsed : Visibility.Visible;
        UntilDate.Visibility = RepeatEndBox.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        CountBox.Visibility = CountUnit.Visibility = RepeatEndBox.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        bool custom = !(DefaultReminderBox.IsChecked == true);
        ReminderList.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        AddReminderButton.Visibility = custom && _reminders.Count < EventReminders.Max ? Visibility.Visible : Visibility.Collapsed;
    }

    private RepeatFrequency SelectedFrequency => RepeatBox.SelectedItem is RepeatItem r ? r.Frequency : RepeatFrequency.None;

    /// <summary>반복 항목 문구는 시작 날짜에 따라 바뀜 ("매주 화요일", "매월 20일")</summary>
    private void FillRepeatItems(RepeatFrequency select)
    {
        DateTime d = StartDate.SelectedDate ?? DateTime.Today;
        var items = new List<RepeatItem>
        {
            new(RepeatFrequency.None, "반복 안 함"),
            new(RepeatFrequency.Daily, "매일"),
            new(RepeatFrequency.Weekly, $"매주 {Ko.DateTimeFormat.GetDayName(d.DayOfWeek)}"),
            new(RepeatFrequency.Monthly, $"매월 {d.Day}일"),
            new(RepeatFrequency.Yearly, $"매년 {d.Month}월 {d.Day}일"),
        };
        if (_customRule is not null)
            items.Add(new(RepeatFrequency.Custom, "사용자 지정 반복 (구글에서 만든 규칙 유지)"));
        RepeatBox.ItemsSource = items;
        RepeatBox.SelectedItem = items.FirstOrDefault(i => i.Frequency == select) ?? items[0];
    }

    private void OnAllDayChanged(object sender, RoutedEventArgs e)
    {
        foreach (var r in _reminders) r.SetOptions(OptionsFor(AllDay, r.Selected?.Minutes ?? 0));
        UpdateVisibility();
    }

    /// <summary>
    /// 시작을 바꾸면 길이를 유지한 채 종료도 옮김.
    /// 목록에서 시각을 고르면 SelectionChanged가 글자(Text)가 바뀌기 전에 오므로, 글자가 바뀐 뒤에 계산 (3-3 확인 19번)
    /// </summary>
    private void OnStartChanged(object sender, EventArgs e)
    {
        if (_loading) return;
        bool dateChanged = sender == StartDate;
        Dispatcher.BeginInvoke(() => ApplyStartChange(dateChanged), System.Windows.Threading.DispatcherPriority.Background);
    }

    private void ApplyStartChange(bool dateChanged)
    {
        if (_loading) return;
        if (TryReadStart(out var start))
        {
            var end = start + _duration;
            _loading = true;
            EndDate.SelectedDate = AllDay ? end.Date.AddDays(-1) : end.Date;
            EndTime.Text = end.ToString("HH:mm");
            _loading = false;
        }
        if (dateChanged) FillRepeatItems(SelectedFrequency);
    }

    /// <summary>종료를 직접 바꾸면 그 길이를 기억 (다음에 시작을 옮길 때 유지)</summary>
    private void OnEndChanged(object sender, EventArgs e)
    {
        if (_loading) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (!_loading && TryRead(out var start, out var end, quiet: true) && end >= start) _duration = end - start;
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private bool TryReadStart(out DateTime start)
    {
        start = default;
        if (StartDate.SelectedDate is not { } sd) return false;
        if (AllDay) { start = sd.Date; return true; }
        if (!TryTime(StartTime.Text, out var st)) return false;
        start = sd.Date + st;
        return true;
    }

    private void OnRepeatChanged(object sender, SelectionChangedEventArgs e) { if (!_loading) UpdateVisibility(); }
    private void OnRepeatEndChanged(object sender, SelectionChangedEventArgs e) { if (!_loading) UpdateVisibility(); }
    private void OnDefaultReminderChanged(object sender, RoutedEventArgs e)
    {
        if (DefaultReminderBox.IsChecked != true && _reminders.Count == 0)
            _reminders.Add(new ReminderRow(OptionsFor(AllDay, AllDay ? 900 : 10), AllDay ? 900 : 10));
        UpdateVisibility();
    }

    private void OnAddReminder(object sender, RoutedEventArgs e)
    {
        if (_reminders.Count >= EventReminders.Max) return;
        int m = AllDay ? 900 : 10;
        _reminders.Add(new ReminderRow(OptionsFor(AllDay, m), m));
        UpdateVisibility();
    }

    private void OnRemoveReminder(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ReminderRow row }) _reminders.Remove(row);
        UpdateVisibility();
    }

    // ------------------------------------------------------------------ 읽기

    private static bool TryTime(string text, out TimeSpan t)
    {
        t = default;
        text = text.Trim().Replace('.', ':');
        if (TimeSpan.TryParseExact(text, new[] { @"h\:mm", @"hh\:mm", @"h\:m" }, CultureInfo.InvariantCulture, out t) && t < TimeSpan.FromDays(1))
            return true;
        if (int.TryParse(text, out int h) && h is >= 0 and < 24) { t = TimeSpan.FromHours(h); return true; }
        return false;
    }

    private bool TryRead(out DateTime start, out DateTime end, bool quiet)
    {
        start = end = default;
        if (StartDate.SelectedDate is not { } sd || EndDate.SelectedDate is not { } ed) return Fail("날짜를 고르세요.");
        if (AllDay)
        {
            start = sd.Date;
            end = ed.Date.AddDays(1);   // 끝 미포함
            return true;
        }
        if (!TryTime(StartTime.Text, out var st) || !TryTime(EndTime.Text, out var et)) return Fail("시각은 09:30처럼 입력하세요.");
        start = sd.Date + st;
        end = ed.Date + et;
        return true;

        bool Fail(string message)
        {
            if (!quiet) MessageBox.Show(this, message, "일정", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    private EventDraft? ReadDraft()
    {
        if (!TryRead(out var start, out var end, quiet: false)) return null;
        var freq = SelectedFrequency;
        RepeatRule repeat = freq switch
        {
            RepeatFrequency.None => RepeatRule.None,
            RepeatFrequency.Custom => new RepeatRule(RepeatFrequency.Custom, Raw: _customRule),
            _ => RepeatEndBox.SelectedIndex switch
            {
                1 when UntilDate.SelectedDate is { } u => new RepeatRule(freq, _original.Repeat.Interval, Until: DateOnly.FromDateTime(u)),
                2 => int.TryParse(CountBox.Text, out int n) ? new RepeatRule(freq, _original.Repeat.Interval, Count: n) : new RepeatRule(freq, Count: 0),
                _ => new RepeatRule(freq, _original.Repeat.Frequency == freq ? _original.Repeat.Interval : 1),
            },
        };
        var draft = new EventDraft
        {
            Title = TitleBox.Text,
            CalendarId = (CalendarBox.SelectedItem as CalendarRow)?.Id ?? _original.CalendarId,
            IsAllDay = AllDay,
            Start = start,
            End = end,
            Location = string.IsNullOrWhiteSpace(LocationBox.Text) ? null : LocationBox.Text.Trim(),
            Description = string.IsNullOrWhiteSpace(DescriptionBox.Text) ? null : DescriptionBox.Text,
            Reminders = DefaultReminderBox.IsChecked == true
                ? EventReminders.Default
                : new EventReminders(false, _reminders.Where(r => r.Selected is not null).Select(r => r.Selected!.Minutes).Distinct().ToList()),
            Repeat = repeat,
        };
        if (draft.Validate() is { } error)
        {
            MessageBox.Show(this, error, "일정", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
        return draft;
    }

    // ------------------------------------------------------------------ 저장·삭제

    private async void OnSave(object sender, RoutedEventArgs e)
    {
        if (_busy || ReadDraft() is not { } draft) return;

        var scope = EditScope.All;
        if (_ctx?.IsRecurring == true)
        {
            // 반복 규칙을 바꿨으면 "이 일정만"은 의미가 없음
            bool repeatChanged = draft.Repeat != _original.Repeat;
            if (ScopeDialog.Ask(this, "반복 일정 수정", allowThis: !repeatChanged) is not { } chosen) return;
            scope = chosen;
        }
        await Run(() => _editorFor(_ctx?.Shown.CalendarId ?? draft.CalendarId).SaveEventAsync(_ctx, draft, scope), "저장");
    }

    private async void OnDelete(object sender, RoutedEventArgs e)
    {
        if (_busy || _ctx is null) return;
        EditScope scope = EditScope.This;
        if (_ctx.IsRecurring)
        {
            if (ScopeDialog.Ask(this, "반복 일정 삭제", allowThis: true) is not { } chosen) return;
            scope = chosen;
        }
        else if (MessageBox.Show(this, "이 일정을 삭제할까요?", "일정 삭제", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
        {
            return;
        }
        await Run(() => _editorFor(_ctx.Shown.CalendarId).DeleteEventAsync(_ctx, scope), "삭제");
    }

    private async System.Threading.Tasks.Task Run(Func<System.Threading.Tasks.Task> action, string what)
    {
        _busy = true;
        IsEnabled = false;
        Cursor = Cursors.Wait;
        try
        {
            await action();
            Close();
        }
        catch (ArgumentException ex)
        {
            MessageBox.Show(this, ex.Message, "일정", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (OfflineException)
        {
            MessageBox.Show(this, $"오프라인 상태라 {what}하지 못했습니다.\n인터넷에 연결되면 다시 시도하세요.", "일정", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (AuthRequiredException ex)
        {
            MessageBox.Show(this, ex.Message, "일정", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (GoogleApiException ex)
        {
            AppLog.Warn($"일정 {what} 실패: {ex.StatusCode} {ex.Reason}");
            MessageBox.Show(this, ex.StatusCode == 403
                    ? $"이 캘린더의 일정을 {what}할 권한이 없습니다."
                    : $"구글 서버 오류로 {what}하지 못했습니다 ({ex.StatusCode}). 잠시 뒤 다시 시도하세요.",
                "일정", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            AppLog.Error($"일정 {what} 실패", ex);
            MessageBox.Show(this, $"{what}하지 못했습니다. 로그를 확인하세요.", "일정", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _busy = false;
            IsEnabled = true;
            Cursor = null;
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    // ------------------------------------------------------------------ 알림 선택지

    private static IReadOnlyList<ReminderOption> OptionsFor(bool allDay, int current)
    {
        var list = allDay
            ? new List<ReminderOption> { new(0, "당일 0시"), new(900, "전날 오전 9시"), new(2340, "2일 전 오전 9시"), new(9540, "1주 전 오전 9시") }
            : new List<ReminderOption>
            {
                new(0, "시작 시각"), new(5, "5분 전"), new(10, "10분 전"), new(15, "15분 전"), new(30, "30분 전"),
                new(60, "1시간 전"), new(120, "2시간 전"), new(1440, "1일 전"), new(2880, "2일 전"), new(10080, "1주 전"),
            };
        if (list.All(o => o.Minutes != current)) list.Add(new ReminderOption(current, Describe(current)));
        return list.OrderBy(o => o.Minutes).ToList();
    }

    private static string Describe(int m) =>
        m % 10080 == 0 && m > 0 ? $"{m / 10080}주 전" :
        m % 1440 == 0 && m > 0 ? $"{m / 1440}일 전" :
        m % 60 == 0 && m > 0 ? $"{m / 60}시간 전" : $"{m}분 전";

    public sealed record ReminderOption(int Minutes, string Text);

    public sealed class ReminderRow : INotifyPropertyChanged
    {
        private IReadOnlyList<ReminderOption> _options;
        private ReminderOption? _selected;

        public ReminderRow(IReadOnlyList<ReminderOption> options, int minutes)
        {
            _options = options;
            _selected = options.FirstOrDefault(o => o.Minutes == minutes) ?? options.FirstOrDefault();
        }

        public IReadOnlyList<ReminderOption> Options => _options;

        public ReminderOption? Selected
        {
            get => _selected;
            set { _selected = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected))); }
        }

        /// <summary>종일 전환 시 선택지 교체 (가장 가까운 값 유지)</summary>
        public void SetOptions(IReadOnlyList<ReminderOption> options)
        {
            int m = _selected?.Minutes ?? 0;
            _options = options;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Options)));
            Selected = options.OrderBy(o => Math.Abs(o.Minutes - m)).First();
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public sealed record CalendarRow(string Id, string Name, Brush Brush);
    public sealed record RepeatItem(RepeatFrequency Frequency, string Text)
    {
        public override string ToString() => Text;
    }
}
