using System.Text.Json.Serialization;

namespace DesktopCalendarWidget.Core.Settings;

/// <summary>%AppData%\DesktopCalendarWidget\settings.json (설계 문서 §8)</summary>
public sealed class AppSettings
{
    public AppearanceSettings Appearance { get; set; } = new();
    public BehaviorSettings Behavior { get; set; } = new();
    public TaskPanelSettings TaskPanel { get; set; } = new();
    public AccountSettings Account { get; set; } = new();
    public SystemSettings System { get; set; } = new();
    public OnboardingSettings Onboarding { get; set; } = new();
    public PlacementSettings? Placement { get; set; }

    /// <summary>값 범위 보정 (손으로 고친 파일 대비)</summary>
    public void Normalize()
    {
        Appearance.BackgroundOpacity = Math.Clamp(Appearance.BackgroundOpacity, 0, 1);
        Appearance.BaseFontSize = Math.Clamp(Appearance.BaseFontSize, 8, 24);
        Behavior.SyncIntervalMinutes = Math.Clamp(Behavior.SyncIntervalMinutes, 1, 60);
        TaskPanel.Width = Math.Clamp(TaskPanel.Width, TaskPanelSettings.MinWidth, 600);
        // 3-1의 기본값(연회색)은 막대 안 흰 글자가 안 보임 → 새 기본값으로
        if (string.Equals(Appearance.TaskBarColor, "#E0E0E0", StringComparison.OrdinalIgnoreCase))
            Appearance.TaskBarColor = AppearanceSettings.DefaultTaskColor;
        if (Behavior.Modifier == ModifierCombo.None) Behavior.Modifier = ModifierCombo.Ctrl | ModifierCombo.Alt;
    }
}

public sealed class AppearanceSettings
{
    public string WeekdayBackground { get; set; } = "#2A7FA8";
    public string WeekendBackground { get; set; } = "#A0603A";
    /// <summary>배경만. 글자는 항상 불투명.</summary>
    public double BackgroundOpacity { get; set; } = 0.55;
    public string TextColor { get; set; } = "#FFFFFF";
    public string HolidayTextColor { get; set; } = "#FFC24A";
    public string TodayBorderColor { get; set; } = "#FFFFC0";
    public string MonthBoundaryColor { get; set; } = "#FFFFFF";
    /// <summary>할 일 막대 색 (구글 캘린더의 할 일 색과 비슷하게)</summary>
    public string TaskBarColor { get; set; } = DefaultTaskColor;
    public const string DefaultTaskColor = "#6D8FE0";
    public string FontFamily { get; set; } = "Malgun Gothic";
    public double BaseFontSize { get; set; } = DefaultFontSize;
    public const double DefaultFontSize = 12;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public DayOfWeek FirstDayOfWeek { get; set; } = DayOfWeek.Sunday;

    public bool ShowLunar { get; set; } = true;
}

[Flags]
public enum ModifierCombo
{
    None = 0,
    Ctrl = 1,
    Alt = 2,
    Shift = 4,
    Win = 8,
}

public sealed class BehaviorSettings
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ModifierCombo Modifier { get; set; } = ModifierCombo.Ctrl | ModifierCombo.Alt;
    public bool PinToDesktop { get; set; } = true;
    public int SyncIntervalMinutes { get; set; } = 5;
    public bool ShowTasksOnCalendar { get; set; } = true;
}

public sealed class TaskPanelSettings
{
    public const double MinWidth = 160;
    public bool IsOpen { get; set; }
    public double Width { get; set; } = 240;
    public string SelectedListId { get; set; } = "all";
    public List<string> CollapsedGroups { get; set; } = new() { "Completed" };
}

/// <summary>동기화 엔진이 쓰는 표시 설정 (계정 하나 분)</summary>
public interface IVisibilitySettings
{
    List<string> VisibleCalendarIds { get; set; }
    List<string> VisibleTaskListIds { get; set; }
    string HolidayCalendarId { get; }
}

public sealed class AccountSettings : IVisibilitySettings
{
    /// <summary>로그인한 구글 계정들 (v0.8부터 여러 개). 순서 = 계정 창 순서</summary>
    public List<LinkedAccountSettings> Linked { get; set; } = new();

    public List<string> VisibleCalendarIds { get; set; } = new();
    public Dictionary<string, string> CalendarColors { get; set; } = new();
    public string DefaultCalendarId { get; set; } = "primary";
    public List<string> VisibleTaskListIds { get; set; } = new();
    public string DefaultTaskListId { get; set; } = "@default";
    public string HolidayCalendarId { get; set; } = "ko.south_korea#holiday@group.v.calendar.google.com";
}

/// <summary>구글 계정 하나. 토큰·캐시는 %AppData%\DesktopCalendarWidget\accounts\{Key}\</summary>
public sealed class LinkedAccountSettings : IVisibilitySettings
{
    public const string DefaultHolidayCalendarId = "ko.south_korea#holiday@group.v.calendar.google.com";

    public string Key { get; set; } = "";
    /// <summary>표시용 (기본 캘린더 ID = 이메일). 로그에는 남기지 않음</summary>
    public string? Email { get; set; }
    public List<string> VisibleCalendarIds { get; set; } = new();
    public List<string> VisibleTaskListIds { get; set; } = new();

    [JsonIgnore]
    public string HolidayCalendarId { get; set; } = DefaultHolidayCalendarId;
}

public sealed class SystemSettings
{
    public bool AutoStart { get; set; } = true;
}

/// <summary>처음 쓰는 사람을 위한 안내 (설정 창의 "기본값으로"와 무관)</summary>
public sealed class OnboardingSettings
{
    /// <summary>사용법 창을 한 번 자동으로 보여 줬는지</summary>
    public bool HelpShown { get; set; }
    /// <summary>조작 키를 한 번이라도 눌러 위젯을 조작했는지 (그 전까지 위젯 위에 키 안내 표시)</summary>
    public bool ModifierUsed { get; set; }
}

public sealed class PlacementSettings
{
    public string MonitorDevice { get; set; } = "";
    /// <summary>모니터 왼쪽 위 기준 (물리 픽셀). 크기는 달력 부분만 (할 일 패널 제외).</summary>
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public uint Dpi { get; set; } = 96;
}
