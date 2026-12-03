using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DesktopCalendarWidget.Core.Calendar;
using DesktopCalendarWidget.Core.Data;
using DesktopCalendarWidget.Core.Domain;

namespace DesktopCalendarWidget.Data;

/// <summary>
/// 화면 확인용 가짜 데이터 (실행 인수 --fake). 오늘 날짜 기준으로 만든다.
/// 공휴일은 양력 고정일 + 음력 변환(설·추석·부처님 오신 날)으로 계산 — 대체공휴일은 생략 (3-2부터 구글 공휴일 캘린더 사용).
/// </summary>
internal sealed class FakeCalendarDataSource : ICalendarDataSource
{
    private static readonly CalendarInfo Personal = new("personal", "내 캘린더", "#4F8EF7", IsPrimary: true);
    private static readonly CalendarInfo Work = new("work", "업무", "#F25C54");
    private static readonly CalendarInfo Family = new("family", "가족", "#7BC86C");

    private readonly List<TaskItem> _tasks;

    public DataSourceStatus Status { get; } =
        new(IsSignedIn: true, IsOffline: false, LastSyncFailed: false, Description: "가짜 데이터 (화면 확인용, --fake)");

    public event EventHandler? Changed;

    public Task SyncAsync(IReadOnlyCollection<YearMonth> months, bool full, CancellationToken ct = default)
    {
        Changed?.Invoke(this, EventArgs.Empty);
        return System.Threading.Tasks.Task.CompletedTask;
    }

    public Task ImportRangeAsync(YearMonth from, YearMonth to, IProgress<(int Done, int Total)>? progress, CancellationToken ct = default)
    {
        progress?.Report((1, 1));
        return System.Threading.Tasks.Task.CompletedTask;
    }

    public FakeCalendarDataSource()
    {
        DateOnly today = DateOnly.FromDateTime(DateTime.Today);
        _tasks = new List<TaskItem>
        {
            Task("t1", "보고서 제출", today.AddDays(-2)),
            Task("t2", "장보기", today),
            Task("t3", "택배 반품", today),
            Task("t4", "우편 발송", today, done: true, completedAt: DateTime.Now.AddHours(-2)),
            Task("t5", "치과 예약 전화", today.AddDays(3)),
            Task("t6", "자동차 보험 갱신", today.AddDays(12)),
            Task("t7", "월세 만료", new DateOnly(2028, 7, 31)),
            Task("t8", "책 반납", null),
            Task("t9", "사진 정리", null),
            Task("t10", "세금 신고", today.AddDays(-20), done: true, completedAt: DateTime.Now.AddDays(-3)),
        };
    }

    public CalendarSnapshot GetSnapshot(DateOnly from, DateOnly to)
    {
        var events = new List<CalendarEvent>();
        DateOnly today = DateOnly.FromDateTime(DateTime.Today);

        for (DateOnly d = from; d <= to; d = d.AddDays(1))
        {
            // 매주 화·금: 피드메이커 N차 (스크린샷 재현)
            if (d.DayOfWeek is DayOfWeek.Tuesday or DayOfWeek.Friday)
            {
                int n = (d.DayNumber - new DateOnly(2026, 1, 6).DayNumber) / 7 + 1;
                events.Add(Timed($"feed-{d}", Work, $"피드메이커 {Math.Max(1, n)}차", d, 10, 11));
            }
            // 매월 15일: 관리비 납부 (종일)
            if (d.Day == 15) events.Add(AllDay($"fee-{d}", Personal, "관리비 납부", d, 1));
            // 매주 일요일 저녁: 가족 통화
            if (d.DayOfWeek == DayOfWeek.Sunday) events.Add(Timed($"call-{d}", Family, "가족 통화", d, 19, 20));
        }

        // 오늘: 넘침(+N) 확인용으로 일정 여러 개
        if (today >= from && today <= to)
        {
            events.Add(Timed("today-1", Personal, "아침 운동", today, 7, 8));
            events.Add(Timed("today-2", Work, "주간 회의", today, 9, 10));
            events.Add(Timed("today-3", Work, "고객사 미팅 — 이름이 아주 긴 일정 제목은 칸 끝에서 말줄임", today, 14, 15));
            events.Add(Timed("today-4", Personal, "저녁 약속", today, 19, 21));
        }

        // 여러 날 일정: 다음 주 수~금 출장
        DateOnly trip = today.AddDays(7 - (int)today.DayOfWeek + 3);
        if (trip <= to && trip.AddDays(3) >= from)
            events.Add(AllDay("trip", Work, "부산 출장", trip, 3));

        var holidays = Holidays(from.Year, to.Year).Where(h => h.Date >= from && h.Date <= to).ToList();

        var snapshot = new CalendarSnapshot(
            new[] { Personal, Work, Family },
            events,
            holidays,
            new[] { new TaskListInfo("default", "내 할 일") },
            _tasks.ToList());
        return snapshot;
    }

    /// <summary>할 일 완료 전환 (3-1: 메모리에서만 — 다시 실행하면 원래대로)</summary>
    public Task SetTaskCompletedAsync(TaskItem task, bool completed, CancellationToken ct = default)
    {
        int i = _tasks.FindIndex(t => t.Id == task.Id);
        if (i >= 0)
            _tasks[i] = _tasks[i] with { IsCompleted = completed, CompletedAt = completed ? DateTime.Now : null };
        Changed?.Invoke(this, EventArgs.Empty);
        return System.Threading.Tasks.Task.CompletedTask;
    }

    // ------------------------------------------------------------------ 만들기 도우미

    private static CalendarEvent Timed(string id, CalendarInfo cal, string title, DateOnly d, int startHour, int endHour) => new()
    {
        Id = id, CalendarId = cal.Id, Title = title,
        Start = d.ToDateTime(new TimeOnly(startHour, 0)), End = d.ToDateTime(new TimeOnly(endHour, 0)),
    };

    private static CalendarEvent AllDay(string id, CalendarInfo cal, string title, DateOnly d, int days) => new()
    {
        Id = id, CalendarId = cal.Id, Title = title, IsAllDay = true,
        Start = d.ToDateTime(TimeOnly.MinValue), End = d.AddDays(days).ToDateTime(TimeOnly.MinValue),
    };

    private static TaskItem Task(string id, string title, DateOnly? due, bool done = false, DateTime? completedAt = null) => new()
    {
        Id = id, ListId = "default", Title = title, Due = due, IsCompleted = done, CompletedAt = completedAt, Position = id.PadLeft(4, '0'),
    };

    private static IEnumerable<HolidayEntry> Holidays(int fromYear, int toYear)
    {
        for (int y = fromYear; y <= toYear; y++)
        {
            yield return new(new DateOnly(y, 1, 1), "신정", HolidayKind.Public);
            yield return new(new DateOnly(y, 3, 1), "삼일절", HolidayKind.Public);
            yield return new(new DateOnly(y, 5, 5), "어린이날", HolidayKind.Public);
            yield return new(new DateOnly(y, 5, 8), "어버이날", HolidayKind.Observance); // 기념일 → 표시 안 됨
            yield return new(new DateOnly(y, 6, 6), "현충일", HolidayKind.Public);
            yield return new(new DateOnly(y, 8, 15), "광복절", HolidayKind.Public);
            yield return new(new DateOnly(y, 10, 3), "개천절", HolidayKind.Public);
            yield return new(new DateOnly(y, 10, 9), "한글날", HolidayKind.Public);
            yield return new(new DateOnly(y, 12, 25), "기독탄신일", HolidayKind.Public);

            foreach (var (month, day, name) in new[] { (1, 1, "설날"), (8, 15, "추석") })
            {
                // 음력 연도 y의 명절. 설날은 양력 y년, 추석도 양력 y년에 있음
                if (LunarDateService.ToSolar(y, month, day) is { } main)
                {
                    yield return new(main.AddDays(-1), $"{name} 연휴", HolidayKind.Public);
                    yield return new(main, name, HolidayKind.Public);
                    yield return new(main.AddDays(1), $"{name} 연휴", HolidayKind.Public);
                }
            }
            if (LunarDateService.ToSolar(y, 4, 8) is { } buddha)
                yield return new(buddha, "부처님 오신 날", HolidayKind.Public);
        }
    }
}
