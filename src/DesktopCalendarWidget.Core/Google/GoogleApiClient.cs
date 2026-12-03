using System.Net;
using System.Text;
using System.Text.Json;
using DesktopCalendarWidget.Core.Diagnostics;
using DesktopCalendarWidget.Core.Domain;
using DesktopCalendarWidget.Core.Editing;

namespace DesktopCalendarWidget.Core.Google;

/// <summary>
/// Google Calendar v3 / Tasks v1 REST 호출 (HttpClient 직접 사용 — 구글 클라이언트 라이브러리보다 가볍고 단일 exe 크기·메모리가 작음).
/// 재시도: 429·5xx·속도 제한 403은 1s→2s→4s 백오프 최대 3회, 401은 토큰 갱신 후 1회.
/// 로그에는 경로의 종류와 상태 코드만 (캘린더 ID·제목 등은 기록하지 않음).
/// </summary>
public sealed class GoogleApiClient : IGoogleApi
{
    private const string CalendarBase = "https://www.googleapis.com/calendar/v3";
    private const string TasksBase = "https://tasks.googleapis.com/tasks/v1";

    private readonly HttpClient _http;
    private readonly GoogleAccount _account;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public GoogleApiClient(HttpClient http, GoogleAccount account, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _http = http;
        _account = account;
        _delay = delay ?? Task.Delay;
    }

    // ------------------------------------------------------------------ 캘린더

    public async Task<IReadOnlyList<GoogleCalendarEntry>> GetCalendarsAsync(CancellationToken ct)
    {
        var result = new List<GoogleCalendarEntry>();
        await foreach (var item in PagesAsync("calendarList",
            $"{CalendarBase}/users/me/calendarList?maxResults=250&showHidden=false" +
            "&fields=nextPageToken,items(id,summary,summaryOverride,backgroundColor,accessRole,primary,selected,deleted)", ct))
        {
            if (GoogleMapper.ToCalendar(item) is { } c) result.Add(c);
        }
        return result;
    }

    public async Task<IReadOnlyList<CalendarEvent>> GetEventsAsync(string calendarId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var result = new List<CalendarEvent>();
        string url = $"{CalendarBase}/calendars/{Uri.EscapeDataString(calendarId)}/events" +
                     $"?timeMin={Uri.EscapeDataString(GoogleMapper.Rfc3339(from))}" +
                     $"&timeMax={Uri.EscapeDataString(GoogleMapper.Rfc3339(to))}" +
                     "&singleEvents=true&orderBy=startTime&maxResults=2500" +
                     "&fields=nextPageToken,items(id,status,summary,start,end,colorId,location,description,recurringEventId,eventType)";
        await foreach (var item in PagesAsync("events", url, ct))
        {
            if (GoogleMapper.ToEvent(item, calendarId) is { } e) result.Add(e);
        }
        return result;
    }

    // ------------------------------------------------------------------ 할 일

    public async Task<IReadOnlyList<TaskListInfo>> GetTaskListsAsync(CancellationToken ct)
    {
        var result = new List<TaskListInfo>();
        await foreach (var item in PagesAsync("tasklists", $"{TasksBase}/users/@me/lists?maxResults=100&fields=nextPageToken,items(id,title)", ct))
        {
            if (GoogleMapper.ToTaskList(item) is { } l) result.Add(l);
        }
        return result;
    }

    /// <summary>
    /// 두 번 조회해 합침: ① 미완료 전체 ② 최근 완료(completedMin 이후).
    /// completedMin을 한 번에 같이 주면 완료일이 없는 미완료 할 일이 빠짐 (3-2 확인 7번: 월세 할 일이 안 보이던 원인).
    /// </summary>
    public async Task<IReadOnlyList<TaskItem>> GetTasksAsync(string listId, DateTimeOffset completedMin, CancellationToken ct)
    {
        string baseUrl = $"{TasksBase}/lists/{Uri.EscapeDataString(listId)}/tasks?maxResults=100" +
                         "&fields=nextPageToken,items(id,title,status,due,completed,notes,position,deleted)";
        var byId = new Dictionary<string, TaskItem>(StringComparer.Ordinal);

        await foreach (var item in PagesAsync("tasks", baseUrl + "&showCompleted=false&showDeleted=false", ct))
            if (GoogleMapper.ToTask(item, listId) is { } t) byId[t.Id] = t;

        string min = Uri.EscapeDataString(completedMin.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"));
        await foreach (var item in PagesAsync("tasks", baseUrl + $"&showCompleted=true&showHidden=true&showDeleted=false&completedMin={min}", ct))
            if (GoogleMapper.ToTask(item, listId) is { IsCompleted: true } t) byId[t.Id] = t;

        return byId.Values.ToList();
    }

    public async Task<TaskItem> SetTaskCompletedAsync(TaskItem task, bool completed, CancellationToken ct)
    {
        string url = $"{TasksBase}/lists/{Uri.EscapeDataString(task.ListId)}/tasks/{Uri.EscapeDataString(task.Id)}";
        // 미완료로 되돌릴 때는 completed 값을 null로 지워야 함
        string body = completed ? "{\"status\":\"completed\"}" : "{\"status\":\"needsAction\",\"completed\":null}";
        using var doc = await SendAsync("tasks.patch", () => new HttpRequestMessage(HttpMethod.Patch, url)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        }, ct).ConfigureAwait(false);
        return GoogleMapper.ToTask(doc.RootElement, task.ListId)
               ?? task with { IsCompleted = completed, CompletedAt = completed ? DateTime.Now : null };
    }

    // ------------------------------------------------------------------ 편집 (3-3)

    private static string EventUrl(string calendarId, string? eventId = null) =>
        $"{CalendarBase}/calendars/{Uri.EscapeDataString(calendarId)}/events" + (eventId is null ? "" : "/" + Uri.EscapeDataString(eventId));

    private static StringContent JsonBody(string json) => new(json, Encoding.UTF8, "application/json");

    public async Task<FullEvent> GetEventAsync(string calendarId, string eventId, CancellationToken ct)
    {
        using var doc = await SendAsync("events.get", () => new HttpRequestMessage(HttpMethod.Get,
            EventUrl(calendarId, eventId) + "?fields=" + Uri.EscapeDataString(EventJson.Fields)), ct).ConfigureAwait(false);
        return EventJson.Parse(doc.RootElement, calendarId);
    }

    public async Task<string> InsertEventAsync(string calendarId, string json, CancellationToken ct)
    {
        using var doc = await SendAsync("events.insert", () => new HttpRequestMessage(HttpMethod.Post, EventUrl(calendarId) + "?fields=id")
        {
            Content = JsonBody(json),
        }, ct).ConfigureAwait(false);
        return GoogleMapper.Str(doc.RootElement, "id") ?? "";
    }

    public async Task PatchEventAsync(string calendarId, string eventId, string json, CancellationToken ct)
    {
        using var _ = await SendAsync("events.patch", () => new HttpRequestMessage(HttpMethod.Patch, EventUrl(calendarId, eventId) + "?fields=id")
        {
            Content = JsonBody(json),
        }, ct).ConfigureAwait(false);
    }

    public async Task MoveEventAsync(string calendarId, string eventId, string destinationCalendarId, CancellationToken ct)
    {
        using var _ = await SendAsync("events.move", () => new HttpRequestMessage(HttpMethod.Post,
            EventUrl(calendarId, eventId) + "/move?fields=id&destination=" + Uri.EscapeDataString(destinationCalendarId)), ct).ConfigureAwait(false);
    }

    public async Task DeleteEventAsync(string calendarId, string eventId, CancellationToken ct)
    {
        try
        {
            using var _ = await SendAsync("events.delete", () => new HttpRequestMessage(HttpMethod.Delete, EventUrl(calendarId, eventId)), ct).ConfigureAwait(false);
        }
        catch (GoogleApiException ex) when (ex.StatusCode is 404 or 410)
        {
            CoreLog.Info("events.delete: 이미 삭제됨");
        }
    }

    public async Task<string?> GetCalendarTimeZoneAsync(string calendarId, CancellationToken ct)
    {
        using var doc = await SendAsync("calendars.get", () => new HttpRequestMessage(HttpMethod.Get,
            $"{CalendarBase}/calendars/{Uri.EscapeDataString(calendarId)}?fields=timeZone"), ct).ConfigureAwait(false);
        return GoogleMapper.Str(doc.RootElement, "timeZone");
    }

    private static string TaskUrl(string listId, string? taskId = null) =>
        $"{TasksBase}/lists/{Uri.EscapeDataString(listId)}/tasks" + (taskId is null ? "" : "/" + Uri.EscapeDataString(taskId));

    /// <summary>마감일은 날짜만 의미 있음 → 그날 0시 UTC로 보냄 (구글 할 일 앱과 같은 형식)</summary>
    internal static string TaskJson(TaskDraft d) => new System.Text.Json.Nodes.JsonObject
    {
        ["title"] = d.Title.Trim(),
        ["notes"] = d.Notes ?? "",
        ["due"] = d.Due is { } due ? due.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + "T00:00:00.000Z" : null,
    }.ToJsonString();

    public async Task<TaskItem> InsertTaskAsync(TaskDraft draft, CancellationToken ct)
    {
        using var doc = await SendAsync("tasks.insert", () => new HttpRequestMessage(HttpMethod.Post, TaskUrl(draft.ListId))
        {
            Content = JsonBody(TaskJson(draft)),
        }, ct).ConfigureAwait(false);
        return GoogleMapper.ToTask(doc.RootElement, draft.ListId) ?? throw new GoogleApiException(0, "invalidTaskResponse");
    }

    /// <summary>같은 목록이면 patch, 다른 목록이면 새 목록에 만들고(완료 상태 유지) 원래 것을 지움</summary>
    public async Task<TaskItem> UpdateTaskAsync(TaskItem original, TaskDraft draft, CancellationToken ct)
    {
        if (draft.ListId != original.ListId)
        {
            var created = await InsertTaskAsync(draft, ct).ConfigureAwait(false);
            if (original.IsCompleted) created = await SetTaskCompletedAsync(created, true, ct).ConfigureAwait(false);
            await DeleteTaskAsync(original, ct).ConfigureAwait(false);
            return created;
        }
        using var doc = await SendAsync("tasks.patch", () => new HttpRequestMessage(HttpMethod.Patch, TaskUrl(original.ListId, original.Id))
        {
            Content = JsonBody(TaskJson(draft)),
        }, ct).ConfigureAwait(false);
        return GoogleMapper.ToTask(doc.RootElement, original.ListId) ?? throw new GoogleApiException(0, "invalidTaskResponse");
    }

    public async Task DeleteTaskAsync(TaskItem task, CancellationToken ct)
    {
        try
        {
            using var _ = await SendAsync("tasks.delete", () => new HttpRequestMessage(HttpMethod.Delete, TaskUrl(task.ListId, task.Id)), ct).ConfigureAwait(false);
        }
        catch (GoogleApiException ex) when (ex.StatusCode is 404 or 410)
        {
            CoreLog.Info("tasks.delete: 이미 삭제됨");
        }
    }

    // ------------------------------------------------------------------ 공통

    private async IAsyncEnumerable<JsonElement> PagesAsync(string kind, string url,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        string? pageToken = null;
        int pages = 0;
        do
        {
            string pageUrl = pageToken is null ? url : url + "&pageToken=" + Uri.EscapeDataString(pageToken);
            using var doc = await SendAsync(kind, () => new HttpRequestMessage(HttpMethod.Get, pageUrl), ct).ConfigureAwait(false);
            var root = doc.RootElement;
            if (root.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
                foreach (var item in items.EnumerateArray())
                    yield return item.Clone();
            pageToken = GoogleMapper.Str(root, "nextPageToken");
            if (++pages > 50) { CoreLog.Warn($"{kind}: 페이지가 너무 많아 중단"); break; }
        } while (pageToken is not null);
    }

    private static readonly TimeSpan[] Backoff = { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4) };

    internal async Task<JsonDocument> SendAsync(string kind, Func<HttpRequestMessage> makeRequest, CancellationToken ct)
    {
        bool refreshed = false;
        int retries = 0;
        while (true)
        {
            string token = await _account.GetAccessTokenAsync(forceRefresh: false, ct).ConfigureAwait(false);
            using var req = makeRequest();
            req.Headers.Authorization = GoogleAccount.Bearer(token);

            HttpResponseMessage res;
            try
            {
                res = await _http.SendAsync(req, ct).ConfigureAwait(false);
            }
            catch (HttpRequestException ex)
            {
                throw new OfflineException("구글 서버에 연결할 수 없습니다.", ex);
            }
            catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
            {
                throw new OfflineException("구글 서버 응답 시간이 초과되었습니다.", ex);
            }

            using (res)
            {
                if (res.IsSuccessStatusCode && (res.StatusCode == HttpStatusCode.NoContent || res.Content.Headers.ContentLength == 0))
                    return JsonDocument.Parse("{}");
                if (res.IsSuccessStatusCode)
                    return await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), cancellationToken: ct).ConfigureAwait(false);

                int status = (int)res.StatusCode;
                string? reason = await ReadReasonAsync(res, ct).ConfigureAwait(false);

                if (res.StatusCode == HttpStatusCode.Unauthorized && !refreshed)
                {
                    CoreLog.Info($"{kind}: 401 → 토큰 갱신 후 재시도");
                    await _account.GetAccessTokenAsync(forceRefresh: true, ct).ConfigureAwait(false);
                    refreshed = true;
                    continue;
                }

                bool rateLimited = status == 429 || status >= 500 ||
                                   (status == 403 && reason is "rateLimitExceeded" or "userRateLimitExceeded");
                if (rateLimited && retries < Backoff.Length)
                {
                    CoreLog.Warn($"{kind}: {status} {reason} → {Backoff[retries].TotalSeconds}초 뒤 재시도");
                    await _delay(Backoff[retries++], ct).ConfigureAwait(false);
                    continue;
                }

                CoreLog.Warn($"{kind}: 실패 {status} {reason}");
                if (res.StatusCode == HttpStatusCode.Unauthorized)
                    throw new AuthRequiredException("구글 로그인이 만료되었습니다. 다시 로그인해 주세요.");
                throw new GoogleApiException(status, reason);
            }
        }
    }

    /// <summary>오류 응답에서 이유 코드만 (error.errors[0].reason 또는 error.status)</summary>
    private static async Task<string?> ReadReasonAsync(HttpResponseMessage res, CancellationToken ct)
    {
        try
        {
            using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), cancellationToken: ct).ConfigureAwait(false);
            if (!doc.RootElement.TryGetProperty("error", out var err) || err.ValueKind != JsonValueKind.Object) return null;
            if (err.TryGetProperty("errors", out var list) && list.ValueKind == JsonValueKind.Array && list.GetArrayLength() > 0)
                return GoogleMapper.Str(list[0], "reason");
            return GoogleMapper.Str(err, "status");
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
