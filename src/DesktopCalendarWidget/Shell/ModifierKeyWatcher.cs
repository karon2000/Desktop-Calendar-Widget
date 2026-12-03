using System;
using System.Windows.Threading;
using DesktopCalendarWidget.Core.Settings;
using DesktopCalendarWidget.Infrastructure;
using static DesktopCalendarWidget.Native.NativeMethods;

namespace DesktopCalendarWidget.Shell;

/// <summary>
/// 커서 위치와 수정키 상태를 폴링한다. 키보드 훅을 쓰지 않으므로 해제 누락 위험이 없다.
/// 커서가 위젯 밖이면 100ms(커서 위치만 확인), 위젯 위면 40ms(수정키까지 확인) 간격.
/// Alt는 왼쪽 Alt만 인식 (한국어 키보드의 오른쪽 Alt는 한/영 키).
/// </summary>
internal sealed class ModifierKeyWatcher : IDisposable
{
    private readonly DispatcherTimer _timer;
    private readonly Func<RECT?> _getBounds;
    private static readonly TimeSpan FastInterval = TimeSpan.FromMilliseconds(40);
    private static readonly TimeSpan SlowInterval = TimeSpan.FromMilliseconds(100);

    public ModifierCombo Combo { get; set; }
    public bool ModifierDown { get; private set; }
    public bool CursorOver { get; private set; }

    /// <summary>ModifierDown 또는 CursorOver가 바뀌면 발생</summary>
    public event Action? Changed;

    public ModifierKeyWatcher(ModifierCombo combo, Func<RECT?> getBounds)
    {
        Combo = combo;
        _getBounds = getBounds;
        _timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = SlowInterval };
        _timer.Tick += (_, _) => Poll();
    }

    public void Start() => _timer.Start();
    public void Stop()
    {
        _timer.Stop();
        Update(false, false);
    }

    private void Poll()
    {
        RECT? bounds = _getBounds();
        bool over = bounds is { } r && GetCursorPos(out POINT p) && r.Contains(p);
        // 커서가 위젯 위에 있을 때만 키 상태를 읽음
        bool down = over && IsComboDown(Combo);
        TimeSpan wanted = over ? FastInterval : SlowInterval;
        if (_timer.Interval != wanted) _timer.Interval = wanted;
        Update(down, over);
    }

    private void Update(bool down, bool over)
    {
        if (down == ModifierDown && over == CursorOver) return;
        ModifierDown = down;
        CursorOver = over;
        Changed?.Invoke();
    }

    public static bool IsComboDown(ModifierCombo combo)
    {
        if (combo == ModifierCombo.None) return false;
        if (combo.HasFlag(ModifierCombo.Ctrl) && !IsKeyDown(VK_CONTROL)) return false;
        if (combo.HasFlag(ModifierCombo.Alt) && !IsKeyDown(VK_LMENU)) return false;
        if (combo.HasFlag(ModifierCombo.Shift) && !IsKeyDown(VK_SHIFT)) return false;
        if (combo.HasFlag(ModifierCombo.Win) && !(IsKeyDown(VK_LWIN) || IsKeyDown(VK_RWIN))) return false;
        return true;
    }

    public static string Describe(ModifierCombo combo)
    {
        var parts = new System.Collections.Generic.List<string>();
        if (combo.HasFlag(ModifierCombo.Ctrl)) parts.Add("Ctrl");
        if (combo.HasFlag(ModifierCombo.Alt)) parts.Add("왼쪽 Alt");
        if (combo.HasFlag(ModifierCombo.Shift)) parts.Add("Shift");
        if (combo.HasFlag(ModifierCombo.Win)) parts.Add("Win");
        return parts.Count == 0 ? "(없음)" : string.Join("+", parts);
    }

    public void Dispose() => _timer.Stop();
}
