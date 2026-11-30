using System.Globalization;
using System.Text;
using CoreIns.Modules.Billing.Contracts;
using CoreIns.Modules.Billing.Contracts.Events;
using CoreIns.Modules.Migration.Contracts;
using CoreIns.Modules.Migration.Contracts.Api;
using CoreIns.Modules.Migration.Domain;
using CoreIns.Modules.Migration.Persistence;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Events;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CoreIns.Modules.Migration.Services.Coexistence;

/// <summary>Lifecycle of a misdirected payment (BO-MIG-13).</summary>
internal static class MisdirectedStatus
{
    public const string Held = "HELD";
    public const string HandedOff = "HANDED_OFF";
    public const string Acknowledged = "ACKNOWLEDGED";
}

/// <summary><c>mig.misdirected_payment</c>: a core receipt for a policy whose routing master is legacy or transitioning, queued for the legacy hand-off.</summary>
internal sealed class MisdirectedPaymentRow
{
    public Guid RerouteId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    /// <summary>The BIL receipt: the cash stays in BIL suspense, this is the link back.</summary>
    public Guid ReceiptId { get; set; }

    public string ReceiptNumber { get; set; } = string.Empty;

    public Guid BillingAccountId { get; set; }

    public string PolicyKey { get; set; } = string.Empty;

    public string MasterState { get; set; } = string.Empty;

    public Guid? RouteId { get; set; }

    public decimal Amount { get; set; }

    public string Currency { get; set; } = string.Empty;

    public BusinessDate ValueDate { get; set; }

    public string Status { get; set; } = MisdirectedStatus.Held;

    public string? HandoffId { get; set; }

    public string? HandoffNote { get; set; }

    public string? LegacyReference { get; set; }

    public Instant DetectedAt { get; set; }

    public Instant? HandedOffAt { get; set; }

    public Instant? AcknowledgedAt { get; set; }

    public string? AcknowledgedBy { get; set; }

    public Guid SourceEventId { get; set; }

    public int RecordVersion { get; set; }
}

internal static class MisdirectedPaymentModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<MisdirectedPaymentRow>(e =>
        {
            e.ToTable("misdirected_payment", t => t.HasCheckConstraint("ck_misdirected_payment_status", "status IN ('HELD','HANDED_OFF','ACKNOWLEDGED')"));
            e.HasKey(r => r.RerouteId).HasName("pk_misdirected_payment");
            e.Property(r => r.RerouteId).HasColumnName("reroute_id");
            e.Property(r => r.LegalEntityId).HasColumnName("legal_entity_id");
            e.Property(r => r.ReceiptId).HasColumnName("receipt_id");
            e.Property(r => r.ReceiptNumber).HasColumnName("receipt_number");
            e.Property(r => r.BillingAccountId).HasColumnName("billing_account_id");
            e.Property(r => r.PolicyKey).HasColumnName("policy_key");
            e.Property(r => r.MasterState).HasColumnName("master_state");
            e.Property(r => r.RouteId).HasColumnName("route_id");
            e.Property(r => r.Amount).HasColumnName("amount").HasColumnType("numeric(19,4)");
            e.Property(r => r.Currency).HasColumnName("currency");
            e.Property(r => r.ValueDate).HasColumnName("value_date");
            e.Property(r => r.Status).HasColumnName("status");
            e.Property(r => r.HandoffId).HasColumnName("handoff_id");
            e.Property(r => r.HandoffNote).HasColumnName("handoff_note");
            e.Property(r => r.LegacyReference).HasColumnName("legacy_reference");
            e.Property(r => r.DetectedAt).HasColumnName("detected_at").HasColumnType("timestamptz");
            e.Property(r => r.HandedOffAt).HasColumnName("handed_off_at").HasColumnType("timestamptz");
            e.Property(r => r.AcknowledgedAt).HasColumnName("acknowledged_at").HasColumnType("timestamptz");
            e.Property(r => r.AcknowledgedBy).HasColumnName("acknowledged_by");
            e.Property(r => r.SourceEventId).HasColumnName("source_event_id");
            e.Property(r => r.RecordVersion).HasColumnName("record_version").IsConcurrencyToken();
            e.HasIndex(r => new { r.LegalEntityId, r.ReceiptId }).IsUnique().HasDatabaseName("ux_misdirected_payment_receipt");
            e.HasIndex(r => new { r.LegalEntityId, r.Status, r.DetectedAt }).HasDatabaseName("ix_misdirected_payment_status");
        });
    }
}

internal sealed record HandoffBody(string? Note);

internal sealed record AcknowledgeBody(Guid? Id, string? LegacyReference);

internal sealed record MisdirectedPaymentView(
    Guid Id, Guid ReceiptId, string ReceiptNumber, Guid BillingAccountId, string PolicyKey, string MasterState, Guid? RouteId, string Amount, string Currency,
    string ValueDate, string Status, string? HandoffId, string? LegacyReference, DateTimeOffset DetectedAt, DateTimeOffset? HandedOffAt, DateTimeOffset? AcknowledgedAt);

internal sealed record MisdirectedPaymentListView(int Total, IReadOnlyList<MisdirectedPaymentView> Items);

internal sealed record HandoffView(string HandoffId, string FileName, string Format, int Count, string Content, IReadOnlyList<MisdirectedPaymentView> Items);

/// <summary>
/// Misdirected-payment rerouting (BO-MIG-13, REQ-MIG-157/158). A BIL <c>PaymentReceived</c> whose billing account carries a policy that routing says is
/// still legacy-mastered (or transitioning) is queued once per receipt. BIL keeps the cash in suspense; the queue row is the link to the receipt. The
/// outbound hand-off is a CSV file (no personal data) that moves held items to HANDED_OFF; legacy confirms with a reference and the item is ACKNOWLEDGED,
/// after which BIL releases the cash through its own suspense operations. A policy with no routing row is core-native and is never touched.
/// </summary>
internal sealed class PaymentRerouting(
    MigrationDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock, IBillingBillingAccountService accounts, IMigrationRoutingService routing)
{
    public const int MaxPage = 500;
    public const int MaxHandoff = 500;
    private static readonly string[] ObjectTypes = ["Policy"];

    private LegalEntityId LegalEntity => legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));

    private static DomainError Invalid(string detail) => DomainError.Of(ModuleCode.MIG, MigrationErrors.Validation, detail);

    /// <summary>Handles one <c>PaymentReceived</c>: queues it when it is for a legacy or transitioning policy. Idempotent per receipt.</summary>
    public async Task DetectAsync(EventEnvelope envelope, PaymentReceivedV1 payload, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(payload);
        if (!envelope.BusinessKeys.TryGetValue("billingAccountId", out var accountText) || !Guid.TryParse(accountText, out _))
        {
            return;
        }

        var legalEntity = legalEntities.Resolve(envelope.LegalEntity);
        var receiptId = payload.ReceiptId.Value;
        if (await db.MisdirectedPayments.AsNoTracking().AnyAsync(r => r.LegalEntityId == legalEntity && r.ReceiptId == receiptId, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        Billing.Contracts.Api.BillingAccountGetResponse account;
        try
        {
            account = await accounts.GetAsync(accountText, cancellationToken).ConfigureAwait(false);
        }
        catch (DomainException)
        {
            // The account is not visible to this legal entity: nothing to reroute.
            return;
        }

        (string Key, RoutingResolveResponse Route)? hit = null;
        foreach (var term in account.Account.Terms)
        {
            foreach (var key in new[] { term.PolicyNumber.Value, term.PolicyId.Value.ToString("D") }.Distinct(StringComparer.Ordinal))
            {
                foreach (var objectType in ObjectTypes)
                {
                    RoutingResolveResponse route;
                    try
                    {
                        route = await routing.ResolveAsync(new RoutingResolveRequest { ObjectType = objectType, Key = key, Date = payload.ValueDate }, null, cancellationToken).ConfigureAwait(false);
                    }
                    catch (DomainException)
                    {
                        continue;
                    }

                    // No routing row means a core-native policy; a CORE period means the core is the master.
                    if (route.RouteId is not null && route.MasterState != RoutingResolveResponse.MasterStateValue.CoreMaster)
                    {
                        hit = (key, route);
                        break;
                    }
                }

                if (hit is not null)
                {
                    break;
                }
            }

            if (hit is not null)
            {
                break;
            }
        }

        if (hit is not { } found)
        {
            return;
        }

        db.MisdirectedPayments.Add(new MisdirectedPaymentRow
        {
            RerouteId = Guid.CreateVersion7(), LegalEntityId = legalEntity, ReceiptId = receiptId, ReceiptNumber = payload.ReceiptNumber.Value,
            BillingAccountId = Guid.Parse(accountText), PolicyKey = found.Key, MasterState = found.Route.MasterState.ToString(), RouteId = found.Route.RouteId,
            Amount = payload.Amount.Amount, Currency = payload.Amount.Currency.Code, ValueDate = payload.ValueDate, Status = MisdirectedStatus.Held,
            DetectedAt = clock.Now, SourceEventId = envelope.EventId.Value, RecordVersion = 1,
        });
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Another delivery of the same receipt won the race: reported once.
            db.ChangeTracker.Clear();
        }
    }

    public async Task<Result<MisdirectedPaymentListView>> ListAsync(string? status, int? limit, int? offset, CancellationToken cancellationToken)
    {
        var state = status?.Trim().ToUpperInvariant();
        if (state is not null && state is not (MisdirectedStatus.Held or MisdirectedStatus.HandedOff or MisdirectedStatus.Acknowledged))
        {
            return Invalid("status is HELD, HANDED_OFF or ACKNOWLEDGED.");
        }

        if (limit is < 1 or > MaxPage || offset is < 0)
        {
            return Invalid($"limit is 1 to {MaxPage} and offset is not negative.");
        }

        var legalEntity = LegalEntity;
        var query = db.MisdirectedPayments.AsNoTracking().Where(r => r.LegalEntityId == legalEntity);
        if (state is not null)
        {
            query = query.Where(r => r.Status == state);
        }

        var total = await query.CountAsync(cancellationToken).ConfigureAwait(false);
        var rows = await query.OrderBy(r => r.DetectedAt).ThenBy(r => r.RerouteId).Skip(offset ?? 0).Take(limit ?? 100).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new MisdirectedPaymentListView(total, [.. rows.Select(ToView)]);
    }

    public async Task<Result<HandoffView>> HandoffAsync(HandoffBody body, CancellationToken cancellationToken)
    {
        var note = body.Note?.Trim();
        if (note is { Length: > 500 })
        {
            return Invalid("note is at most 500 characters.");
        }

        var legalEntity = LegalEntity;
        var held = await db.MisdirectedPayments.Where(r => r.LegalEntityId == legalEntity && r.Status == MisdirectedStatus.Held)
            .OrderBy(r => r.DetectedAt).ThenBy(r => r.RerouteId).Take(MaxHandoff).ToListAsync(cancellationToken).ConfigureAwait(false);
        var now = clock.Now;
        var handoffId = "HO-" + Guid.CreateVersion7().ToString("N")[..12].ToUpperInvariant();
        var csv = new StringBuilder("item_id,receipt_number,policy_key,amount,currency,value_date\r\n");
        foreach (var row in held)
        {
            row.Status = MisdirectedStatus.HandedOff;
            row.HandoffId = handoffId;
            row.HandoffNote = string.IsNullOrEmpty(note) ? null : note;
            row.HandedOffAt = now;
            row.RecordVersion++;
            csv.Append(row.RerouteId.ToString("D")).Append(',').Append(Csv(row.ReceiptNumber)).Append(',').Append(Csv(row.PolicyKey)).Append(',')
                .Append(FormatAmount(row.Amount)).Append(',').Append(Csv(row.Currency)).Append(',').Append(row.ValueDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append("\r\n");
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return MigrationErrors.State("Another hand-off took some of these items; try again.");
        }

        var fileName = $"misdirected-payments-{handoffId}.csv";
        return new HandoffView(handoffId, fileName, "CSV", held.Count, csv.ToString(), [.. held.Select(ToView)]);
    }

    public async Task<Result<MisdirectedPaymentView>> AcknowledgeAsync(AcknowledgeBody body, CancellationToken cancellationToken)
    {
        var reference = body.LegacyReference?.Trim() ?? string.Empty;
        if (body.Id is null || reference.Length is 0 or > 100)
        {
            return Invalid("Give the item id and a legacy reference of 1 to 100 characters.");
        }

        var legalEntity = LegalEntity;
        var row = await db.MisdirectedPayments.FirstOrDefaultAsync(r => r.LegalEntityId == legalEntity && r.RerouteId == body.Id, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return MigrationErrors.NotFound("The misdirected payment");
        }

        if (row.Status == MisdirectedStatus.Acknowledged)
        {
            return string.Equals(row.LegacyReference, reference, StringComparison.Ordinal)
                ? ToView(row)
                : MigrationErrors.State("The item is already acknowledged with a different legacy reference.");
        }

        if (row.Status != MisdirectedStatus.HandedOff)
        {
            return MigrationErrors.State("The item has not been handed off to legacy yet.");
        }

        row.Status = MisdirectedStatus.Acknowledged;
        row.LegacyReference = reference;
        row.AcknowledgedAt = clock.Now;
        row.AcknowledgedBy = context.Actor.ToString();
        row.RecordVersion++;
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return MigrationErrors.State("The item was changed by someone else; reload it.");
        }

        return ToView(row);
    }

    private static string FormatAmount(decimal amount) => amount.ToString("0.00##", CultureInfo.InvariantCulture);

    /// <summary>Quotes a CSV field and neutralises spreadsheet formulas.</summary>
    private static string Csv(string value)
    {
        var text = value.Length > 0 && value[0] is '=' or '+' or '-' or '@' ? "'" + value : value;
        return '"' + text.Replace("\"", "\"\"", StringComparison.Ordinal) + '"';
    }

    private static MisdirectedPaymentView ToView(MisdirectedPaymentRow r) => new(
        r.RerouteId, r.ReceiptId, r.ReceiptNumber, r.BillingAccountId, r.PolicyKey, r.MasterState, r.RouteId, FormatAmount(r.Amount), r.Currency,
        r.ValueDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), r.Status, r.HandoffId, r.LegacyReference, r.DetectedAt.ToDateTimeOffset(),
        r.HandedOffAt?.ToDateTimeOffset(), r.AcknowledgedAt?.ToDateTimeOffset());
}

/// <summary><c>bil.PaymentReceived</c> → misdirected-payment queue (BO-MIG-13).</summary>
internal sealed class PaymentReceivedRerouteHandler(PaymentRerouting rerouting) : IEventHandler<PaymentReceivedV1>
{
    public const string Name = "MIG.PaymentReceived.Reroute";

    public Task HandleAsync(EventEnvelope envelope, PaymentReceivedV1 payload, CancellationToken cancellationToken) => rerouting.DetectAsync(envelope, payload, cancellationToken);
}
