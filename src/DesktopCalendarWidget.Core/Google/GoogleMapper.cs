using System.Globalization;
using System.Text.Json;
using DesktopCalendarWidget.Core.Domain;

namespace DesktopCalendarWidget.Core.Google;

/// <summary>구글 API JSON → 도메인 모델 (순수 함수, 단위 테스트 대상)</summary>
public static class GoogleMapper
{
    /// <summary>
    /// 일정 colorId → 색. 구글 캘린더 웹 화면에 보이는 색과 같게 맞춤
    /// (API /colors가 주는 옛 팔레트는 웹 화면 색과 다름).
    /// </summary>
    private static readonly Dictionary<string, string> EventColors = new()
    {
        ["1"] = "#7986CB",  // 라벤더
        ["2"] = "#33B679",  // 세이지
        ["3"] = "#8E24AA",  // 포도
        ["4"] = "#E67C73",  // 플라밍고
        ["5"] = "#F6BF26",  // 바나나
        ["6"] = "#F4511E",  // 귤
        ["7"] = "#039BE5",  // 공작
        ["8"] = "#616161",  // 흑연
        ["9"] = "#3F51B5",  // 블루베리
        ["10"] = "#0B8043", // 바질
        ["11"] = "#D50000", // 토마토
    };

    public static string? EventColor(string? colorId) =>
        colorId is not null && EventColors.TryGetValue(colorId, out var c) ? c : null;

    // ------------------------------------------------------------------ 캘린더 목록

    public static GoogleCalendarEntry? ToCalendar(JsonElement item)
    {
        string? id = Str(item, "id");
        if (id is null) return null;
        if (item.TryGetProperty("deleted", out var del) && del.ValueKind == JsonValueKind.True) return null;

        string name = Str(item, "summaryOverride") ?? Str(item, "summary") ?? id;
        string color = Str(item, "backgroundColor") ?? "#4F8EF7";
        string role = Str(item, "accessRole") ?? "reader";
        bool primary = item.TryGetProperty("primary", out var p) && p.ValueKind == JsonValueKind.True;
        bool selected = item.TryGetProperty("selected", out var s) && s.ValueKind == JsonValueKind.True;

        return new GoogleCalendarEntry(
            new CalendarInfo(id, name, NormalizeHex(color), primary, CanWrite: role is "owner" or "writer"),
            selected);
    }

    // ------------------------------------------------------------------ 일정

    /// <summary>취소된 일정, 근무 위치 표시는 null</summary>
    public static CalendarEvent? ToEvent(JsonElement item, string calendarId)
    {
        string? id = Str(item, "id");
        if (id is null) return null;
        if (Str(item, "status") == "cancelled") return null;
        if (Str(item, "eventType") == "workingLocation") return null;
        if (!item.TryGetProperty("start", out var start) || !item.TryGetProperty("end", out var end)) return null;

        bool allDay = start.TryGetProperty("date", out var sd);
        DateTime s, e;
        if (allDay)
        {
            s = ParseDate(sd.GetString()!);
            e = end.TryGetProperty("date", out var ed) ? ParseDate(ed.GetString()!) : s.AddDays(1);
        }
        else
        {
            if (!start.TryGetProperty("dateTime", out var sdt)) return null;
            s = ParseDateTime(sdt.GetString()!);
            e = end.TryGetProperty("dateTime", out var edt) ? ParseDateTime(edt.GetString()!) : s;
        }

        return new CalendarEvent
        {
            Id = id,
            CalendarId = calendarId,
            Title = Str(item, "summary") is { Length: > 0 } t ? t : "(제목 없음)",
            Start = s,
            End = e,
            IsAllDay = allDay,
            ColorHex = EventColor(Str(item, "colorId")),
            Location = Str(item, "location"),
            Description = Str(item, "description"),
            RecurringEventId = Str(item, "recurringEventId"),
        };
    }

    /// <summary>"2026-12-25" → 그날 0시 (현지)</summary>
    internal static DateTime ParseDate(string s) =>
        DateTime.ParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None);

    /// <summary>RFC 3339 → 현지 시각</summary>
    internal static DateTime ParseDateTime(string s) =>
        DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).LocalDateTime;

    /// <summary>공휴일 캘린더 일정 → 날짜별 공휴일 (여러 날이면 날마다 하나씩)</summary>
    public static IEnumerable<HolidayEntry> ToHolidays(CalendarEvent e)
    {
        var kind = Calendar.HolidayClassifier.Classify(e.Title, e.Description);
        DateOnly first = DateOnly.FromDateTime(e.Start);
        DateOnly last = DateOnly.FromDateTime(e.IsAllDay ? e.End.AddDays(-1) : e.End);
        if (last < first) last = first;
        for (var d = first; d <= last; d = d.AddDays(1))
            yield return new HolidayEntry(d, e.Title, kind);
    }

    // ------------------------------------------------------------------ 할 일

    public static TaskListInfo? ToTaskList(JsonElement item)
    {
        string? id = Str(item, "id");
        return id is null ? null : new TaskListInfo(id, Str(item, "title") ?? "할 일");
    }

    /// <summary>삭제된 것, 제목·메모가 모두 빈 것은 null</summary>
    public static TaskItem? ToTask(JsonElement item, string listId)
    {
        string? id = Str(item, "id");
        if (id is null) return null;
        if (item.TryGetProperty("deleted", out var del) && del.ValueKind == JsonValueKind.True) return null;
        string title = Str(item, "title") ?? "";
        string? notes = Str(item, "notes");
        if (title.Trim().Length == 0 && string.IsNullOrWhiteSpace(notes)) return null;

        // 마감일은 날짜만 의미 있음. "2026-12-03T00:00:00.000Z" → 시간대 변환하지 않고 날짜 부분만
        DateOnly? due = Str(item, "due") is { Length: >= 10 } d
            ? DateOnly.ParseExact(d[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture)
            : null;
        bool completed = Str(item, "status") == "completed";
        DateTime? completedAt = completed && Str(item, "completed") is { } c ? ParseDateTime(c) : null;

        return new TaskItem
        {
            Id = id,
            ListId = listId,
            Title = title.Trim().Length == 0 ? "(제목 없음)" : title,
            Due = due,
            IsCompleted = completed,
            CompletedAt = completedAt,
            Notes = notes,
            Position = Str(item, "position"),
        };
    }

    // ------------------------------------------------------------------ 도우미

    internal static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    internal static string NormalizeHex(string color) =>
        color.StartsWith('#') && color.Length == 7 ? color.ToUpperInvariant() : "#4F8EF7";

    /// <summary>API 요청용 RFC 3339 (현지 오프셋 포함)</summary>
    public static string Rfc3339(DateTimeOffset t) => t.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
}
