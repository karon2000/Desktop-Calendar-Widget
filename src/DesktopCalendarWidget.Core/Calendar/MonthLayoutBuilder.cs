using DesktopCalendarWidget.Core.Domain;

namespace DesktopCalendarWidget.Core.Calendar;

/// <summary>
/// 칸 안 막대 하나 (구글 캘린더 월 보기처럼 색 막대 안에 글자).
/// 여러 날 일정은 한 주(행) 안에서 Span 칸에 걸친 하나의 막대.
/// </summary>
public sealed record LaneItem(
    DayItem Item,
    int Row,
    int Column,
    int Span,
    int Lane,
    /// <summary>왼쪽이 이어짐 (지난주·앞 칸에서 계속) → 왼쪽 모서리를 둥글게 하지 않음</summary>
    bool ContinuesLeft,
    /// <summary>오른쪽이 이어짐</summary>
    bool ContinuesRight)
{
    /// <summary>막대 안 글자: 여러 날 막대는 번호 없이 제목, 하루 일정은 "1. 제목", 할 일은 제목 (체크 표시는 따로)</summary>
    public string Label => Item.Kind == DayItemKind.Task ? Item.Title
        : Item.Number > 0 ? $"{Item.Number}. {Item.Title}" : Item.Title;
}

/// <summary>한 주(행)의 배치. Overflow[열] = 그 날 숨겨진 항목 수 (+N)</summary>
public sealed record RowLayout(int Row, bool HasHolidayLine, int Lanes, IReadOnlyList<LaneItem> Items, IReadOnlyList<int> Overflow);

public sealed record MonthLayout(IReadOnlyList<RowLayout> Rows)
{
    public static MonthLayout Empty { get; } = new(Array.Empty<RowLayout>());
}

/// <summary>
/// 월 보기 막대 배치 (구글 캘린더 방식).
///  1) 여러 날 일정: 주마다 한 막대, 시작이 빠르고 긴 것부터 위 줄(lane)
///  2) 하루 항목(종일 → 시간순 → 미완료 할 일 → 완료 할 일): 그 칸의 빈 줄 중 가장 위
///  3) 칸에 다 안 들어가면 마지막 줄은 "+N" (그 날 숨겨진 항목 수)
///  공휴일이 있는 주는 날짜 아래 한 줄을 공휴일 이름에 내줌 (막대가 주 전체에서 같은 높이로 이어지도록 행 단위)
/// </summary>
public static class MonthLayoutBuilder
{
    private sealed record Seg(DayItem Item, int First, int Last, bool FromBefore, bool ToAfter, CalendarEvent Event);

    public static MonthLayout Build(
        MonthGrid grid,
        IReadOnlyList<CalendarEvent> events,
        IReadOnlyList<TaskItem> tasks,
        Func<CalendarEvent, string> colorOf,
        string taskColorHex,
        Func<DateOnly, bool> isHoliday,
        int maxLines)
    {
        var rows = new List<RowLayout>(grid.Rows);
        for (int r = 0; r < grid.Rows; r++)
        {
            var dates = grid.Cells.Where(c => c.Row == r).OrderBy(c => c.Column).Select(c => c.Date).ToArray();
            bool holidayLine = dates.Any(isHoliday);
            int capacity = Math.Max(0, maxLines - (holidayLine ? 1 : 0));
            rows.Add(BuildRow(r, dates, events, tasks, colorOf, taskColorHex, holidayLine, capacity));
        }
        return new MonthLayout(rows);
    }

    internal static RowLayout BuildRow(int row, DateOnly[] dates, IReadOnlyList<CalendarEvent> events, IReadOnlyList<TaskItem> tasks,
        Func<CalendarEvent, string> colorOf, string taskColorHex, bool holidayLine, int capacity)
    {
        int cols = dates.Length;
        var multi = new List<Seg>();
        var singles = new List<DayItem>[cols];
        for (int c = 0; c < cols; c++) singles[c] = new List<DayItem>();
        var singleEvents = new List<CalendarEvent>[cols];
        for (int c = 0; c < cols; c++) singleEvents[c] = new List<CalendarEvent>();

        foreach (var e in events)
        {
            int first = -1, last = -1;
            for (int c = 0; c < cols; c++)
            {
                if (!e.OccursOn(dates[c])) continue;
                if (first < 0) first = c;
                last = c;
            }
            if (first < 0) continue;

            var (firstDay, lastDay) = DaysOf(e);
            if (lastDay > firstDay)
                multi.Add(new Seg(new DayItem(DayItemKind.Event, e.Title, colorOf(e), 0, false, e, null),
                    first, last, firstDay < dates[first], lastDay > dates[last], e));
            else
                singleEvents[first].Add(e);
        }

        // 하루 항목: 일정 (종일 → 시간순, 번호는 그날 하루 일정끼리) → 할 일
        for (int c = 0; c < cols; c++)
        {
            int n = 1;
            foreach (var e in singleEvents[c]
                         .OrderBy(e => e.IsAllDay ? 0 : 1).ThenBy(e => e.Start).ThenBy(e => e.End)
                         .ThenBy(e => e.Title, StringComparer.CurrentCulture).ThenBy(e => e.Id, StringComparer.Ordinal))
                singles[c].Add(new DayItem(DayItemKind.Event, e.Title, colorOf(e), n++, false, e, null));

            foreach (var t in tasks.Where(t => t.Due == dates[c])
                         .OrderBy(t => t.IsCompleted ? 1 : 0)
                         .ThenBy(t => t.Position ?? "", StringComparer.Ordinal)
                         .ThenBy(t => t.Title, StringComparer.CurrentCulture))
                singles[c].Add(new DayItem(DayItemKind.Task, t.Title, taskColorHex, 0, t.IsCompleted, null, t));
        }

        // 줄 배정
        var occupied = new List<bool[]>();
        bool Free(int lane, int from, int to)
        {
            if (lane >= occupied.Count) return true;
            for (int c = from; c <= to; c++) if (occupied[lane][c]) return false;
            return true;
        }
        void Take(int lane, int from, int to)
        {
            while (occupied.Count <= lane) occupied.Add(new bool[cols]);
            for (int c = from; c <= to; c++) occupied[lane][c] = true;
        }

        var placed = new List<(DayItem Item, int First, int Last, int Lane, bool FromBefore, bool ToAfter)>();
        foreach (var s in multi
                     .OrderBy(s => s.First).ThenByDescending(s => s.Last - s.First)
                     .ThenBy(s => s.Event.IsAllDay ? 0 : 1).ThenBy(s => s.Event.Start)
                     .ThenBy(s => s.Event.Title, StringComparer.CurrentCulture).ThenBy(s => s.Event.Id, StringComparer.Ordinal))
        {
            int lane = 0;
            while (!Free(lane, s.First, s.Last)) lane++;
            Take(lane, s.First, s.Last);
            placed.Add((s.Item, s.First, s.Last, lane, s.FromBefore, s.ToAfter));
        }
        for (int c = 0; c < cols; c++)
        {
            foreach (var item in singles[c])
            {
                int lane = 0;
                while (!Free(lane, c, c)) lane++;
                Take(lane, c, c);
                placed.Add((item, c, c, lane, false, false));
            }
        }

        // 칸마다 보이는 줄 수: 다 들어가면 capacity, 넘치면 마지막 줄을 "+N"에 양보
        var limit = new int[cols];
        var overflow = new int[cols];
        for (int c = 0; c < cols; c++)
        {
            var lanesHere = placed.Where(p => p.First <= c && c <= p.Last).Select(p => p.Lane).ToList();
            limit[c] = lanesHere.All(l => l < capacity) ? capacity : Math.Max(0, capacity - 1);
            overflow[c] = lanesHere.Count(l => l >= limit[c]);
        }

        // 막대: 숨겨지는 칸에서 끊어 여러 조각으로
        var items = new List<LaneItem>();
        foreach (var p in placed)
        {
            int c = p.First;
            while (c <= p.Last)
            {
                if (p.Lane >= limit[c]) { c++; continue; }
                int start = c;
                while (c + 1 <= p.Last && p.Lane < limit[c + 1]) c++;
                items.Add(new LaneItem(p.Item, row, start, c - start + 1, p.Lane,
                    ContinuesLeft: start > p.First || p.FromBefore,
                    ContinuesRight: c < p.Last || p.ToAfter));
                c++;
            }
        }

        return new RowLayout(row, holidayLine, capacity, items, overflow);
    }

    /// <summary>일정이 걸친 첫날·마지막 날 (종일은 끝 미포함, 시간 일정은 끝 시각 직전까지)</summary>
    internal static (DateOnly First, DateOnly Last) DaysOf(CalendarEvent e)
    {
        var first = DateOnly.FromDateTime(e.Start);
        DateOnly last;
        if (e.IsAllDay)
            last = e.End > e.Start ? DateOnly.FromDateTime(e.End).AddDays(-1) : first;
        else
            last = e.End > e.Start ? DateOnly.FromDateTime(e.End.AddTicks(-1)) : first;
        return (first, last < first ? first : last);
    }
}
