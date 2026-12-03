using DesktopCalendarWidget.Core.Calendar;
using DesktopCalendarWidget.Core.Domain;
using Xunit;

namespace DesktopCalendarWidget.Core.Tests;

public class MonthLayoutTests
{
    // 2026-12-06(일) ~ 12-12(토)
    private static readonly DateOnly[] Week = Enumerable.Range(0, 7).Select(i => new DateOnly(2026, 12, 6).AddDays(i)).ToArray();

    private static CalendarEvent AllDay(string id, DateOnly first, int days) => new()
    {
        Id = id, CalendarId = "c", Title = id, IsAllDay = true,
        Start = first.ToDateTime(TimeOnly.MinValue), End = first.AddDays(days).ToDateTime(TimeOnly.MinValue),
    };

    private static CalendarEvent Timed(string id, DateOnly d, int h, int hours = 1) => new()
    {
        Id = id, CalendarId = "c", Title = id,
        Start = d.ToDateTime(new TimeOnly(h, 0)), End = d.ToDateTime(new TimeOnly(h, 0)).AddHours(hours),
    };

    private static RowLayout Row(IReadOnlyList<CalendarEvent> events, IReadOnlyList<TaskItem>? tasks = null, int capacity = 4, bool holiday = false) =>
        MonthLayoutBuilder.BuildRow(0, Week, events, tasks ?? Array.Empty<TaskItem>(), _ => "#123456", "#654321", holiday, capacity);

    [Fact]
    public void 여러날_일정은_한_막대()
    {
        // 사용자 사례: 10~11일 "테스트" → 두 칸에 걸친 막대 하나, 번호 없음
        var row = Row(new[] { AllDay("테스트", new DateOnly(2026, 12, 10), 2) });
        var bar = Assert.Single(row.Items);
        Assert.Equal((4, 2, 0), (bar.Column, bar.Span, bar.Lane));
        Assert.Equal("테스트", bar.Label);
        Assert.False(bar.ContinuesLeft || bar.ContinuesRight);
    }

    [Fact]
    public void 주를_넘는_일정은_이어짐_표시()
    {
        var row = Row(new[] { AllDay("출장", new DateOnly(2026, 12, 4), 4) });   // 4~7일
        var bar = Assert.Single(row.Items);
        Assert.Equal((0, 2), (bar.Column, bar.Span));
        Assert.True(bar.ContinuesLeft);
        Assert.False(bar.ContinuesRight);
    }

    [Fact]
    public void 자정을_넘는_시간_일정도_막대()
    {
        var e = Timed("야간", new DateOnly(2026, 12, 8), 22, 4);   // 8일 22시 ~ 9일 2시
        var bar = Assert.Single(Row(new[] { e }).Items);
        Assert.Equal((2, 2), (bar.Column, bar.Span));
        // 자정에 끝나는 일정은 하루
        var mid = Timed("자정까지", new DateOnly(2026, 12, 8), 22, 2);
        Assert.Equal(1, Assert.Single(Row(new[] { mid }).Items).Span);
    }

    [Fact]
    public void 막대가_먼저_위_줄_하루항목은_빈_줄로_번호는_하루일정끼리()
    {
        var d10 = new DateOnly(2026, 12, 10);
        var row = Row(new[]
        {
            Timed("아침", d10, 8),
            AllDay("테스트", d10, 2),
            Timed("점심", new DateOnly(2026, 12, 11), 12),
        }, new[] { new TaskItem { Id = "t", ListId = "L", Title = "장보기", Due = d10 } });

        var bar = row.Items.Single(i => i.Item.Title == "테스트");
        Assert.Equal(0, bar.Lane);
        var morning = row.Items.Single(i => i.Item.Title == "아침");
        Assert.Equal((1, "1. 아침"), (morning.Lane, morning.Label));
        Assert.Equal(2, row.Items.Single(i => i.Item.Title == "장보기").Lane);
        var lunch = row.Items.Single(i => i.Item.Title == "점심");
        Assert.Equal((1, "1. 점심"), (lunch.Lane, lunch.Label));
    }

    [Fact]
    public void 넘치면_마지막_줄은_더보기_막대는_그_칸에서_끊김()
    {
        var d8 = new DateOnly(2026, 12, 8);
        var events = new List<CalendarEvent> { AllDay("A", new DateOnly(2026, 12, 7), 3) };   // 7~9일, lane 0
        events.AddRange(Enumerable.Range(0, 3).Select(i => Timed($"x{i}", d8, 9 + i)));        // 8일 lane 1~3
        var row = Row(events, capacity: 3);

        // 8일: 항목 4개, 3줄 → 2줄 표시 + "+2"
        Assert.Equal(2, row.Overflow[2]);
        Assert.Equal(0, row.Overflow[1]);
        Assert.DoesNotContain(row.Items, i => i.Column == 2 && i.Lane >= 2);
        // lane 0 막대는 8일에도 보임 (한 조각)
        Assert.Equal(3, Assert.Single(row.Items, i => i.Item.Title == "A").Span);
    }

    [Fact]
    public void 숨겨진_칸에서_막대가_나뉨()
    {
        var d8 = new DateOnly(2026, 12, 8);
        var events = new List<CalendarEvent>
        {
            AllDay("긴것", new DateOnly(2026, 12, 6), 7),   // lane 0 전체
            AllDay("둘째", new DateOnly(2026, 12, 7), 3),   // lane 1, 7~9일
            Timed("a", d8, 9), Timed("b", d8, 10),           // 8일 lane 2,3
        };
        var row = Row(events, capacity: 3);
        // 8일만 넘침 → "둘째"는 lane 1 < limit 2 이므로 그대로, 8일은 +2
        Assert.Equal(2, row.Overflow[2]);
        Assert.Single(row.Items, i => i.Item.Title == "둘째");

        var tight = Row(events, capacity: 2);
        // 8일 limit 1 → "둘째"(lane 1)는 7일, 9일 두 조각, 서로 이어짐 표시
        var pieces = tight.Items.Where(i => i.Item.Title == "둘째").OrderBy(i => i.Column).ToList();
        Assert.Equal(new[] { 1, 3 }, pieces.Select(p => p.Column));
        Assert.True(pieces[0].ContinuesRight);
        Assert.True(pieces[1].ContinuesLeft);
        Assert.Equal(3, tight.Overflow[2]);
    }

    [Fact]
    public void 공휴일이_있는_주는_한_줄_적게()
    {
        var grid = MonthGridBuilder.Build(new YearMonth(2026, 12), DayOfWeek.Sunday);
        var layout = MonthLayoutBuilder.Build(grid, Array.Empty<CalendarEvent>(), Array.Empty<TaskItem>(), _ => "#000000", "#000000",
            d => d == new DateOnly(2026, 12, 25), 4);
        Assert.Equal(5, layout.Rows.Count);
        Assert.True(layout.Rows[3].HasHolidayLine);
        Assert.Equal(3, layout.Rows[3].Lanes);
        Assert.Equal(4, layout.Rows[0].Lanes);
    }
}
