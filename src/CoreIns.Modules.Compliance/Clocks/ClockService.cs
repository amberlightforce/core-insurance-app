using System.Text.Json;
using CoreIns.Modules.Compliance.Contracts;
using CoreIns.Modules.Compliance.Contracts.Api;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Json;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;

namespace CoreIns.Modules.Compliance.Clocks;

/// <summary>
/// The in-process contract <see cref="IComplianceClockService"/> (D-ARC-16) other modules call to start, stop and read
/// clocks. Each command runs the same pipeline as the REST facade; a caller's <c>IdempotencyKey</c> makes it replay-safe and
/// the clock itself is idempotent on (definition, subject, key).
/// </summary>
internal sealed class ComplianceClockService(
    RequestContext context,
    ILegalEntityDirectory legalEntities,
    ICommandHandler<StartClock, ClockStartResponse> start,
    ICommandHandler<PauseClock, ClockPauseResponse> pause,
    ICommandHandler<ResumeClock, ClockResumeResponse> resume,
    ICommandHandler<StopClock, ClockStopResponse> stop,
    ICommandHandler<CancelClock, ClockCancelResponse> cancel,
    ICommandHandler<ExtendClock, ClockExtendResponse> extend,
    ClockReader reader,
    IClock engineClock) : IComplianceClockService
{
    public Task<ClockStartResponse> StartAsync(ClockStartRequest request, CommandOptions options, CancellationToken cancellationToken = default) =>
        RunAsync(options, () => start.HandleAsync(new StartClock(request), cancellationToken));

    public Task<ClockPauseResponse> PauseAsync(ClockPauseRequest request, CommandOptions options, CancellationToken cancellationToken = default) =>
        RunAsync(options, () => pause.HandleAsync(new PauseClock(request), cancellationToken));

    public Task<ClockResumeResponse> ResumeAsync(ClockResumeRequest request, CommandOptions options, CancellationToken cancellationToken = default) =>
        RunAsync(options, () => resume.HandleAsync(new ResumeClock(request), cancellationToken));

    public Task<ClockStopResponse> StopAsync(ClockStopRequest request, CommandOptions options, CancellationToken cancellationToken = default) =>
        RunAsync(options, () => stop.HandleAsync(new StopClock(request), cancellationToken));

    public Task<ClockCancelResponse> CancelAsync(ClockCancelRequest request, CommandOptions options, CancellationToken cancellationToken = default) =>
        RunAsync(options, () => cancel.HandleAsync(new CancelClock(request), cancellationToken));

    public Task<ClockExtendResponse> ExtendAsync(ClockExtendRequest request, CommandOptions options, CancellationToken cancellationToken = default) =>
        RunAsync(options, () => extend.HandleAsync(new ExtendClock(request), cancellationToken));

    /// <summary>
    /// <c>cmp.Clock.import</c> (CMP-009): re-creates each running clock from its original start so the deadline equals the legacy one.
    /// <c>legacyRecords</c> is an array of <c>{ clockCode, subjectRef: { module, type, id }, key?, startedAt, variant? }</c>. Idempotent on
    /// (definition, subject, key): a repeat returns the clock that exists. A deadline already in the past is kept; the sweeper breaches it.
    /// <c>handOverDates</c> maps a clock's <c>key</c> (or, without one, its subject id) to the date the legacy system handed the clock over; it is the start of a
    /// record that has no <c>startedAt</c>. (Bureau hand-over dates are recorded by <c>cmp.Bureau.handover</c>.)
    /// </summary>
    public async Task<JsonElement> ImportAsync(ClockImportRequest request, CommandOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(options);
        var records = request.LegacyRecords is { ValueKind: JsonValueKind.Array } array
            ? array.Deserialize<List<LegacyClockRecord>>(SharedKernelJson.Options)
            : null;
        if (records is not { Count: > 0 })
        {
            throw new DomainException(DomainError.Of(ModuleCode.CMP, "VALIDATION", "legacyRecords must be a non-empty array of clocks."));
        }

        var imported = new List<object>(records.Count);
        foreach (var record in records)
        {
            var startedAt = record.StartedAt ?? HandOverDate(request.HandOverDates, record);
            if (string.IsNullOrWhiteSpace(record.ClockCode) || record.SubjectRef is null || startedAt is null)
            {
                throw new DomainException(DomainError.Of(ModuleCode.CMP, "VALIDATION", "Every legacy clock needs clockCode, subjectRef and startedAt (or a handOverDates entry)."));
            }

            if (startedAt.Value > engineClock.Now)
            {
                throw new DomainException(DomainError.Of(ModuleCode.CMP, "VALIDATION", "A running legacy clock cannot start in the future."));
            }

            var started = await StartAsync(
                new ClockStartRequest
                {
                    ClockCode = ClockCode.Parse(record.ClockCode), SubjectRef = record.SubjectRef, Key = record.Key, Variant = record.Variant,
                    StartTime = startedAt, Reason = "Imported from legacy",
                },
                options.DryRun ? CommandOptions.New() with { DryRun = true } : CommandOptions.New(), cancellationToken).ConfigureAwait(false);
            imported.Add(new { instanceId = started.InstanceId, status = started.Status.ToString().ToUpperInvariant(), deadline = started.Deadline.ToString() });
        }

        return JsonSerializer.SerializeToElement(new { instances = imported }, SharedKernelJson.Options);
    }

    private static Instant? HandOverDate(JsonElement? map, LegacyClockRecord record)
    {
        if (map is not { ValueKind: JsonValueKind.Object } dates)
        {
            return null;
        }

        var name = !string.IsNullOrWhiteSpace(record.Key) ? record.Key : record.SubjectRef?.Id;
        return name is not null && dates.TryGetProperty(name, out var value) ? MigrationImport.ImportDates.Read(value) : null;
    }

    public async Task<ClockGetResponse> GetAsync(
        string id, string? subject = null, string? code = null, string? status = null, string? deadlineRange = null, CancellationToken cancellationToken = default)
    {
        var legalEntity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        if (Guid.TryParse(id, out var guid))
        {
            var one = await reader.GetByIdAsync(legalEntity, guid, cancellationToken).ConfigureAwait(false);
            return one is null ? throw NotFound() : new ClockGetResponse { Instances = [one] };
        }

        var parsed = ClockReader.ParseSubject(subject) ?? throw NotFound();
        var page = await reader.QueryAsync(legalEntity, null, ClockReader.MaxPage, null, parsed, code, status, deadlineRange, cancellationToken).ConfigureAwait(false);
        return page.Items.Count == 0 ? throw NotFound() : new ClockGetResponse { Instances = [.. page.Items] };
    }

    public async Task<ClockQueryPage> QueryAsync(
        string? cursor = null, int? limit = null, Guid? id = null, string? subject = null, string? code = null, string? status = null, string? deadlineRange = null,
        CancellationToken cancellationToken = default)
    {
        var legalEntity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var page = await reader.QueryAsync(legalEntity, cursor, limit, id, ClockReader.ParseSubject(subject), code, status, deadlineRange, cancellationToken).ConfigureAwait(false);
        return new ClockQueryPage { Items = [.. page.Items.Select(ClockReader.ToItem)], NextCursor = page.NextCursor, Limit = page.Limit };
    }

    private async Task<T> RunAsync<T>(CommandOptions options, Func<Task<Result<T>>> run)
    {
        ArgumentNullException.ThrowIfNull(options);
        using (context.Use(options.IdempotencyKey, options.DryRun))
        {
            var result = await run().ConfigureAwait(false);
            return result.IsSuccess ? result.Value : throw new DomainException(result.Error!);
        }
    }

    private static DomainException NotFound() => new(DomainError.Of(ModuleCode.CMP, "NOT-FOUND", "The clock does not exist in your legal entity."));
}

/// <summary>The in-process contract <see cref="IComplianceClockDefService"/>: the seeded definitions plus the approved proposals.</summary>
internal sealed class ComplianceClockDefService(ClockEngine engine, RequestContext context, ILegalEntityDirectory legalEntities) : IComplianceClockDefService
{
    public async Task<ClockDefListPage> ListAsync(string? cursor = null, int? limit = null, CancellationToken cancellationToken = default) =>
        new() { Items = [.. (await engine.AllDefinitionsAsync(ClockLookup.LegalEntity(context, legalEntities), cancellationToken).ConfigureAwait(false)).Select(ClockReader.ToItem)], NextCursor = null, Limit = limit };
}

/// <summary>One legacy running clock of <c>cmp.Clock.import</c>.</summary>
internal sealed record LegacyClockRecord(string ClockCode, ObjectRef? SubjectRef, string? Key, Instant? StartedAt, string? Variant);
