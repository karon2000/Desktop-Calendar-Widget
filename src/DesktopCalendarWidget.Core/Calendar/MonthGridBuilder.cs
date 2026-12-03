using DesktopCalendarWidget.Core.Domain;

namespace DesktopCalendarWidget.Core.Calendar;

/// <summary>격자 칸 하나. MonthOffset: 보는 달 = 0, 앞 달 = -1, 다음 달 = +1.</summary>
public readonly record struct GridCell(DateOnly Date, int Row, int Column, int MonthOffset)
{
    public bool IsInViewedMonth => MonthOffset == 0;
}

/// <summary>
/// 월 경계 굵은 선의 한 선분. 좌표는 칸 단위 (x = 열 경계 0..7, y = 행 경계 0..Rows).
/// 예: (3,0)-(3,1)은 0행의 2열과 3열 사이 세로선.
/// </summary>
public readonly record struct GridLine(int X1, int Y1, int X2, int Y2)
{
    public bool IsVertical => X1 == X2;
}

/// <summary>각 달 1일 칸 위에 붙는 "N월" 탭</summary>
public readonly record struct MonthTab(int Row, int Column, int Month, bool IsViewedMonth);

public sealed record MonthGrid(
    YearMonth Month,
    DayOfWeek FirstDayOfWeek,
    int Rows,
    IReadOnlyList<GridCell> Cells,
    IReadOnlyList<GridLine> Boundaries,
    IReadOnlyList<MonthTab> Tabs,
    IReadOnlyList<int> WeekNumbers)
{
    public DateOnly FirstDate => Cells[0].Date;
    public DateOnly LastDate => Cells[^1].Date;

    /// <summary>열 순서대로의 요일 (주 시작 요일 반영)</summary>
    public IEnumerable<DayOfWeek> ColumnDays =>
        Enumerable.Range(0, 7).Select(i => (DayOfWeek)(((int)FirstDayOfWeek + i) % 7));
}

/// <summary>
/// 달력 격자 계산 (설계 문서 §1.3).
///  - 행 수 = 보는 달이 걸친 주 수 (4~6)
///  - 앞·뒤 달 날짜도 같은 줄에 채움
///  - 달이 바뀌는 칸 사이에 굵은 경계선 (계단 모양)
/// </summary>
public static class MonthGridBuilder
{
    public static MonthGrid Build(YearMonth month, DayOfWeek firstDayOfWeek, WeekNumberRule weekRule = WeekNumberRule.Iso8601)
    {
        DateOnly first = month.FirstDay;
        int lead = ((int)first.DayOfWeek - (int)firstDayOfWeek + 7) % 7;
        int rows = (lead + month.DaysInMonth + 6) / 7;
        DateOnly start = first.AddDays(-lead);

        var cells = new GridCell[rows * 7];
        for (int i = 0; i < cells.Length; i++)
        {
            DateOnly d = start.AddDays(i);
            int offset = d < first ? -1 : d > month.LastDay ? 1 : 0;
            cells[i] = new GridCell(d, i / 7, i % 7, offset);
        }

        var lines = new List<GridLine>();
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < 7; c++)
            {
                GridCell cell = cells[r * 7 + c];
                // 오른쪽 칸과 달이 다르면 세로선
                if (c < 6 && cells[r * 7 + c + 1].MonthOffset != cell.MonthOffset)
                    lines.Add(new GridLine(c + 1, r, c + 1, r + 1));
                // 아래 칸과 달이 다르면 가로선
                if (r < rows - 1 && cells[(r + 1) * 7 + c].MonthOffset != cell.MonthOffset)
                    lines.Add(new GridLine(c, r + 1, c + 1, r + 1));
            }
        }

        var tabs = cells.Where(c => c.Date.Day == 1)
            .Select(c => new MonthTab(c.Row, c.Column, c.Date.Month, c.IsInViewedMonth))
            .ToList();

        var weeks = Enumerable.Range(0, rows)
            .Select(r => WeekNumberService.ForRow(cells[r * 7].Date, firstDayOfWeek, weekRule))
            .ToList();

        return new MonthGrid(month, firstDayOfWeek, rows, cells, MergeLines(lines), tabs, weeks);
    }

    /// <summary>한 줄로 이어지는 선분을 합친다 (그리기 깔끔하게)</summary>
    internal static List<GridLine> MergeLines(List<GridLine> lines)
    {
        var result = new List<GridLine>();
        foreach (var group in lines.GroupBy(l => (l.IsVertical, Pos: l.IsVertical ? l.X1 : l.Y1)))
        {
            var sorted = group.Select(l => l.IsVertical ? (A: l.Y1, B: l.Y2) : (A: l.X1, B: l.X2))
                .OrderBy(s => s.A).ToList();
            int a = sorted[0].A, b = sorted[0].B;
            foreach (var s in sorted.Skip(1))
            {
                if (s.A <= b) { b = Math.Max(b, s.B); continue; }
                result.Add(Make(group.Key.IsVertical, group.Key.Pos, a, b));
                (a, b) = s;
            }
            result.Add(Make(group.Key.IsVertical, group.Key.Pos, a, b));
        }
        return result;

        static GridLine Make(bool vertical, int pos, int a, int b) =>
            vertical ? new GridLine(pos, a, pos, b) : new GridLine(a, pos, b, pos);
    }
}
