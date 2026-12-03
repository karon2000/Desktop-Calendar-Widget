using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using DesktopCalendarWidget.Core.Editing;

namespace DesktopCalendarWidget.Core.Google;

/// <summary>일정 편집 ↔ 구글 Calendar API JSON (순수 함수, 단위 테스트 대상)</summary>
public static class EventJson
{
    public const string Fields = "id,summary,location,description,start,end,recurrence,recurringEventId,originalStartTime,reminders,eventType";

    /// <summary>
    /// insert/patch 본문. 종일↔시간 전환 때 반대쪽 값이 남지 않도록 date/dateTime 중 안 쓰는 쪽은 null로 보냄.
    /// recurrence가 null이면 반복 항목을 보내지 않음 (회차 수정).
    /// </summary>
    public static string Build(EventDraft d, string? timeZone, IReadOnlyList<string>? recurrence)
    {
        var o = new JsonObject
        {
            ["summary"] = d.Title.Trim(),
            ["location"] = d.Location ?? "",
            ["description"] = d.Description ?? "",
            ["start"] = Time(d.Start, d.IsAllDay, timeZone),
            ["end"] = Time(d.End, d.IsAllDay, timeZone),
            ["reminders"] = d.Reminders.UseDefault
                ? new JsonObject { ["useDefault"] = true }
                : new JsonObject
                {
                    ["useDefault"] = false,
                    ["overrides"] = new JsonArray(d.Reminders.Minutes.Distinct().Take(EventReminders.Max)
                        .Select(m => (JsonNode)new JsonObject { ["method"] = "popup", ["minutes"] = m }).ToArray()),
                },
        };
        if (recurrence is not null)
            o["recurrence"] = new JsonArray(recurrence.Select(l => (JsonNode)JsonValue.Create(l)!).ToArray());
        return o.ToJsonString();
    }

    /// <summary>반복 줄만 바꾸는 본문 ("이후 모두"의 원본 끝내기·되돌리기)</summary>
    public static string RecurrenceOnly(IReadOnlyList<string> recurrence) =>
        new JsonObject { ["recurrence"] = new JsonArray(recurrence.Select(l => (JsonNode)JsonValue.Create(l)!).ToArray()) }.ToJsonString();

    private static JsonObject Time(DateTime t, bool allDay, string? timeZone)
    {
        if (allDay)
            return new JsonObject { ["date"] = t.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ["dateTime"] = null, ["timeZone"] = null };
        var o = new JsonObject
        {
            ["date"] = null,
            ["dateTime"] = GoogleMapper.Rfc3339(new DateTimeOffset(DateTime.SpecifyKind(t, DateTimeKind.Local))),
        };
        if (timeZone is not null) o["timeZone"] = timeZone;
        return o;
    }

    public static FullEvent Parse(JsonElement e, string calendarId)
    {
        var start = e.GetProperty("start");
        bool allDay = start.TryGetProperty("date", out _);
        var basic = GoogleMapper.ToEvent(e, calendarId) ?? throw new FormatException("일정 형식을 읽을 수 없습니다.");

        var recurrence = e.TryGetProperty("recurrence", out var rec) && rec.ValueKind == JsonValueKind.Array
            ? rec.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList()
            : new List<string>();

        DateTime? originalStart = null;
        if (e.TryGetProperty("originalStartTime", out var os))
        {
            if (os.TryGetProperty("date", out var od)) originalStart = GoogleMapper.ParseDate(od.GetString()!);
            else if (os.TryGetProperty("dateTime", out var odt)) originalStart = GoogleMapper.ParseDateTime(odt.GetString()!);
        }

        var reminders = EventReminders.Default;
        if (e.TryGetProperty("reminders", out var r))
        {
            bool useDefault = r.TryGetProperty("useDefault", out var ud) && ud.ValueKind == JsonValueKind.True;
            var minutes = r.TryGetProperty("overrides", out var ov) && ov.ValueKind == JsonValueKind.Array
                ? ov.EnumerateArray().Where(x => x.TryGetProperty("minutes", out _)).Select(x => x.GetProperty("minutes").GetInt32()).ToList()
                : new List<int>();
            reminders = new EventReminders(useDefault, minutes);
        }

        return new FullEvent
        {
            Id = basic.Id,
            RecurringEventId = basic.RecurringEventId,
            OriginalStart = originalStart,
            Recurrence = recurrence,
            TimeZone = start.TryGetProperty("timeZone", out var tz) ? tz.GetString() : null,
            EventType = GoogleMapper.Str(e, "eventType"),
            Draft = new EventDraft
            {
                Title = GoogleMapper.Str(e, "summary") ?? "",
                CalendarId = calendarId,
                IsAllDay = allDay,
                Start = basic.Start,
                End = basic.End,
                Location = basic.Location,
                Description = basic.Description,
                Reminders = reminders,
                Repeat = RepeatRule.Parse(recurrence, basic.Start),
            },
        };
    }
}
