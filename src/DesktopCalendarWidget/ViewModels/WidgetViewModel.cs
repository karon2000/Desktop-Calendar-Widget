using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DesktopCalendarWidget.Core.Calendar;
using DesktopCalendarWidget.Core.Data;
using DesktopCalendarWidget.Core.Domain;
using DesktopCalendarWidget.Core.Google;
using DesktopCalendarWidget.Core.Sync;
using DesktopCalendarWidget.Core.Settings;
using DesktopCalendarWidget.Infrastructure;

namespace DesktopCalendarWidget.ViewModels;

/// <summary>위젯 본체 (상단 바 + 달력 격자 + 할 일 패널)</summary>
public sealed partial class WidgetViewModel : ObservableObject
{
    private static readonly CultureInfo Ko = CultureInfo.GetCultureInfo("ko-KR");

    private readonly ICalendarDataSource _source;
    private readonly AppSettings _settings;
    private readonly Action _saveSettings;
    private readonly SynchronizationContext? _ui;
    private CalendarSnapshot _snapshot = CalendarSnapshot.Empty;
    private int _refreshPending;
    private DateOnly _today = DateOnly.FromDateTime(DateTime.Today);

    public WidgetViewModel(ICalendarDataSource source, AppSettings settings, Action saveSettings)
    {
        _source = source;
        _settings = settings;
        _saveSettings = saveSettings;
        _ui = SynchronizationContext.Current;
        _source.Changed += OnSourceChanged;
        TaskPanel = new TaskPanelViewModel(settings.TaskPanel, saveSettings);
        _isTaskPanelOpen = settings.TaskPanel.IsOpen;
        _viewedMonth = YearMonth.From(_today);
        RebuildGrid();
        ComposeCells();   // 데이터가 오기 전에도 빈 달력부터 그림
        OnViewedMonthChanged(_viewedMonth);
        UpdateStatus();
    }

    public TaskPanelViewModel TaskPanel { get; }
    public ObservableCollection<WeekdayHeader> WeekdayHeaders { get; } = new();

    /// <summary>한 번에 교체 (칸을 하나씩 추가하면 레이아웃이 42번 다시 계산됨)</summary>
    [ObservableProperty] private IReadOnlyList<DayCellViewModel> _cells = Array.Empty<DayCellViewModel>();
    [ObservableProperty] private YearMonth _viewedMonth;
    [ObservableProperty] private MonthGrid? _grid;
    /// <summary>막대 배치 (EventLayer가 그림)</summary>
    [ObservableProperty] private MonthLayout _layout = MonthLayout.Empty;
    [ObservableProperty] private int _rows = 5;
    [ObservableProperty] private string _yearText = "";
    [ObservableProperty] private string _monthText = "";
    [ObservableProperty] private bool _isTaskPanelOpen;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _needsLogin;
    [ObservableProperty] private bool _syncFailed;
    [ObservableProperty] private bool _isOffline;
    [ObservableProperty] private string _statusDescription = "";

    /// <summary>칸 하나에 들어가는 항목 줄 수 (화면 크기에 따라 View가 설정)</summary>
    [ObservableProperty] private int _maxLines = 3;

    /// <summary>할 일 패널 열림/닫힘 요청 → View가 창 크기·위치를 조정</summary>
    public event Action<bool>? TaskPanelToggled;
    /// <summary>아직 구현되지 않은 기능 안내 등</summary>
    public event Action<string>? NoticeRequested;
    public event Action? MenuRequested;
    public event Action? AccountRequested;
    /// <summary>일정 편집 창: (기존 일정 또는 null, 새 일정 날짜)</summary>
    public event Action<CalendarEvent?, DateOnly>? EventEditRequested;
    /// <summary>할 일 편집 창: (기존 할 일 또는 null, 새 할 일 마감일)</summary>
    public event Action<TaskItem?, DateOnly?>? TaskEditRequested;
    public event Action? ImportRangeRequested;
    public event Action? SettingsRequested;

    /// <summary>일정·할 일 편집 창이 열려 있으면 그 창을 앞으로 가져오고 true (App이 연결)</summary>
    public Func<bool>? FocusOpenEditor { get; set; }

    public void OpenSettings() => SettingsRequested?.Invoke();

    public event Action? HelpRequested;
    public void OpenHelp() => HelpRequested?.Invoke();

    /// <summary>설정 창에서 바뀐 값 반영 (주 시작 요일·음력·색 등)</summary>
    public void ReapplySettings()
    {
        RebuildGrid();
        ShowSnapshot();
    }

    // ------------------------------------------------------------------ 명령

    [RelayCommand] private Task PreviousMonth() => GoToMonth(ViewedMonth.AddMonths(-1));
    [RelayCommand] private Task NextMonth() => GoToMonth(ViewedMonth.AddMonths(1));
    [RelayCommand] private Task GoToday() => GoToMonth(YearMonth.From(_today));
    [RelayCommand] private Task SelectYear(int year) => GoToMonth(new YearMonth(year, ViewedMonth.Month));
    [RelayCommand] private Task SelectMonth(int month) => GoToMonth(new YearMonth(ViewedMonth.Year, month));

    public bool IsViewingTodayMonth => ViewedMonth == YearMonth.From(_today);

    partial void OnViewedMonthChanged(YearMonth value)
    {
        YearText = $"{value.Year}년";
        MonthText = $"{value.Month}월";
        OnPropertyChanged(nameof(IsViewingTodayMonth));
    }
    [RelayCommand] private Task Refresh() => SyncNowAsync();

    [RelayCommand]
    private void ToggleTaskPanel()
    {
        IsTaskPanelOpen = !IsTaskPanelOpen;
        _settings.TaskPanel.IsOpen = IsTaskPanelOpen;
        _saveSettings();
        TaskPanelToggled?.Invoke(IsTaskPanelOpen);
    }

    [RelayCommand]
    private async Task ToggleTask(TaskItem? task)
    {
        if (task is null) return;
        try
        {
            await _source.SetTaskCompletedAsync(task, !task.IsCompleted);
            AppLog.Info($"할 일 {(task.IsCompleted ? "미완료" : "완료")} 처리");
        }
        catch (OfflineException)
        {
            NoticeRequested?.Invoke("오프라인 상태에서는 할 일을 바꿀 수 없습니다.\n인터넷에 연결되면 다시 시도하세요.");
        }
        catch (AuthRequiredException ex)
        {
            NoticeRequested?.Invoke(ex.Message + "\n\n상단 ④ 계정 아이콘에서 로그인하세요.");
        }
        catch (Exception ex)
        {
            AppLog.Error("할 일 완료 처리 실패", ex);
            NoticeRequested?.Invoke("할 일 상태를 바꾸지 못했습니다. 잠시 뒤 다시 시도하세요.");
        }
        ShowSnapshot();
    }

    [RelayCommand]
    private void AddTask() => TaskEditRequested?.Invoke(null, null);

    /// <summary>새 일정 기본 날짜: 오늘을 보고 있으면 오늘, 아니면 보는 달 1일</summary>
    public DateOnly DefaultNewDate => IsViewingTodayMonth ? _today : ViewedMonth.FirstDay;

    public void AddEvent(DateOnly date) => EventEditRequested?.Invoke(null, date);
    public void AddTaskOn(DateOnly? due) => TaskEditRequested?.Invoke(null, due);
    public void EditTask(TaskItem task) => TaskEditRequested?.Invoke(task, task.Due);

    /// <summary>칸의 막대·목록 줄 클릭</summary>
    public void EditItem(DayItem item, DateOnly date)
    {
        if (item.Task is { } t) EditTask(t);
        else if (item.Event is { } e) EventEditRequested?.Invoke(e, date);
    }

    [RelayCommand]
    private void ImportRange() => ImportRangeRequested?.Invoke();

    [RelayCommand]
    private void Account() => AccountRequested?.Invoke();

    [RelayCommand]
    private void Menu() => MenuRequested?.Invoke();

    // ------------------------------------------------------------------ 달 이동·불러오기

    public Task GoToMonth(YearMonth month)
    {
        if (month == ViewedMonth && Grid is not null) return Task.CompletedTask;
        ViewedMonth = month;
        RebuildGrid();
        ShowSnapshot();      // 가진 데이터(캐시)로 먼저 그림
        // 그 달 ±1개월을 뒤에서 받아옴 (최근 2분 안에 받은 달은 건너뜀). 끝나면 Changed → 다시 그림.
        // 기다리지 않음: 기다리면 동기화 동안 ◀ ▶ 버튼이 비활성화됨
        _ = _source.SyncAsync(SyncWindowPlanner.Around(month), full: false);
        return Task.CompletedTask;
    }

    /// <summary>주기 동기화·지금 동기화: 보고 있는 달 ±1 + 오늘이 있는 달 ±1 + 캘린더 목록 + 할 일</summary>
    public Task SyncNowAsync() =>
        _source.SyncAsync(SyncWindowPlanner.Periodic(ViewedMonth, YearMonth.From(_today)), full: true);

    /// <summary>가진 데이터로 화면을 다시 그림 (네트워크 없음)</summary>
    public void ShowSnapshot()
    {
        if (Grid is null) return;
        try
        {
            _snapshot = _source.GetSnapshot(Grid.FirstDate, Grid.LastDate);
        }
        catch (Exception ex)
        {
            AppLog.Error("화면 데이터 만들기 실패", ex);
        }
        ComposeCells();
        TaskPanel.Update(_snapshot.TaskLists, _snapshot.Tasks, _settings.Appearance.TaskBarColor);
        UpdateStatus();
    }

    /// <summary>동기화 스레드에서 연달아 와도 화면은 한 번만 다시 그림</summary>
    private void OnSourceChanged(object? sender, EventArgs e)
    {
        if (Interlocked.Exchange(ref _refreshPending, 1) == 1) return;
        void Run(object? _)
        {
            Interlocked.Exchange(ref _refreshPending, 0);
            ShowSnapshot();
        }
        if (_ui is null) Run(null); else _ui.Post(Run, null);
    }

    /// <summary>1분마다 호출 — 날짜가 바뀌면 제목·오늘 표시 갱신</summary>
    public void Tick()
    {
        var now = DateOnly.FromDateTime(DateTime.Today);
        if (now == _today) return;
        bool wasViewingToday = ViewedMonth == YearMonth.From(_today);
        _today = now;
        OnPropertyChanged(nameof(IsViewingTodayMonth));
        AppLog.Info("날짜 변경 → 오늘 표시 갱신");
        if (wasViewingToday && ViewedMonth != YearMonth.From(now))
            _ = GoToMonth(YearMonth.From(now));   // 오늘 보던 중 달이 바뀌면 따라감
        else
            ComposeCells();
        TaskPanel.Update(_snapshot.TaskLists, _snapshot.Tasks, _settings.Appearance.TaskBarColor);
    }

    partial void OnMaxLinesChanged(int value) => ComposeCells();

    // ------------------------------------------------------------------ 계산

    private void UpdateStatus()
    {
        var s = _source.Status;
        NeedsLogin = !s.IsSignedIn;
        IsOffline = s.IsOffline;
        IsLoading = s.IsSyncing;
        SyncFailed = s.LastSyncFailed;
        StatusDescription = s.Description;
    }

    private void RebuildGrid()
    {
        var a = _settings.Appearance;
        Grid = MonthGridBuilder.Build(ViewedMonth, a.FirstDayOfWeek);
        Rows = Grid.Rows;

        WeekdayHeaders.Clear();
        foreach (var day in Grid.ColumnDays)
            WeekdayHeaders.Add(new WeekdayHeader(Ko.DateTimeFormat.GetDayName(day), day is DayOfWeek.Saturday or DayOfWeek.Sunday));

    }

    private void ComposeCells()
    {
        if (Grid is null) return;
        var a = _settings.Appearance;

        var calendarColors = _snapshot.Calendars.ToDictionary(c => c.Id, c =>
            _settings.Account.CalendarColors.TryGetValue(c.Id, out var custom) ? custom : c.ColorHex);
        string ColorOf(CalendarEvent e) =>
            e.ColorHex ?? (calendarColors.TryGetValue(e.CalendarId, out var c) ? c : "#888888");

        var holidaysByDate = _snapshot.Holidays
            .Where(h => h.Kind == HolidayKind.Public)
            .GroupBy(h => h.Date)
            .ToDictionary(g => g.Key, g => string.Join("·", g.Select(h => h.Name).Distinct()));

        var tasks = _settings.Behavior.ShowTasksOnCalendar ? _snapshot.Tasks : (IReadOnlyList<TaskItem>)Array.Empty<TaskItem>();
        var eventsInRange = _snapshot.Events;

        var cells = new List<DayCellViewModel>(Grid.Cells.Count);
        foreach (var c in Grid.Cells)
        {
            string? holiday = holidaysByDate.GetValueOrDefault(c.Date);
            // 칸 안 막대는 MonthLayout이 배치. 여기서는 그날 전체 목록(칸 클릭 창)만
            var items = DayItemsComposer.Compose(c.Date, eventsInRange, tasks, ColorOf, a.TaskBarColor, int.MaxValue);
            cells.Add(new DayCellViewModel
            {
                Date = c.Date,
                Row = c.Row,
                Column = c.Column,
                IsInViewedMonth = c.IsInViewedMonth,
                IsToday = c.Date == _today,
                IsWeekendColumn = c.Date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday,
                LunarText = a.ShowLunar ? LunarDateService.ToLunar(c.Date)?.Format() : null,
                HolidayText = holiday,
                Items = Array.Empty<DayItemViewModel>(),
                AllItems = items.All,
            });
        }

        // 공휴일이 있는 주는 날짜 아래 한 줄을 공휴일 이름에 내줌
        Layout = MonthLayoutBuilder.Build(Grid, eventsInRange, tasks, ColorOf, a.TaskBarColor,
            d => holidaysByDate.ContainsKey(d), MaxLines);
        Cells = cells;
    }
}
