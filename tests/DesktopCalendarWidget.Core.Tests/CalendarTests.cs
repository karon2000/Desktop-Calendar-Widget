using DesktopCalendarWidget.Core.Calendar;
using DesktopCalendarWidget.Core.Domain;

namespace DesktopCalendarWidget.Core.Tests;

public class LunarDateServiceTests
{
    [Theory]
    // UI 레퍼런스 스크린샷 (2026년 9월)
    [InlineData(2026, 8, 30, "(음)7.18")]
    [InlineData(2026, 8, 31, "(음)7.19")]
    [InlineData(2026, 9, 1, "(음)7.20")]
    [InlineData(2026, 9, 6, "(음)7.25")]
    [InlineData(2026, 9, 11, "(음)8.1")]
    [InlineData(2026, 9, 21, "(음)8.11")]
    public void Matches_reference_screenshot(int y, int m, int d, string expected)
    {
        Assert.Equal(expected, LunarDateService.ToLunar(new DateOnly(y, m, d))!.Value.Format());
    }

    [Theory]
    [InlineData(2026, 2, 17)]
    [InlineData(2027, 2, 7)]   // 중국은 2/6 — 한국 기준 표를 쓰는지 확인
    [InlineData(2028, 1, 27)]  // 중국은 1/26
    [InlineData(2029, 2, 13)]
    [InlineData(2030, 2, 3)]
    public void Seollal_is_lunar_1_1(int y, int m, int d)
    {
        var lunar = LunarDateService.ToLunar(new DateOnly(y, m, d))!.Value;
        Assert.Equal((1, 1, false), (lunar.Month, lunar.Day, lunar.IsLeap));
    }

    [Theory]
    [InlineData(2026, 9, 25)]
    [InlineData(2027, 9, 15)]
    [InlineData(2028, 10, 3)]
    [InlineData(2029, 9, 22)]
    [InlineData(2030, 9, 12)]
    public void Chuseok_is_lunar_8_15(int y, int m, int d)
    {
        var lunar = LunarDateService.ToLunar(new DateOnly(y, m, d))!.Value;
        Assert.Equal((8, 15, false), (lunar.Month, lunar.Day, lunar.IsLeap));
    }

    [Fact]
    public void Leap_month_2025_is_shown_with_yun()
    {
        // 2025년은 윤6월이 있음 (2025-07-25 = 윤6월 1일)
        var lunar = LunarDateService.ToLunar(new DateOnly(2025, 7, 25))!.Value;
        Assert.True(lunar.IsLeap);
        Assert.Equal("(음)윤6.1", lunar.Format());
        // 윤달 다음 달은 7월
        Assert.Equal("(음)7.1", LunarDateService.ToLunar(new DateOnly(2025, 8, 23))!.Value.Format());
    }

    [Fact]
    public void Round_trip_every_day_2024_to_2032()
    {
        for (var d = new DateOnly(2024, 1, 1); d <= new DateOnly(2032, 12, 31); d = d.AddDays(1))
        {
            var l = LunarDateService.ToLunar(d)!.Value;
            Assert.Equal(d, LunarDateService.ToSolar(l.Year, l.Month, l.Day, l.IsLeap));
        }
    }

    [Fact]
    public void Out_of_range_returns_null()
    {
        Assert.Null(LunarDateService.ToLunar(new DateOnly(2060, 1, 1)));
    }
}

public class HolidayClassifierTests
{
    [Theory]
    [InlineData("추석", "공휴일", HolidayKind.Public)]
    [InlineData("Chuseok", "Public holiday", HolidayKind.Public)]
    [InlineData("어버이날", "기념일\n기념일을 숨기려면 Google Calendar 설정 > 대한민국의 휴일로 이동하세요.", HolidayKind.Observance)]
    [InlineData("Parents' Day", "Observance\nTo hide observances, go to Google Calendar Settings", HolidayKind.Observance)]
    // 설명이 없으면 이름으로
    [InlineData("추석 연휴", null, HolidayKind.Public)]
    [InlineData("대체 휴일", "", HolidayKind.Public)]
    [InlineData("부처님 오신 날", null, HolidayKind.Public)]
    [InlineData("스승의 날", null, HolidayKind.Observance)]
    // 이름에 공휴일 단어가 있어도 설명이 기념일이면 기념일
    [InlineData("설날 전날 (기념)", "기념일", HolidayKind.Observance)]
    public void Classifies(string name, string? description, HolidayKind expected)
    {
        Assert.Equal(expected, HolidayClassifier.Classify(name, description));
    }
}

public class WeekNumberServiceTests
{
    [Theory]
    // 스크린샷: 일요일 시작 달력에서 8/30 줄 = 36주, 9/6 줄 = 37주, 9/20 줄 = 39주
    [InlineData(2026, 8, 30, 36)]
    [InlineData(2026, 9, 6, 37)]
    [InlineData(2026, 9, 20, 39)]
    // 연말·연초: 2026-12-27(일)~2027-01-02(토) 줄의 목요일은 12/31 → 2026년 53주
    [InlineData(2026, 12, 27, 53)]
    [InlineData(2027, 1, 3, 1)]
    public void Iso_week_for_sunday_rows(int y, int m, int d, int expected)
    {
        Assert.Equal(expected, WeekNumberService.ForRow(new DateOnly(y, m, d), DayOfWeek.Sunday, WeekNumberRule.Iso8601));
    }

    [Fact]
    public void Iso_week_for_monday_rows()
    {
        Assert.Equal(37, WeekNumberService.ForRow(new DateOnly(2026, 9, 7), DayOfWeek.Monday, WeekNumberRule.Iso8601));
    }

    [Fact]
    public void FirstDay_rule_row_with_jan_1_is_week_1()
    {
        Assert.Equal(1, WeekNumberService.ForRow(new DateOnly(2026, 12, 27), DayOfWeek.Sunday, WeekNumberRule.FirstDay));
    }
}

public class MonthGridBuilderTests
{
    [Fact]
    public void September_2026_sunday_start()
    {
        var g = MonthGridBuilder.Build(new YearMonth(2026, 9), DayOfWeek.Sunday);

        Assert.Equal(5, g.Rows); // 8/30 ~ 10/3
        Assert.Equal(new DateOnly(2026, 8, 30), g.FirstDate);
        Assert.Equal(new DateOnly(2026, 10, 3), g.LastDate);
        Assert.Equal(-1, g.Cells[0].MonthOffset);
        Assert.Equal(0, g.Cells[2].MonthOffset);   // 9/1 화요일
        Assert.Equal(1, g.Cells[^1].MonthOffset);
        Assert.Equal(new[] { 36, 37, 38, 39, 40 }, g.WeekNumbers);

        // 탭: 9월(보는 달), 10월(다음 달)
        Assert.Equal(2, g.Tabs.Count);
        Assert.Contains(new MonthTab(0, 2, 9, true), g.Tabs);
        Assert.Contains(new MonthTab(4, 4, 10, false), g.Tabs);
    }

    [Fact]
    public void Boundary_is_staircase()
    {
        var g = MonthGridBuilder.Build(new YearMonth(2026, 9), DayOfWeek.Sunday);
        // 앞 달 경계: 0행 1|2열 사이 세로선 + 0·1열 아래 가로선
        Assert.Contains(new GridLine(2, 0, 2, 1), g.Boundaries);
        Assert.Contains(new GridLine(0, 1, 2, 1), g.Boundaries); // 합쳐진 가로선
        // 다음 달 경계: 4행 3|4열 사이 세로선 + 3행 4~6열 아래 가로선
        Assert.Contains(new GridLine(4, 4, 4, 5), g.Boundaries);
        Assert.Contains(new GridLine(4, 4, 7, 4), g.Boundaries);
        Assert.Equal(4, g.Boundaries.Count);
    }

    [Fact]
    public void February_2026_sunday_start_is_exactly_4_rows_without_boundaries()
    {
        // 2026-02-01은 일요일 → 일요일 시작이면 정확히 4주
        var g = MonthGridBuilder.Build(new YearMonth(2026, 2), DayOfWeek.Sunday);
        Assert.Equal(4, g.Rows);
        Assert.All(g.Cells, c => Assert.Equal(0, c.MonthOffset));
        Assert.Empty(g.Boundaries);
        Assert.Single(g.Tabs);
    }

    [Fact]
    public void Six_rows_when_needed()
    {
        // 2026-08: 8/1 토요일, 31일 → 일요일 시작이면 6주
        var g = MonthGridBuilder.Build(new YearMonth(2026, 8), DayOfWeek.Sunday);
        Assert.Equal(6, g.Rows);
    }

    [Fact]
    public void Column_days_follow_first_day_of_week()
    {
        var g = MonthGridBuilder.Build(new YearMonth(2026, 9), DayOfWeek.Monday);
        Assert.Equal(DayOfWeek.Monday, g.ColumnDays.First());
        Assert.Equal(DayOfWeek.Sunday, g.ColumnDays.Last());
        Assert.Equal(new DateOnly(2026, 8, 31), g.FirstDate);
    }
}

public class DayItemsComposerTests
{
    private static readonly DateOnly Day = new(2026, 9, 11);

    private static CalendarEvent Ev(string id, string title, DateTime start, DateTime end, bool allDay = false) =>
        new() { Id = id, CalendarId = "c", Title = title, Start = start, End = end, IsAllDay = allDay };

    private static TaskItem Task(string id, string title, DateOnly? due, bool done = false) =>
        new() { Id = id, ListId = "l", Title = title, Due = due, IsCompleted = done };

    private static DayItems Compose(IEnumerable<CalendarEvent> ev, IEnumerable<TaskItem> tasks, int maxLines) =>
        DayItemsComposer.Compose(Day, ev, tasks, _ => "#123456", "#E0E0E0", maxLines);

    [Fact]
    public void Orders_all_day_then_timed_then_tasks_and_numbers_events_only()
    {
        var events = new[]
        {
            Ev("1", "오후 회의", new DateTime(2026, 9, 11, 15, 0, 0), new DateTime(2026, 9, 11, 16, 0, 0)),
            Ev("2", "오전 회의", new DateTime(2026, 9, 11, 9, 0, 0), new DateTime(2026, 9, 11, 10, 0, 0)),
            Ev("3", "휴가", new DateTime(2026, 9, 10), new DateTime(2026, 9, 13), allDay: true),
        };
        var tasks = new[] { Task("t1", "완료한 일", Day, done: true), Task("t2", "장보기", Day) };

        var r = Compose(events, tasks, 10);

        Assert.Equal(new[] { "1. 휴가", "2. 오전 회의", "3. 오후 회의", "☐ 장보기", "☑ 완료한 일" },
            r.Visible.Select(i => i.DisplayText));
        Assert.Equal(0, r.OverflowCount);
    }

    [Fact]
    public void Overflow_reserves_last_line_for_plus_n()
    {
        var events = Enumerable.Range(1, 5)
            .Select(i => Ev($"{i}", $"일정{i}", new DateTime(2026, 9, 11, 8 + i, 0, 0), new DateTime(2026, 9, 11, 9 + i, 0, 0)))
            .ToList();

        var r = Compose(events, Array.Empty<TaskItem>(), 3);
        Assert.Equal(2, r.Visible.Count);
        Assert.Equal(3, r.OverflowCount); // 2개 표시 + "+3"
        Assert.Equal(5, r.All.Count);

        var none = Compose(events, Array.Empty<TaskItem>(), 0);
        Assert.Empty(none.Visible);
        Assert.Equal(5, none.OverflowCount);

        var exact = Compose(events, Array.Empty<TaskItem>(), 5);
        Assert.Equal(5, exact.Visible.Count);
        Assert.Equal(0, exact.OverflowCount);
    }

    [Fact]
    public void All_day_end_is_exclusive_and_timed_across_midnight_shows_both_days()
    {
        var allDay = Ev("a", "종일", new DateTime(2026, 9, 10), new DateTime(2026, 9, 11), allDay: true);
        Assert.False(allDay.OccursOn(Day));
        Assert.True(allDay.OccursOn(Day.AddDays(-1)));

        var overnight = Ev("b", "야간", new DateTime(2026, 9, 10, 23, 0, 0), new DateTime(2026, 9, 11, 1, 0, 0));
        Assert.True(overnight.OccursOn(Day.AddDays(-1)));
        Assert.True(overnight.OccursOn(Day));

        var endsAtMidnight = Ev("c", "자정 종료", new DateTime(2026, 9, 10, 22, 0, 0), new DateTime(2026, 9, 11, 0, 0, 0));
        Assert.False(endsAtMidnight.OccursOn(Day));

        var zero = Ev("d", "0분", new DateTime(2026, 9, 11, 9, 0, 0), new DateTime(2026, 9, 11, 9, 0, 0));
        Assert.True(zero.OccursOn(Day));
    }

    [Fact]
    public void Tasks_on_other_days_or_without_due_are_excluded()
    {
        var r = Compose(Array.Empty<CalendarEvent>(), new[] { Task("1", "내일", Day.AddDays(1)), Task("2", "없음", null) }, 5);
        Assert.Empty(r.All);
    }
}
