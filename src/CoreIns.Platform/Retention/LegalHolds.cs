using CoreIns.Platform.Contracts;
using CoreIns.Platform.Contracts.Api;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Dsar;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Paging;
using CoreIns.SharedKernel.Results;
using Npgsql;

namespace CoreIns.Platform.Retention;

/// <summary>
/// Reads of legal holds and erasure runs. Hold checks run on their own connection (committed state only), so they work
/// from singleton participants and background code without a request.
/// </summary>
public sealed class HoldQueries(NpgsqlDataSource dataSource)
{
    internal async Task<IReadOnlyList<HoldRow>> ActiveForPartyAsync(Guid partyId, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await RetentionStore.ActiveHoldsAsync(connection, null, partyId, null, null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>True when an active legal hold covers the party.</summary>
    public async Task<bool> IsPartyHeldAsync(Guid partyId, CancellationToken cancellationToken = default) =>
        (await ActiveForPartyAsync(partyId, cancellationToken).ConfigureAwait(false)).Count > 0;

    internal async Task<Result<LegalHoldCheckResponse>> CheckAsync(LegalHoldCheckRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var hasObject = !string.IsNullOrWhiteSpace(request.ObjectType) && !string.IsNullOrWhiteSpace(request.ObjectId);
        if ((request.PartyId is not null) == hasObject)
        {
            return RetentionErrors.Invalid("Give either partyId, or objectType with objectId.");
        }

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await RetentionStore.ActiveHoldsAsync(
            connection, null, request.PartyId?.Value, hasObject ? request.ObjectType!.Trim() : null, hasObject ? request.ObjectId!.Trim() : null, cancellationToken).ConfigureAwait(false);
        return new LegalHoldCheckResponse { Held = rows.Count > 0, Holds = [.. rows.Select(h => h.ToView())] };
    }
}

/// <summary>In-process <c>plt.LegalHold.check</c> for other modules.</summary>
internal sealed class PlatformLegalHoldService(HoldQueries queries) : IPlatformLegalHoldService
{
    public async Task<LegalHoldCheckResponse> CheckAsync(LegalHoldCheckRequest request, CancellationToken cancellationToken = default)
    {
        var result = await queries.CheckAsync(request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? result.Value : throw new DomainException(result.Error);
    }
}

/// <summary>The erasure runs list (<c>plt.Retention.runs</c>).</summary>
internal sealed class RetentionQueries(NpgsqlDataSource dataSource, CoreIns.Platform.Context.RequestContext context)
{
    public async Task<Result<RetentionRunsPage>> RunsAsync(string? status, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        if (!KeysetPaging.TryTake(limit, KeysetPaging.DefaultPageSize, out var take)
            || !KeysetPaging.TryDecode(cursor, 2, out var parts)
            || (parts is not null && (!KeysetPaging.TryLong(parts[0], out _) || !Guid.TryParse(parts[1], out _)))
            || (status is not null && status is not ("Completed" or "Held" or "DryRun")))
        {
            return RetentionErrors.Invalid("cursor is malformed, limit is outside 1..200 or status is unknown.");
        }

        (long, Guid)? after = parts is null ? null : (long.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture), Guid.Parse(parts[1]));
        var rows = await RetentionStore.RunsAsync(dataSource, RetentionSupport.LegalEntityOf(context), status, after, take + 1, cancellationToken).ConfigureAwait(false);
        var (page, next) = KeysetPaging.Slice(rows, take, r => KeysetPaging.Encode(KeysetPaging.Part(r.StartedAt.ToUtcDateTime().Ticks), KeysetPaging.Part(r.RunId)));
        return new RetentionRunsPage { Items = [.. page.Select(r => r.ToView())], NextCursor = next, Limit = take };
    }
}

/// <summary>
/// Wraps a module's DSAR participant so that no erasure runs on data under a legal hold (<c>plt.LegalHold.check</c> before every
/// <see cref="IDsarParticipant.EraseAsync"/>). A held party is restricted instead of erased: the module keeps its records and the
/// outcome says so. Export and restrict pass through. This is how every module participant honours holds without each module
/// calling the platform itself.
/// </summary>
public sealed class HoldAwareDsarParticipant(IDsarParticipant inner, HoldQueries holds) : IDsarParticipant
{
    private const string Basis = "Legal hold (plt.LegalHold)";

    /// <summary>The wrapped module participant (for module-specific read-only operations such as dry runs).</summary>
    public IDsarParticipant Inner => inner;

    /// <inheritdoc />
    public string Module => inner.Module;

    /// <inheritdoc />
    public Task<DsarModuleResult> ExportAsync(SubjectRef subject, DsarContext context, CancellationToken ct = default) => inner.ExportAsync(subject, context, ct);

    /// <inheritdoc />
    public Task<DsarModuleResult> RestrictAsync(SubjectRef subject, string reason, string legalBasis, DateOnly? retentionEnd, CancellationToken ct = default) =>
        inner.RestrictAsync(subject, reason, legalBasis, retentionEnd, ct);

    /// <inheritdoc />
    public async Task<DsarModuleResult> EraseAsync(SubjectRef subject, DsarContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(subject);
        if (!await holds.IsPartyHeldAsync(subject.PartyId.Value, ct).ConfigureAwait(false))
        {
            return await inner.EraseAsync(subject, context, ct).ConfigureAwait(false);
        }

        var restricted = await inner.RestrictAsync(subject, "Legal hold", Basis, null, ct).ConfigureAwait(false);
        return restricted with
        {
            Outcomes = [.. restricted.Outcomes.Select(o => o.Kind == DsarOutcomeKind.Restricted ? o with { Detail = DsarRetentionPolicy.NotErasedDetail(Basis) } : o)],
        };
    }
}
