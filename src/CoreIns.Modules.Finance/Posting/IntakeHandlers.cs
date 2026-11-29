using System.Text.Json;
using System.Text.Json.Serialization;
using CoreIns.Modules.Finance.Domain;
using CoreIns.Modules.Finance.Persistence;
using CoreIns.Modules.Product.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Events;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Finance.Posting;

/// <summary>BIL BillingEntryPosted: FIN's posting source (REQ-FIN-036, D-SLC-12).</summary>
internal sealed class BillingEntryPostedHandler(Intake intake) : IEventHandler<JsonElement>
{
    public async Task HandleAsync(EventEnvelope envelope, JsonElement payload, CancellationToken cancellationToken)
    {
        var row = await intake.ReceiveAsync(envelope, cancellationToken).ConfigureAwait(false);
        if (row is { Status: BusinessEventStatus.Received })
        {
            await intake.PostAsync(row, cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>
/// CLM ReserveChanged, PaymentIssued, RecoveryRecorded and PaymentVoided and RI RecoveryCalculated: FIN's posting sources for claims
/// and recoverables (PRD-09 events table, REQ-FIN-037, -159, -160, -164, D-SL2-08, D-SL4-10).
/// Idempotent on the source event id; each fact posts on its own, so PaymentIssued and BIL's DISBURSEMENT_RELEASED
/// net GL-2510 to zero per payment in either arrival order (D-ARC-26).
/// </summary>
internal sealed class ClaimFactHandler(Intake intake) : IEventHandler<JsonElement>
{
    public async Task HandleAsync(EventEnvelope envelope, JsonElement payload, CancellationToken cancellationToken)
    {
        var row = await intake.ReceiveAsync(envelope, cancellationToken).ConfigureAwait(false);
        if (row is { Status: BusinessEventStatus.Received })
        {
            await intake.PostAsync(row, cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>
/// Context-only events (POL ChargeDeltaEmitted; BIL InvoiceIssued, PaymentReceived, CashAllocated, Disbursement*; CLM
/// ClaimReported, ExposureCreated, TransactionSetApproved, ClaimClosed): recorded, never journalised.
/// </summary>
internal sealed class ContextEventHandler(Intake intake) : IEventHandler<JsonElement>
{
    public async Task HandleAsync(EventEnvelope envelope, JsonElement payload, CancellationToken cancellationToken)
    {
        var row = await intake.ReceiveAsync(envelope, cancellationToken).ConfigureAwait(false);
        if (row is { Status: BusinessEventStatus.Received })
        {
            // The catalogue says POSTING but FIN has no posting mapping for this event: an intake exception, not a journal.
            await intake.PostAsync(row, cancellationToken).ConfigureAwait(false);
        }

        // A correction can overtake its delta: entries of this policy suspended as PERIOD_LOCKED are re-recognised now (BO-FIN-03).
        if (row is { PolicyId: { } policyId } && row.RegistryName == OosCorrections.ChargeDeltaEmitted)
        {
            await intake.RetryPeriodLockedAsync(policyId, cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>
/// FIN's view of POL PolicyBound: only the fields FIN reads (a tolerant reader; the SL-POL contract change makes
/// producerOfRecord and accountId optional, which the generated v1.0 record still requires).
/// </summary>
internal sealed record PolicyBoundContext
{
    [JsonPropertyName("policyId")]
    public Guid PolicyId { get; init; }

    [JsonPropertyName("policyNumber")]
    public string PolicyNumber { get; init; } = string.Empty;

    [JsonPropertyName("termId")]
    public Guid TermId { get; init; }

    [JsonPropertyName("transactionId")]
    public Guid TransactionId { get; init; }

    [JsonPropertyName("productCode")]
    public string ProductCode { get; init; } = string.Empty;

    [JsonPropertyName("productVersion")]
    public string ProductVersion { get; init; } = string.Empty;

    [JsonPropertyName("artefactHash")]
    public string ArtefactHash { get; init; } = string.Empty;

    /// <summary>The term window of the event; its Athens calendar dates become the term dates the earning engine uses.</summary>
    [JsonPropertyName("effectivePeriod")]
    public CoreIns.SharedKernel.InstantRange? EffectivePeriod { get; init; }

    /// <summary>Term dates given directly (RenewalBound derives them from the predecessor); not part of the event.</summary>
    [JsonIgnore]
    public CoreIns.SharedKernel.BusinessDate? TermStart { get; init; }

    [JsonIgnore]
    public CoreIns.SharedKernel.BusinessDate? TermEnd { get; init; }
}

/// <summary>
/// POL PolicyBound (CONTEXT): keeps the policy business key, product and artefact per term, loads the artefact's charge
/// types (GL keys, immutable per hash) from PFC once, then releases the BIL entries waiting for this policy (REQ-FIN-040).
/// </summary>
internal sealed class PolicyBoundHandler(
    Intake intake, FinanceDbContext db, ReferenceData reference, IProductChargeTypeService chargeTypes, IClock clock, Microsoft.Extensions.Options.IOptions<FinanceOptions> options,
    CoreIns.Modules.Finance.Services.Ifrs17Assigner ifrs17) : IEventHandler<PolicyBoundContext>
{
    public async Task HandleAsync(EventEnvelope envelope, PolicyBoundContext payload, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(payload);
        var row = await intake.ReceiveAsync(envelope, cancellationToken).ConfigureAwait(false);
        if (row is not { Status: BusinessEventStatus.NoPosting, LegalEntityId: { } legalEntity })
        {
            return;
        }

        var term = Intake.Dependency(payload.TermId, null);
        var policy = Intake.Dependency(null, payload.PolicyId);
        await reference.LockAsync(term, cancellationToken).ConfigureAwait(false);
        await reference.LockAsync(policy, cancellationToken).ConfigureAwait(false);

        var hash = payload.ArtefactHash.ToLowerInvariant();
        var loaded = await LoadChargeTypesAsync(hash, cancellationToken).ConfigureAwait(false);
        var existing = await db.PolicyContexts.SingleOrDefaultAsync(p => p.PolicyTermId == payload.TermId, cancellationToken).ConfigureAwait(false);
        var termStart = payload.TermStart ?? payload.EffectivePeriod?.Start.ToBusinessDate(options.Value.Zone);
        var termEnd = payload.TermEnd ?? (payload.EffectivePeriod?.End is { } end ? end.ToBusinessDate(options.Value.Zone) : null);
        if (existing is null)
        {
            db.PolicyContexts.Add(new PolicyContextRow
            {
                PolicyTermId = payload.TermId,
                LegalEntityId = legalEntity,
                PolicyId = payload.PolicyId,
                PolicyNumber = payload.PolicyNumber,
                TransactionId = payload.TransactionId,
                ProductCode = payload.ProductCode,
                ProductVersion = payload.ProductVersion,
                ArtefactHash = hash,
                ChargeTypesLoaded = loaded,
                TermStart = termStart,
                TermEnd = termEnd,
                SourceEventId = envelope.EventId.Value,
                AggregateSequence = envelope.AggregateSequence,
                RecordedAt = clock.Now,
                RecordVersion = 1,
            });
        }
        else if (existing.AggregateSequence < envelope.AggregateSequence)
        {
            // D-ARC-26: only a newer event of the policy aggregate replaces the context.
            existing.PolicyNumber = payload.PolicyNumber;
            existing.TransactionId = payload.TransactionId;
            existing.ProductCode = payload.ProductCode;
            existing.ProductVersion = payload.ProductVersion;
            existing.ArtefactHash = hash;
            existing.ChargeTypesLoaded = loaded;
            existing.TermStart = termStart ?? existing.TermStart;
            existing.TermEnd = termEnd ?? existing.TermEnd;
            existing.SourceEventId = envelope.EventId.Value;
            existing.AggregateSequence = envelope.AggregateSequence;
            existing.RecordedAt = clock.Now;
            existing.RecordVersion++;
        }
        else if (existing.TermStart is null && termStart is not null)
        {
            existing.TermStart = termStart;
            existing.TermEnd = termEnd;
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        // BO-FIN-14a: the IFRS 17 group is assigned once, as soon as the term has dates (R-52: FIN is the system of record; bind never waits for it).
        var context = existing ?? await db.PolicyContexts.AsNoTracking().SingleAsync(p => p.PolicyTermId == payload.TermId, cancellationToken).ConfigureAwait(false);
        if (context.TermStart is { } contextStart && context.TermEnd is { } contextEnd)
        {
            await ifrs17.AssignTermAsync(legalEntity, row.LegalEntityCode, payload.TermId, context.ProductCode, contextStart.Value, contextEnd.Value, cancellationToken).ConfigureAwait(false);
        }

        await intake.ReleaseAsync([term, policy], cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Loads the charge-type view of an artefact from PFC (pfc.ChargeType.list by hash) unless already present. Returns
    /// false when PFC does not know the artefact: lines that need a GL key then become intake exceptions (NO_CHARGE_TYPE).
    /// </summary>
    private async Task<bool> LoadChargeTypesAsync(string hash, CancellationToken cancellationToken)
    {
        if (await db.ChargeTypes.AnyAsync(c => c.ArtefactHash == hash, cancellationToken).ConfigureAwait(false))
        {
            return true;
        }

        if (!Sha256Hash.TryParse(hash, out var artefact))
        {
            return false;
        }

        var now = clock.Now;
        string? cursor = null;
        try
        {
            do
            {
                var page = await chargeTypes.ListAsync(cursor, 200, artefact, null, cancellationToken).ConfigureAwait(false);
                foreach (var item in page.Items)
                {
                    db.ChargeTypes.Add(new ChargeTypeViewRow
                    {
                        ArtefactHash = hash,
                        ChargeType = item.Code,
                        Category = JsonSerializer.Serialize(item.Category).Trim('"'),
                        GlKey = item.GlKey,
                        Coverage = item.Coverage,
                        LoadedAt = now,
                    });
                }

                cursor = page.NextCursor;
            }
            while (cursor is not null);
        }
        catch (DomainException)
        {
            return false;
        }

        return true;
    }
}
