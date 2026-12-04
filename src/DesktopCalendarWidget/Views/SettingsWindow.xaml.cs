using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using DesktopCalendarWidget.Controls;
using DesktopCalendarWidget.Core.Domain;
using DesktopCalendarWidget.Core.Google;
using DesktopCalendarWidget.Core.Settings;
using DesktopCalendarWidget.Core.Sync;
using DesktopCalendarWidget.Infrastructure;

namespace DesktopCalendarWidget.Views;

/// <summary>
/// 설정 창 (설계 문서 §8). 값을 바꾸면 바로 설정 객체에 넣고 위젯에 반영(미리보기),
/// [저장]이면 파일에 쓰고 자동 실행을 적용, [취소]·닫기면 열 때의 값으로 되돌린다.
/// 표시할 캘린더·할 일 목록은 계정 창이 맡으므로 여기서는 건드리지 않는다.
/// </summary>
public partial class SettingsWindow : Window
{
    private static readonly int[] Intervals = { 1, 2, 5, 10, 15, 30, 60 };

    private readonly AppSettings _settings;
    private readonly Action _preview;
    private readonly Action _save;
    private readonly AccountHub? _hub;

    // 열 때의 값 (취소용)
    private readonly AppearanceSettings _origAppearance;
    private readonly BehaviorSettings _origBehavior;
    private readonly SystemSettings _origSystem;
    private readonly string _origDefaultCalendar;
    private readonly string _origDefaultList;
    private readonly Dictionary<string, string> _origCalendarColors;

    private readonly List<(Func<AppearanceSettings, string> Get, Action<AppearanceSettings, string> Set, ColorField Field)> _colors = new();
    private readonly DispatcherTimer _usageTimer;
    private TimeSpan _lastCpu;
    private DateTime _lastSample;
    private bool _loading;
    private bool _saved;

    internal SettingsWindow(AppSettings settings, AccountHub? hub, Action preview, Action save)
    {
        _settings = settings;
        _hub = hub;
        _preview = preview;
        _save = save;
        _origAppearance = SettingsTools.Clone(settings.Appearance);
        _origBehavior = SettingsTools.Clone(settings.Behavior);
        _origSystem = SettingsTools.Clone(settings.System);
        _origDefaultCalendar = settings.Account.DefaultCalendarId;
        _origDefaultList = settings.Account.DefaultTaskListId;
        _origCalendarColors = new Dictionary<string, string>(settings.Account.CalendarColors);

        // XAML을 읽는 동안 슬라이더가 0 → 최소값(8)으로 보정되며 ValueChanged가 오므로 그동안 무시
        _loading = true;
        InitializeComponent();
        _loading = false;

        AddColor("평일 배경", a => a.WeekdayBackground, (a, v) => a.WeekdayBackground = v);
        AddColor("주말 배경", a => a.WeekendBackground, (a, v) => a.WeekendBackground = v);
        AddColor("글자", a => a.TextColor, (a, v) => a.TextColor = v);
        AddColor("공휴일 글자", a => a.HolidayTextColor, (a, v) => a.HolidayTextColor = v);
        AddColor("오늘 테두리", a => a.TodayBorderColor, (a, v) => a.TodayBorderColor = v);
        AddColor("달 경계선", a => a.MonthBoundaryColor, (a, v) => a.MonthBoundaryColor = v);
        AddColor("할 일 막대", a => a.TaskBarColor, (a, v) => a.TaskBarColor = v);

        FontCombo.ItemsSource = Fonts.SystemFontFamilies.Select(f => f.Source).Distinct()
            .OrderBy(n => n, StringComparer.CurrentCulture).ToList();
        IntervalCombo.ItemsSource = Intervals.Select(m => m < 60 ? $"{m}분" : "1시간").ToList();

        LoadValues();
        LoadCalendars();

        VersionText.Text = $"버전 {typeof(App).Assembly.GetName().Version?.ToString(3)}";
        DataPathText.Text = AppPaths.DataDirectory;
        _lastCpu = Process.GetCurrentProcess().TotalProcessorTime;
        _lastSample = DateTime.UtcNow;
        _usageTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _usageTimer.Tick += (_, _) => UpdateUsage();
        _usageTimer.Start();
        UpdateUsage();

        Closed += OnClosedRestore;
    }

    // ------------------------------------------------------------------ 값 채우기

    private void AddColor(string label, Func<AppearanceSettings, string> get, Action<AppearanceSettings, string> set)
    {
        int row = ColorGrid.RowDefinitions.Count;
        ColorGrid.RowDefinitions.Add(new RowDefinition());
        var text = new TextBlock { Text = label, Style = (Style)FindResource("Label") };
        var field = new ColorField { Margin = new Thickness(0, 2, 0, 2) };
        field.ValueChanged += v =>
        {
            if (_loading) return;
            set(_settings.Appearance, v);
            _preview();
        };
        Grid.SetRow(text, row);
        Grid.SetRow(field, row);
        Grid.SetColumn(field, 1);
        ColorGrid.Children.Add(text);
        ColorGrid.Children.Add(field);
        _colors.Add((get, set, field));
    }

    private void LoadValues()
    {
        _loading = true;
        var a = _settings.Appearance;
        var b = _settings.Behavior;
        foreach (var c in _colors) c.Field.Value = c.Get(a);
        OpacitySlider.Value = Math.Round(a.BackgroundOpacity * 100);
        OpacityText.Text = $"{OpacitySlider.Value:0}%";
        if (FontCombo.ItemsSource is List<string> fonts && !fonts.Contains(a.FontFamily))
        {
            fonts.Insert(0, a.FontFamily);
            FontCombo.Items.Refresh();
        }
        FontCombo.SelectedItem = a.FontFamily;
        FontSizeSlider.Value = a.BaseFontSize;
        FontSizeText.Text = $"{a.BaseFontSize:0.#}pt";
        FirstDayCombo.SelectedIndex = a.FirstDayOfWeek == DayOfWeek.Monday ? 1 : 0;
        LunarCheck.IsChecked = a.ShowLunar;

        CtrlCheck.IsChecked = b.Modifier.HasFlag(ModifierCombo.Ctrl);
        AltCheck.IsChecked = b.Modifier.HasFlag(ModifierCombo.Alt);
        ShiftCheck.IsChecked = b.Modifier.HasFlag(ModifierCombo.Shift);
        WinCheck.IsChecked = b.Modifier.HasFlag(ModifierCombo.Win);
        ShowModifierWarning(b.Modifier);
        PinCheck.IsChecked = b.PinToDesktop;
        int idx = Array.IndexOf(Intervals, b.SyncIntervalMinutes);
        if (idx < 0) idx = Array.IndexOf(Intervals, Intervals.OrderBy(m => Math.Abs(m - b.SyncIntervalMinutes)).First());
        IntervalCombo.SelectedIndex = idx;
        TasksOnCalendarCheck.IsChecked = b.ShowTasksOnCalendar;
        AutoStartCheck.IsChecked = _settings.System.AutoStart;
        UpdateAutoStartNote();
        _loading = false;
    }

    private void LoadCalendars()
    {
        // 계정이 둘 이상이면 이름 뒤에 계정 이메일
        var slots = _hub?.Accounts.Where(a => a.IsSignedIn).ToList() ?? new List<AccountSlot>();
        string Named(string name, AccountSlot slot) =>
            slots.Count <= 1 || string.Equals(name, slot.Label, StringComparison.OrdinalIgnoreCase) ? name : $"{name} ({slot.Label})";
        var calendars = slots.SelectMany(s => s.Engine.AllCalendars.Select(c => new GoogleCalendarEntry(c.Info with { Name = Named(c.Info.Name, s) }, c.SelectedInGoogle))).ToList();
        var lists = slots.SelectMany(s => s.Engine.AllTaskLists.Select(l => l with { Name = Named(l.Name, s) })).ToList();
        bool empty = calendars.Count == 0 && lists.Count == 0;
        CalendarEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        CalendarSection.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        if (empty) return;

        _loading = true;
        var writable = calendars.Where(c => c.Info.CanWrite).Select(c => c.Info).ToList();
        DefaultCalendarCombo.ItemsSource = writable;
        DefaultCalendarCombo.SelectedItem = writable.FirstOrDefault(c => c.Id == _settings.Account.DefaultCalendarId)
                                            ?? writable.FirstOrDefault(c => c.IsPrimary);
        DefaultListCombo.ItemsSource = lists;
        DefaultListCombo.SelectedItem = lists.FirstOrDefault(l => l.Id == _settings.Account.DefaultTaskListId) ?? lists.FirstOrDefault();

        foreach (var cal in calendars.Select(c => c.Info))
        {
            int row = CalendarColorGrid.RowDefinitions.Count;
            CalendarColorGrid.RowDefinitions.Add(new RowDefinition());
            var name = new TextBlock { Text = cal.Name, Style = (Style)FindResource("Label"), TextTrimming = TextTrimming.CharacterEllipsis };
            var field = new ColorField { Margin = new Thickness(0, 2, 6, 2) };
            field.Value = _settings.Account.CalendarColors.TryGetValue(cal.Id, out var custom) ? custom : cal.ColorHex;
            var reset = new Button { Content = "구글 색", MinWidth = 0, Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 2, 0, 2) };
            string id = cal.Id, googleColor = cal.ColorHex;
            field.ValueChanged += v =>
            {
                if (_loading) return;
                _settings.Account.CalendarColors[id] = v;
                _preview();
            };
            reset.Click += (_, _) =>
            {
                _settings.Account.CalendarColors.Remove(id);
                _loading = true;
                field.Value = googleColor;
                _loading = false;
                _preview();
            };
            Place(name, row, 0);
            Place(field, row, 1);
            Place(reset, row, 2);
        }
        _loading = false;

        void Place(UIElement e, int row, int col)
        {
            Grid.SetRow(e, row);
            Grid.SetColumn(e, col);
            CalendarColorGrid.Children.Add(e);
        }
    }

    // ------------------------------------------------------------------ 모양

    private void OnOpacityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OpacityText is not null) OpacityText.Text = $"{e.NewValue:0}%";
        if (_loading || OpacityText is null) return;
        _settings.Appearance.BackgroundOpacity = e.NewValue / 100.0;
        _preview();
    }

    private void OnFontChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || FontCombo.SelectedItem is not string font) return;
        _settings.Appearance.FontFamily = font;
        _preview();
    }

    private void OnFontSizeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (FontSizeText is not null) FontSizeText.Text = $"{e.NewValue:0.#}pt";
        if (_loading || FontSizeText is null) return;
        _settings.Appearance.BaseFontSize = e.NewValue;
        _preview();
    }

    private void OnFirstDayChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        _settings.Appearance.FirstDayOfWeek = FirstDayCombo.SelectedIndex == 1 ? DayOfWeek.Monday : DayOfWeek.Sunday;
        _preview();
    }

    private void OnLunarClick(object sender, RoutedEventArgs e)
    {
        _settings.Appearance.ShowLunar = LunarCheck.IsChecked == true;
        _preview();
    }

    // ------------------------------------------------------------------ 동작

    private ModifierCombo SelectedModifier =>
        (CtrlCheck.IsChecked == true ? ModifierCombo.Ctrl : 0) |
        (AltCheck.IsChecked == true ? ModifierCombo.Alt : 0) |
        (ShiftCheck.IsChecked == true ? ModifierCombo.Shift : 0) |
        (WinCheck.IsChecked == true ? ModifierCombo.Win : 0);

    private void OnModifierClick(object sender, RoutedEventArgs e)
    {
        var combo = SelectedModifier;
        ShowModifierWarning(combo);
        if (combo == ModifierCombo.None) return;   // 키가 없으면 위젯을 조작할 방법이 없으므로 반영 안 함
        _settings.Behavior.Modifier = combo;
        _preview();
    }

    private void ShowModifierWarning(ModifierCombo combo)
    {
        string? warning = SettingsTools.ModifierWarning(combo);
        ModifierWarning.Text = warning ?? "";
        ModifierWarning.Visibility = warning is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnPinClick(object sender, RoutedEventArgs e)
    {
        _settings.Behavior.PinToDesktop = PinCheck.IsChecked == true;
        _preview();
    }

    private void OnIntervalChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || IntervalCombo.SelectedIndex < 0) return;
        _settings.Behavior.SyncIntervalMinutes = Intervals[IntervalCombo.SelectedIndex];
        _preview();
    }

    private void OnTasksOnCalendarClick(object sender, RoutedEventArgs e)
    {
        _settings.Behavior.ShowTasksOnCalendar = TasksOnCalendarCheck.IsChecked == true;
        _preview();
    }

    private void OnAutoStartClick(object sender, RoutedEventArgs e)
    {
        _settings.System.AutoStart = AutoStartCheck.IsChecked == true;
        UpdateAutoStartNote();
    }

    private void UpdateAutoStartNote()
    {
        string? note = null;
        if (AutoStartCheck.IsChecked == true && AutoStartService.IsRunningFromTemp)
            note = "압축 파일 안에서 바로 실행 중이라 등록할 수 없습니다. 압축을 푼 폴더에서 실행하세요.";
        else if (AutoStartCheck.IsChecked == true && AutoStartService.IsDisabledInTaskManager)
            note = "작업 관리자의 [시작 앱]에서 \"사용 안 함\"으로 되어 있어 실행되지 않습니다. 작업 관리자에서 \"사용\"으로 바꾸세요.";
        AutoStartNote.Text = note ?? "";
        AutoStartNote.Visibility = note is null ? Visibility.Collapsed : Visibility.Visible;
    }

    // ------------------------------------------------------------------ 캘린더

    private void OnDefaultCalendarChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || DefaultCalendarCombo.SelectedItem is not CalendarInfo c) return;
        _settings.Account.DefaultCalendarId = c.Id;
    }

    private void OnDefaultListChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || DefaultListCombo.SelectedItem is not TaskListInfo l) return;
        _settings.Account.DefaultTaskListId = l.Id;
    }

    // ------------------------------------------------------------------ 정보

    private void UpdateUsage()
    {
        using var p = Process.GetCurrentProcess();
        var now = DateTime.UtcNow;
        var cpu = p.TotalProcessorTime;
        double cores = Environment.ProcessorCount;
        double elapsed = (now - _lastSample).TotalSeconds;
        double recent = elapsed > 0 ? (cpu - _lastCpu).TotalSeconds / elapsed / cores * 100 : 0;
        _lastCpu = cpu;
        _lastSample = now;
        var up = DateTime.Now - p.StartTime;
        double avg = up.TotalSeconds > 0 ? cpu.TotalSeconds / up.TotalSeconds / cores * 100 : 0;

        MemoryText.Text = $"작업 집합 {p.WorkingSet64 / 1048576.0:0.0} MB · 개인 {p.PrivateMemorySize64 / 1048576.0:0.0} MB";
        CpuNowText.Text = $"{recent:0.00}%";
        CpuAvgText.Text = $"{avg:0.00}%";
        UptimeText.Text = up.TotalHours >= 1 ? $"{(int)up.TotalHours}시간 {up.Minutes}분" : $"{up.Minutes}분 {up.Seconds}초";
    }

    private void OnOpenDataFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            System.IO.Directory.CreateDirectory(AppPaths.DataDirectory);
            Process.Start("explorer.exe", $"\"{AppPaths.DataDirectory}\"");
        }
        catch (Exception ex)
        {
            AppLog.Error("데이터 폴더 열기 실패", ex);
        }
    }

    // ------------------------------------------------------------------ 버튼

    private void OnDefaults(object sender, RoutedEventArgs e)
    {
        var d = new AppSettings();
        SettingsTools.CopyInto(d.Appearance, _settings.Appearance);
        SettingsTools.CopyInto(d.Behavior, _settings.Behavior);
        SettingsTools.CopyInto(d.System, _settings.System);
        LoadValues();
        _preview();
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (SelectedModifier == ModifierCombo.None)
        {
            Tabs.SelectedIndex = 1;
            MessageBox.Show(this, "조작 키를 하나 이상 고르세요.", Title);
            return;
        }
        _settings.Normalize();
        AutoStartService.Apply(_settings.System.AutoStart);
        _save();
        _saved = true;
        AppLog.Info("설정 저장");
        Close();
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    private void OnClosedRestore(object? sender, EventArgs e)
    {
        _usageTimer.Stop();
        if (_saved) return;
        SettingsTools.CopyInto(_origAppearance, _settings.Appearance);
        SettingsTools.CopyInto(_origBehavior, _settings.Behavior);
        SettingsTools.CopyInto(_origSystem, _settings.System);
        _settings.Account.DefaultCalendarId = _origDefaultCalendar;
        _settings.Account.DefaultTaskListId = _origDefaultList;
        _settings.Account.CalendarColors = _origCalendarColors;
        _preview();
    }
}
