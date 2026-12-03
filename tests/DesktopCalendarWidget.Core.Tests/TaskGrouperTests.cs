using DesktopCalendarWidget.Core.Domain;
using DesktopCalendarWidget.Core.Tasks;

namespace DesktopCalendarWidget.Core.Tests;

public class TaskGrouperTests
{
    private static readonly DateOnly Today = new(2026, 9, 11);
    private static readonly DateTime Now = new(2026, 9, 11, 12, 0, 0);

    private static TaskItem T(string title, DateOnly? due, bool done = false, DateTime? completedAt = null) =>
        new() { Id = title, ListId = "l", Title = title, Due = due, IsCompleted = done, CompletedAt = completedAt };

    [Fact]
    public void Groups_in_fixed_order_with_expected_members()
    {
        var tasks = new[]
        {
            T("보고서", Today.AddDays(-1)),
            T("장보기", Today),
            T("월세 만료", new DateOnly(2028, 7, 31)),
            T("다음주", Today.AddDays(7)),
            T("책 반납", null),
            T("우편", Today, done: true, completedAt: Now.AddHours(-1)),
            T("오래 전 완료", null, done: true, completedAt: Now.AddDays(-40)),
        };

        var g = TaskGrouper.Group(tasks, Today, Now);

        Assert.Equal(new[] { TaskGroupKind.Overdue, TaskGroupKind.Today, TaskGroupKind.Upcoming, TaskGroupKind.NoDue, TaskGroupKind.Completed },
            g.Select(x => x.Kind));
        Assert.Equal(new[] { "보고서" }, g[0].Items.Select(t => t.Title));
        Assert.Equal(new[] { "장보기" }, g[1].Items.Select(t => t.Title));
        Assert.Equal(new[] { "다음주", "월세 만료" }, g[2].Items.Select(t => t.Title)); // 마감일 순
        Assert.Equal(new[] { "책 반납" }, g[3].Items.Select(t => t.Title));
        Assert.Equal(new[] { "우편" }, g[4].Items.Select(t => t.Title)); // 30일 지난 완료는 제외
    }

    [Fact]
    public void Empty_input_still_returns_five_empty_groups()
    {
        var g = TaskGrouper.Group(Array.Empty<TaskItem>(), Today, Now);
        Assert.Equal(5, g.Count);
        Assert.All(g, x => Assert.Empty(x.Items));
    }
}
