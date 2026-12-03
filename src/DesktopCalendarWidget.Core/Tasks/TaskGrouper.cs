using DesktopCalendarWidget.Core.Domain;

namespace DesktopCalendarWidget.Core.Tasks;

public enum TaskGroupKind { Overdue, Today, Upcoming, NoDue, Completed }

public sealed record TaskGroup(TaskGroupKind Kind, IReadOnlyList<TaskItem> Items)
{
    public string Title => Kind switch
    {
        TaskGroupKind.Overdue => "지난 마감",
        TaskGroupKind.Today => "오늘",
        TaskGroupKind.Upcoming => "예정",
        TaskGroupKind.NoDue => "마감일 없음",
        _ => "완료",
    };
}

/// <summary>할 일 패널 묶음 (설계 문서 §1.5). 빈 묶음도 포함해 항상 5개를 같은 순서로 돌려준다.</summary>
public static class TaskGrouper
{
    /// <summary>완료 항목은 최근 이 기간만 표시</summary>
    public static readonly TimeSpan CompletedRetention = TimeSpan.FromDays(30);

    public static IReadOnlyList<TaskGroup> Group(IEnumerable<TaskItem> tasks, DateOnly today, DateTime now)
    {
        var list = tasks.ToList();
        var open = list.Where(t => !t.IsCompleted).ToList();

        static IEnumerable<TaskItem> ByDue(IEnumerable<TaskItem> s) =>
            s.OrderBy(t => t.Due).ThenBy(t => t.Position ?? "", StringComparer.Ordinal).ThenBy(t => t.Title, StringComparer.CurrentCulture);

        return new List<TaskGroup>
        {
            new(TaskGroupKind.Overdue, ByDue(open.Where(t => t.Due < today)).ToList()),
            new(TaskGroupKind.Today, ByDue(open.Where(t => t.Due == today)).ToList()),
            new(TaskGroupKind.Upcoming, ByDue(open.Where(t => t.Due > today)).ToList()),
            new(TaskGroupKind.NoDue, open.Where(t => t.Due is null)
                .OrderBy(t => t.Position ?? "", StringComparer.Ordinal).ThenBy(t => t.Title, StringComparer.CurrentCulture).ToList()),
            new(TaskGroupKind.Completed, list.Where(t => t.IsCompleted &&
                    (t.CompletedAt is null || now - t.CompletedAt.Value <= CompletedRetention))
                .OrderByDescending(t => t.CompletedAt ?? DateTime.MinValue).ToList()),
        };
    }
}
