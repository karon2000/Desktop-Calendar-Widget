using DesktopCalendarWidget.Core.Diagnostics;
using DesktopCalendarWidget.Core.Domain;
using DesktopCalendarWidget.Core.Google;
using DesktopCalendarWidget.Core.Sync;

namespace DesktopCalendarWidget.Core.Editing;

/// <summary>편집 창을 열 때 받아 둔 일정 (회차 + 반복 원본)</summary>
public sealed record EventEditContext(CalendarEvent Shown, FullEvent Instance, FullEvent? Master)
{
    public bool IsRecurring => Master is not null;

    /// <summary>편집 창 초기값: 회차의 내용 + 원본의 반복 규칙</summary>
    public EventDraft Draft => Instance.Draft with
    {
        Repeat = Master is not null ? RepeatRule.Parse(Master.Recurrence, Master.Draft.Start) : Instance.Draft.Repeat,
    };

    /// <summary>회차의 원래 시작 (옮긴 회차도 원래 자리)</summary>
    public DateTime OccurrenceStart => Instance.OriginalStart ?? Instance.Draft.Start;

    /// <summary>첫 회차면 "이후 모두" = "모두"</summary>
    public bool IsFirstOccurrence => Master is not null && OccurrenceStart == Master.Draft.Start;
}

/// <summary>
/// 일정·할 일 등록·수정·삭제 (설계 §7.4). 결과는 SyncEngine에 바로 반영(할 일)하거나 해당 달을 다시 받음(일정).
/// 반복 일정 범위:
///  - 이 일정만: 회차 ID로 patch/delete
///  - 모든 일정: 원본 ID로 patch/delete (회차에서 옮긴 만큼 원본 시작도 옮김)
///  - 이 일정 및 이후: ① 원본 RRULE에 UNTIL=이 회차 직전 ② 이 회차부터 새 반복 일정 생성. ②가 실패하면 ① 되돌림
/// 로그: 동작 종류와 결과만 (제목·ID 없음).
/// </summary>
public sealed class CalendarEditor
{
    private readonly IGoogleApi _api;
    private readonly SyncEngine _engine;
    private readonly string? _localTimeZone;

    public CalendarEditor(IGoogleApi api, SyncEngine engine, string? localTimeZone)
    {
        _api = api;
        _engine = engine;
        _localTimeZone = localTimeZone;
    }

    public SyncEngine Engine => _engine;

    // ------------------------------------------------------------------ 일정

    public async Task<EventEditContext> LoadEventAsync(CalendarEvent shown, CancellationToken ct = default)
    {
        _engine.EnsureCanEdit();
        return await Guard(async () =>
        {
            var instance = await _api.GetEventAsync(shown.CalendarId, shown.Id, ct).ConfigureAwait(false);
            FullEvent? master = instance.RecurringEventId is { } rid
                ? await _api.GetEventAsync(shown.CalendarId, rid, ct).ConfigureAwait(false)
                : null;
            return new EventEditContext(shown, instance, master);
        }).ConfigureAwait(false);
    }

    /// <summary>새 일정(ctx = null) 또는 수정</summary>
    public async Task SaveEventAsync(EventEditContext? ctx, EventDraft draft, EditScope scope, CancellationToken ct = default)
    {
        if (draft.Validate() is { } error) throw new ArgumentException(error);
        _engine.EnsureCanEdit();

        await Guard(async () =>
        {
            string? tz = await TimeZoneFor(draft, ct).ConfigureAwait(false);
            string? rrule = draft.Repeat.ToRRule(draft.Start, draft.IsAllDay);

            if (ctx is null)
            {
                await _api.InsertEventAsync(draft.CalendarId, EventJson.Build(draft, tz, rrule is null ? null : new[] { rrule }), ct).ConfigureAwait(false);
                CoreLog.Info($"일정 등록 (반복 {(rrule is null ? "없음" : "있음")})");
            }
            else if (!ctx.IsRecurring)
            {
                string calId = ctx.Shown.CalendarId;
                if (draft.CalendarId != calId)
                {
                    await _api.MoveEventAsync(calId, ctx.Instance.Id, draft.CalendarId, ct).ConfigureAwait(false);
                    calId = draft.CalendarId;
                }
                await _api.PatchEventAsync(calId, ctx.Instance.Id,
                    EventJson.Build(draft, tz, RepeatRule.Merge(ctx.Instance.Recurrence, rrule)), ct).ConfigureAwait(false);
                CoreLog.Info("일정 수정 (단일)");
            }
            else if (scope == EditScope.This)
            {
                await _api.PatchEventAsync(ctx.Shown.CalendarId, ctx.Instance.Id, EventJson.Build(draft, tz, null), ct).ConfigureAwait(false);
                CoreLog.Info("일정 수정 (이 회차만)");
            }
            else if (scope == EditScope.All || ctx.IsFirstOccurrence)
            {
                await SaveAllAsync(ctx, draft, tz, rrule, ct).ConfigureAwait(false);
                CoreLog.Info("일정 수정 (모든 회차)");
            }
            else
            {
                await SaveFollowingAsync(ctx, draft, tz, rrule, ct).ConfigureAwait(false);
                CoreLog.Info("일정 수정 (이 회차 및 이후)");
            }
            return 0;
        }).ConfigureAwait(false);

        await RefreshAfterEventChange(ctx, draft, ct).ConfigureAwait(false);
    }

    /// <summary>모든 회차: 이 회차에서 옮긴 날짜·시각만큼 원본도 옮김 (시간 일정→종일 전환 포함)</summary>
    private async Task SaveAllAsync(EventEditContext ctx, EventDraft draft, string? tz, string? rrule, CancellationToken ct)
    {
        var master = ctx.Master!;
        DateTime occ = ctx.OccurrenceStart;
        DateTime newStartDate = master.Draft.Start.Date + (draft.Start.Date - occ.Date);
        DateTime newStart = draft.IsAllDay ? newStartDate : newStartDate + draft.Start.TimeOfDay;
        var shifted = draft with { Start = newStart, End = newStart + (draft.End - draft.Start) };
        string? masterRule = draft.Repeat.ToRRule(shifted.Start, shifted.IsAllDay) ?? rrule;
        await _api.PatchEventAsync(ctx.Shown.CalendarId, master.Id,
            EventJson.Build(shifted, tz, RepeatRule.Merge(master.Recurrence, masterRule)), ct).ConfigureAwait(false);
    }

    private async Task SaveFollowingAsync(EventEditContext ctx, EventDraft draft, string? tz, string? rrule, CancellationToken ct)
    {
        var master = ctx.Master!;
        string calId = ctx.Shown.CalendarId;
        var original = master.Recurrence;
        var ended = RepeatRule.EndBefore(original, ctx.OccurrenceStart, master.Draft.IsAllDay);

        await _api.PatchEventAsync(calId, master.Id, EventJson.RecurrenceOnly(ended), ct).ConfigureAwait(false);
        try
        {
            await _api.InsertEventAsync(draft.CalendarId, EventJson.Build(draft, tz, rrule is null ? null : new[] { rrule }), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            CoreLog.Warn($"이후 일정 새로 만들기 실패 → 원본 반복 되돌림 ({ex.GetType().Name})");
            try
            {
                await _api.PatchEventAsync(calId, master.Id, EventJson.RecurrenceOnly(original), CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception rollback)
            {
                CoreLog.Error("원본 반복 되돌리기 실패", rollback);
            }
            throw;
        }
    }

    public async Task DeleteEventAsync(EventEditContext ctx, EditScope scope, CancellationToken ct = default)
    {
        _engine.EnsureCanEdit();
        string calId = ctx.Shown.CalendarId;
        await Guard(async () =>
        {
            if (!ctx.IsRecurring || scope == EditScope.This)
                await _api.DeleteEventAsync(calId, ctx.Instance.Id, ct).ConfigureAwait(false);
            else if (scope == EditScope.All || ctx.IsFirstOccurrence)
                await _api.DeleteEventAsync(calId, ctx.Master!.Id, ct).ConfigureAwait(false);
            else
                await _api.PatchEventAsync(calId, ctx.Master!.Id,
                    EventJson.RecurrenceOnly(RepeatRule.EndBefore(ctx.Master.Recurrence, ctx.OccurrenceStart, ctx.Master.Draft.IsAllDay)), ct).ConfigureAwait(false);
            CoreLog.Info($"일정 삭제 ({(ctx.IsRecurring ? scope.ToString() : "단일")})");
            return 0;
        }).ConfigureAwait(false);
        await RefreshAfterEventChange(ctx, null, ct).ConfigureAwait(false);
    }

    /// <summary>반복이 걸린 변경은 메모리에 있는 달 전부, 아니면 일정이 걸친 달만 다시 받음</summary>
    private Task RefreshAfterEventChange(EventEditContext? ctx, EventDraft? draft, CancellationToken ct)
    {
        bool recurring = ctx?.IsRecurring == true || (draft is not null && draft.Repeat.Frequency != RepeatFrequency.None);
        var months = new HashSet<YearMonth>();
        if (recurring) months.UnionWith(_engine.LoadedMonths);
        if (ctx is not null) AddSpan(months, ctx.Shown.Start, ctx.Shown.End);
        if (draft is not null) AddSpan(months, draft.Start, draft.End);
        return _engine.RefreshMonthsAsync(months.ToList(), ct);
    }

    private static void AddSpan(HashSet<YearMonth> months, DateTime start, DateTime end)
    {
        var m = YearMonth.From(DateOnly.FromDateTime(start));
        var last = YearMonth.From(DateOnly.FromDateTime(end > start ? end.AddTicks(-1) : start));
        for (int i = 0; m <= last && i < 36; m = m.AddMonths(1), i++) months.Add(m);
    }

    /// <summary>시간 일정의 시간대: PC 시간대(IANA) → 없으면 캘린더 시간대. 반복 일정은 시간대가 꼭 필요</summary>
    private async Task<string?> TimeZoneFor(EventDraft draft, CancellationToken ct)
    {
        if (draft.IsAllDay) return null;
        if (_localTimeZone is not null) return _localTimeZone;
        try { return await _api.GetCalendarTimeZoneAsync(draft.CalendarId, ct).ConfigureAwait(false); }
        catch (GoogleApiException) { return null; }
    }

    // ------------------------------------------------------------------ 할 일

    public async Task<TaskItem> SaveTaskAsync(TaskItem? original, TaskDraft draft, CancellationToken ct = default)
    {
        if (draft.Validate() is { } error) throw new ArgumentException(error);
        _engine.EnsureCanEdit();
        var saved = await Guard(() => original is null
            ? _api.InsertTaskAsync(draft, ct)
            : _api.UpdateTaskAsync(original, draft, ct)).ConfigureAwait(false);
        _engine.ApplyTask(saved, original is not null && (original.ListId != saved.ListId || original.Id != saved.Id) ? original : null);
        CoreLog.Info(original is null ? "할 일 등록" : "할 일 수정");
        return saved;
    }

    public async Task DeleteTaskAsync(TaskItem task, CancellationToken ct = default)
    {
        _engine.EnsureCanEdit();
        await Guard(async () => { await _api.DeleteTaskAsync(task, ct).ConfigureAwait(false); return 0; }).ConfigureAwait(false);
        _engine.ApplyTask(null, task);
        CoreLog.Info("할 일 삭제");
    }

    /// <summary>연결 실패면 오프라인 표시로 바꾸고 예외는 그대로</summary>
    private async Task<T> Guard<T>(Func<Task<T>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (OfflineException)
        {
            _engine.MarkOffline();
            throw;
        }
    }
}
