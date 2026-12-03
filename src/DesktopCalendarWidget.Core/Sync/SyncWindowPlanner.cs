using DesktopCalendarWidget.Core.Domain;

namespace DesktopCalendarWidget.Core.Sync;

/// <summary>어느 달을 받아올지 계산 (설계 §7.2)</summary>
public static class SyncWindowPlanner
{
    public const int MaxImportMonths = 36;

    /// <summary>주기 동기화: 보고 있는 달 ±1 + 오늘이 있는 달 ±1 (겹치면 합침, 최대 6개월)</summary>
    public static IReadOnlyList<YearMonth> Periodic(YearMonth viewed, YearMonth today) =>
        Around(viewed).Concat(Around(today)).Distinct().OrderBy(m => m).ToList();

    /// <summary>다른 달로 이동: 그 달 ±1</summary>
    public static IReadOnlyList<YearMonth> Around(YearMonth month) =>
        new[] { month.AddMonths(-1), month, month.AddMonths(1) };

    /// <summary>기간 불러오기: from~to (포함). 최대 36개월</summary>
    public static IReadOnlyList<YearMonth> Range(YearMonth from, YearMonth to)
    {
        if (to < from) (from, to) = (to, from);
        int count = (to.Year * 12 + to.Month) - (from.Year * 12 + from.Month) + 1;
        if (count > MaxImportMonths)
            throw new ArgumentException($"한 번에 최대 {MaxImportMonths}개월까지 불러올 수 있습니다.");
        return Enumerable.Range(0, count).Select(from.AddMonths).ToList();
    }

    /// <summary>
    /// 연속된 달끼리 묶어 API 호출 수를 줄임 (한 묶음 최대 maxMonths개월).
    /// 예: 11월,12월,1월,5월 → [11월~1월], [5월]
    /// </summary>
    public static IReadOnlyList<(YearMonth First, YearMonth Last)> Ranges(IEnumerable<YearMonth> months, int maxMonths = 12)
    {
        var sorted = months.Distinct().OrderBy(m => m).ToList();
        var result = new List<(YearMonth, YearMonth)>();
        int i = 0;
        while (i < sorted.Count)
        {
            YearMonth first = sorted[i], last = first;
            int n = 1;
            while (i + 1 < sorted.Count && sorted[i + 1] == last.AddMonths(1) && n < maxMonths)
            {
                last = sorted[++i];
                n++;
            }
            result.Add((first, last));
            i++;
        }
        return result;
    }

    /// <summary>현지 시각 기준 [그 달 1일 0시, 다음 달 1일 0시)</summary>
    public static (DateTimeOffset From, DateTimeOffset To) Bounds(YearMonth first, YearMonth last) =>
        (new DateTimeOffset(first.FirstDay.ToDateTime(TimeOnly.MinValue)),
         new DateTimeOffset(last.AddMonths(1).FirstDay.ToDateTime(TimeOnly.MinValue)));

    /// <summary>일정이 [from, to) 시각 범위에 걸쳐 있는가 (0분 일정은 시작 시각 기준)</summary>
    public static bool Overlaps(CalendarEvent e, DateTime from, DateTime to)
    {
        DateTime end = e.End > e.Start ? e.End : e.Start.AddTicks(1);
        return e.Start < to && end > from;
    }
}
