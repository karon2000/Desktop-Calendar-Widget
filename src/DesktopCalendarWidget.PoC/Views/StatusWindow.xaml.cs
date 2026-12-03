using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DesktopCalendarWidget.PoC.Infrastructure;
using DesktopCalendarWidget.PoC.Shell;
using static DesktopCalendarWidget.PoC.Native.NativeMethods;

namespace DesktopCalendarWidget.PoC.Views;

public partial class StatusWindow : Window
{
    /// <summary>점검 항목 (키, 설명). 결과는 전략별로 저장.</summary>
    private static readonly (string Key, string Text)[] Checks =
    {
        ("passthrough",   "클릭 통과: 위젯 아래 바탕화면 아이콘을 클릭·더블클릭·드래그할 수 있다"),
        ("passthrough_r", "클릭 통과: 위젯 위에서 우클릭하면 바탕화면 메뉴가 뜬다"),
        ("taskbar",       "작업 표시줄·Alt+Tab에 위젯이 나타나지 않는다"),
        ("modifier",      "수정키를 누르면 테두리·핸들이 나타나고, 떼면 바로 사라진다"),
        ("move",          "수정키 + 위쪽 바 드래그로 이동. 도중에 키를 떼도 드래그가 끊기지 않는다"),
        ("resize",        "수정키 + 가장자리 드래그로 크기 조절. 최소 크기에서 멈춘다"),
        ("menu",          "수정키 + 우클릭 메뉴가 열리고, 바깥을 클릭하면 닫힌다"),
        ("editor",        "수정키 + 칸 클릭 → 입력 창이 뜨고 한글 입력·Enter·Esc가 된다"),
        ("below",         "다른 창(메모장 등)을 위젯 위로 옮기면 위젯이 가려진다 (항상 아래)"),
        ("win_d",         "Win+D → 위젯이 바탕화면에 남아 있다"),
        ("win_d_twice",   "Win+D 한 번 더 → 창들이 돌아오고 위젯은 다시 그 아래에 있다"),
        ("win_m",         "Win+M (모두 최소화) → 위젯이 남아 있다"),
        ("explorer",      "작업 관리자에서 'Windows 탐색기' 다시 시작 → 위젯이 다시 나타난다"),
        ("sleep",         "절전 → 복귀 후 위젯 위치·동작 유지"),
        ("restore",       "위젯을 옮기고 프로그램 재시작 → 같은 모니터 같은 위치에 복원"),
        ("dpi",           "배율(DPI)이 다른 모니터로 옮겨도 글자·크기가 깨지지 않는다"),
        ("unplug",        "보조 모니터에 둔 채 그 모니터를 끄고 재시작 → 주 모니터에 나타난다"),
        ("resources",     "가만히 1분 → CPU 평균 1% 미만, 메모리 100MB 이하 (왼쪽 수치)"),
    };

    private static readonly string[] Results = { "-", "성공", "실패", "부분" };

    private readonly PocSettings _settings;
    private WidgetWindow _widget;
    private readonly ResourceMeter _meter = new();
    private readonly Queue<double> _cpuHistory = new();
    private readonly DispatcherTimer _timer;
    private (double Cpu, double Ws, double Priv) _last;
    private bool _suppress;
    private static readonly string WindowsVersionText = Diagnostics.WindowsVersion();
    private readonly Func<int> _repinCount;
    public event Action<ModifierCombo>? ModifierRequested;
    public event Action? OpacityChanged;

    public StatusWindow(PocSettings settings, WidgetWindow widget, Func<int> widgetRecreateCount)
    {
        _settings = settings;
        _widget = widget;
        _repinCount = widgetRecreateCount;
        InitializeComponent();

        ChecklistHeader.Text = "점검표 (바탕화면 고정 = 전략 B)";
        BuildChecklist();
        LoadModifierChecks();
        OpacitySlider.Value = _settings.BackgroundOpacity;
        OpacityText.Text = $"{_settings.BackgroundOpacity:P0}";
        OpacitySlider.ValueChanged += (_, e) =>
        {
            _settings.BackgroundOpacity = Math.Round(e.NewValue, 2);
            OpacityText.Text = $"{_settings.BackgroundOpacity:P0}";
            _settings.Save();
            OpacityChanged?.Invoke();
        };

        foreach (var line in PocLog.Recent()) LogList.Items.Add(line);
        if (LogList.Items.Count > 0) LogList.ScrollIntoView(LogList.Items[^1]);
        PocLog.Added += OnLog;

        // 이 창이 열려 있는 동안 2초마다 측정 (최근 60초 평균)
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += (_, _) => Tick();
        _timer.Start();

        Refresh();
    }

    // ------------------------------------------------------------------ 표시 갱신

    private void Tick()
    {
        _last = _meter.Sample();
        _cpuHistory.Enqueue(_last.Cpu);
        while (_cpuHistory.Count > 30) _cpuHistory.Dequeue();
        if (IsVisible && WindowState != WindowState.Minimized) Refresh();
    }

    public void Refresh()
    {
        var pinner = _widget.Pinner;
        var ct = _widget.ClickThrough;
        string bounds = "-", monitor = "-";
        uint dpi = 0;
        if (pinner is not null)
        {
            RECT r = pinner.GetScreenBounds();
            bounds = r.ToString();
            IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(_widget).Handle;
            dpi = GetDpiForWindow(hwnd);
            monitor = GetMonitorInfoEx(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST)).szDevice;
        }

        double avg = _cpuHistory.Count == 0 ? 0 : _cpuHistory.Average();
        var sb = new StringBuilder();
        sb.AppendLine($"Windows   : {WindowsVersionText}");
        sb.AppendLine($"상태      : {ct?.Mode}{(_widget.UserHidden ? " (숨김)" : "")}");
        sb.AppendLine($"수정키    : {ModifierKeyWatcher.Describe(_settings.Modifier)} / 커서 위 = {_widget.Watcher?.CursorOver}");
        sb.AppendLine($"바탕화면 고정: {pinner?.Description} / 다시 고정 {pinner?.RepinCount ?? 0}회 / 위젯 재생성 {_repinCount()}회");
        sb.AppendLine($"위치      : {bounds}");
        sb.AppendLine($"모니터    : {monitor} @ {dpi} DPI ({dpi / 96.0:P0})");
        sb.AppendLine($"모니터 수 : {WindowPlacementService.GetMonitors().Count}");
        sb.AppendLine($"CPU       : 지금 {_last.Cpu:F2}% / 최근 60초 평균 {avg:F2}%");
        sb.AppendLine($"메모리    : 작업 집합 {_last.Ws:F0}MB / 전용 {_last.Priv:F0}MB");
        InfoText.Text = sb.ToString();

    }

    // ------------------------------------------------------------------ 수정키

    private void LoadModifierChecks()
    {
        _suppress = true;
        ModCtrl.IsChecked = _settings.Modifier.HasFlag(ModifierCombo.Ctrl);
        ModAlt.IsChecked = _settings.Modifier.HasFlag(ModifierCombo.Alt);
        ModShift.IsChecked = _settings.Modifier.HasFlag(ModifierCombo.Shift);
        ModWin.IsChecked = _settings.Modifier.HasFlag(ModifierCombo.Win);
        _suppress = false;
        UpdateModifierWarning();

        foreach (var cb in new[] { ModCtrl, ModAlt, ModShift, ModWin })
        {
            cb.Checked += (_, _) => OnModifierChanged();
            cb.Unchecked += (_, _) => OnModifierChanged();
        }
    }

    private void OnModifierChanged()
    {
        if (_suppress) return;
        var combo = ModifierCombo.None;
        if (ModCtrl.IsChecked == true) combo |= ModifierCombo.Ctrl;
        if (ModAlt.IsChecked == true) combo |= ModifierCombo.Alt;
        if (ModShift.IsChecked == true) combo |= ModifierCombo.Shift;
        if (ModWin.IsChecked == true) combo |= ModifierCombo.Win;
        ModifierRequested?.Invoke(combo);
        UpdateModifierWarning();
    }

    private void UpdateModifierWarning()
    {
        var c = _settings.Modifier;
        ModWarning.Text = c switch
        {
            ModifierCombo.None => "수정키가 없으면 위젯을 조작할 수 없습니다.",
            ModifierCombo.Ctrl | ModifierCombo.Shift => "Ctrl+Shift+클릭은 바탕화면 아이콘 범위 선택과 겹칩니다.",
            ModifierCombo.Win => "Win 단독은 떼는 순간 시작 메뉴가 열립니다.",
            ModifierCombo.Alt => "Alt 단독은 앞에 있는 앱의 메뉴를 활성화할 수 있습니다.",
            ModifierCombo.Ctrl => "Ctrl 단독은 바탕화면 아이콘 다중 선택과 겹칩니다.",
            ModifierCombo.Shift => "Shift 단독은 바탕화면 아이콘 범위 선택과 겹칩니다.",
            _ => "",
        };
    }

    // ------------------------------------------------------------------ 점검표

    private void BuildChecklist()
    {
        ChecklistPanel.Children.Clear();
        int n = 1;
        foreach (var (key, text) in Checks)
        {
            var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });

            var label = new TextBlock { Text = $"{n++}. {text}", TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            var combo = new ComboBox { ItemsSource = Results, Margin = new Thickness(6, 0, 0, 0) };
            string storeKey = key;
            // 1차 PoC(전략 B) 결과가 있으면 기본값으로 사용
            combo.SelectedItem = _settings.Checklist.TryGetValue(storeKey, out var v) ? v
                : _settings.Checklist.TryGetValue($"Bottom:{key}", out var old) ? old : "-";
            combo.SelectionChanged += (_, _) =>
            {
                _settings.Checklist[storeKey] = (string)combo.SelectedItem;
                _settings.Save();
            };

            Grid.SetColumn(combo, 1);
            grid.Children.Add(label);
            grid.Children.Add(combo);
            ChecklistPanel.Children.Add(grid);
        }
    }

    // ------------------------------------------------------------------ 버튼

    private void OnDumpTree(object sender, RoutedEventArgs e)
    {
        PocLog.Info("바탕화면 창 구조:\n" + Diagnostics.DumpDesktopTree());
    }

    private void OnCopyReport(object sender, RoutedEventArgs e)
    {
        var sb = new StringBuilder();
        sb.AppendLine("## PoC 결과");
        sb.AppendLine("```");
        sb.Append(InfoText.Text);
        sb.AppendLine("```");
        sb.AppendLine();
        sb.AppendLine("| # | 항목 | 결과 |");
        sb.AppendLine("|---|---|---|");
        int n = 1;
        foreach (var (key, text) in Checks)
        {
            string r = _settings.Checklist.TryGetValue(key, out var v) ? v
                : _settings.Checklist.TryGetValue($"Bottom:{key}", out var old) ? old : "-";
            sb.AppendLine($"| {n++} | {text} | {r} |");
        }
        sb.AppendLine();
        sb.AppendLine("### 바탕화면 창 구조");
        sb.AppendLine("```");
        sb.Append(Diagnostics.DumpDesktopTree());
        sb.AppendLine("```");
        sb.AppendLine();
        sb.AppendLine("### 최근 로그");
        sb.AppendLine("```");
        foreach (var item in LogList.Items.Cast<string>().TakeLast(80)) sb.AppendLine(item);
        sb.AppendLine("```");

        try
        {
            Clipboard.SetText(sb.ToString());
            MessageBox.Show(this, "결과를 클립보드에 복사했습니다. 대화창에 붙여 넣어 주세요.", "복사 완료");
        }
        catch (Exception ex)
        {
            string path = Path.Combine(PocLog.LogDirectory, $"poc-report-{DateTime.Now:yyyyMMdd-HHmmss}.md");
            Directory.CreateDirectory(PocLog.LogDirectory);
            File.WriteAllText(path, sb.ToString());
            MessageBox.Show(this, $"클립보드 복사 실패({ex.Message}).\n파일로 저장했습니다:\n{path}", "저장");
        }
    }

    private void OnOpenLogs(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(PocLog.LogDirectory);
        Process.Start(new ProcessStartInfo("explorer.exe", PocLog.LogDirectory) { UseShellExecute = true });
    }

    // ------------------------------------------------------------------ 로그·닫기

    private void OnLog(string line)
    {
        Dispatcher.BeginInvoke(() =>
        {
            LogList.Items.Add(line);
            while (LogList.Items.Count > 500) LogList.Items.RemoveAt(0);
            LogList.ScrollIntoView(line);
        });
    }

    /// <summary>위젯이 다시 만들어졌을 때 (Explorer 재시작 등)</summary>
    internal void AttachWidget(WidgetWindow widget) => _widget = widget;

    /// <summary>닫으면 실제로 해제 (트레이 더블클릭으로 다시 생성) — 유휴 메모리 절약</summary>
    protected override void OnClosed(EventArgs e)
    {
        PocLog.Added -= OnLog;
        _timer.Stop();
        base.OnClosed(e);
    }
}
