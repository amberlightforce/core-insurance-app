using CoreIns.Modules.Claims.Contracts.Api;
using CoreIns.Modules.Claims.Contracts.Events;
using CoreIns.Modules.Claims.Domain;
using CoreIns.Modules.Claims.Persistence;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Events;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Item = CoreIns.Modules.Claims.Contracts.Api.TransactionSetBuildRequest.TransactionItem;

namespace CoreIns.Modules.Claims.Commands.Vendors;

/// <summary>Errors, views and shared rules of vendor invoices (BO-CLM-10).</summary>
internal static class InvoiceSupport
{
    public const string ManagerRole = "Staff.ClaimsManager";
    public const string OverEstimate = "OVER_ESTIMATE";
    public const string NoEstimate = "NO_ESTIMATE";

    public static DomainError Duplicate() =>
        DomainError.Of(ModuleCode.CLM, "INVOICE-DUPLICATE", "The vendor already invoiced that invoice number.");

    public static DomainError State(string message) => ServiceSupport.State(message);

    public static VendorInvoiceView View(VendorInvoiceRow row) => new()
    {
        InvoiceId = new InvoiceId(row.InvoiceId),
        ServiceId = row.ServiceId,
        ClaimId = row.ClaimId,
        VendorPartyId = row.VendorPartyId,
        InvoiceNumber = row.InvoiceNumber,
        InvoiceDate = row.InvoiceDate,
        Amount = new Money(row.Amount, Currency.EUR),
        Status = Enum.Parse<VendorInvoiceView.StatusValue>(row.Status, true),
        ReferralReason = row.ReferralReason switch
        {
            OverEstimate => VendorInvoiceView.ReferralReasonValue.OverEstimate,
            NoEstimate => VendorInvoiceView.ReferralReasonValue.NoEstimate,
            _ => null,
        },
        RejectReason = row.RejectReason,
        SetId = row.SetId,
        SubmittedAt = row.SubmittedAt,
        DecidedAt = row.DecidedAt,
        RecordVersion = row.RecordVersion,
    };

    /// <summary>
    /// The cost line a vendor invoice is paid on. TODO(hardening): configure the mapping (tow has no category of its own in the illustrative list) and
    /// take the category from the service request.
    /// </summary>
    public static (string CostType, string CostCategory) CostLine(string serviceType) => serviceType switch
    {
        "ASSESSOR" => ("EXPENSE_ALLOCATED", "ASSESSOR_FEE"),
        _ => ("INDEMNITY", "VEHICLE_REPAIR"),
    };

    /// <summary>A key derived from the caller's key and the invoice, so the nested build and submit replay with the outer command.</summary>
    public static IdempotencyKey Derived(IdempotencyKey? key, Guid invoiceId, string operation)
    {
        var seed = key is { } k ? k.Value.ToString("D") : invoiceId.ToString("D");
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{seed}|clm.vendorinvoice|{invoiceId:D}|{operation}"));
        var bytes = hash.AsSpan(0, 16).ToArray();
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return IdempotencyKey.From(new Guid(bytes));
    }

    public static CommandAuditFacts Facts(VendorInvoiceView view, object? before, object after) => new()
    {
        ObjectRef = new ObjectRef(ModuleCode.CLM, "VendorInvoice", view.InvoiceId.Value.ToString("D")),
        BusinessKeys = BusinessKeys.Empty.With("claimId", view.ClaimId.Value.ToString()).With("invoiceId", view.InvoiceId.Value.ToString("D")).With("serviceId", view.ServiceId.ToString("D")),
        Changes = AuditDiff.Compute(before, after),
    };

    public static CommandAuditFacts FailedFacts(string kind, Guid id) => new()
    {
        ObjectRef = new ObjectRef(ModuleCode.CLM, kind, id.ToString("D")),
        BusinessKeys = BusinessKeys.Empty.With(kind == "ServiceRequest" ? "serviceId" : "invoiceId", id.ToString("D")),
    };
}

/// <summary><c>clm.VendorInvoice.submit</c>.</summary>
internal sealed record SubmitVendorInvoice(VendorInvoiceSubmitRequest Request) : ICommand<VendorInvoiceSubmitResponse>;

internal sealed class SubmitVendorInvoiceValidator : AbstractValidator<SubmitVendorInvoice>
{
    public SubmitVendorInvoiceValidator()
    {
        RuleFor(c => c.Request.InvoiceNumber).NotEmpty().MaximumLength(64);
        RuleFor(c => c.Request.Amount).Must(a => a.Currency == Currency.EUR).WithErrorCode("CURRENCY").WithMessage("Claim money is EUR only (D-SL2-06).");
        RuleFor(c => c.Request.Amount).Must(a => a.IsRoundedToMinorUnits).WithErrorCode("AMOUNT-ROUNDING").WithMessage("The amount must be rounded to minor units.");
        RuleFor(c => c.Request.Amount).Must(a => a.IsPositive).WithErrorCode("AMOUNT").WithMessage("An invoice amount is positive.");
    }
}

/// <summary>
/// Records an invoice of a service request's vendor (REQ-CLM-188..200). The service must be ACCEPTED or COMPLETED; the vendor may invoice a number once
/// (CLM-ERR-INVOICE-DUPLICATE). The amount is capped against the service estimate over all live invoices of the service: an invoice that takes the total
/// above the estimate, or one on a service with no estimate, is REFERRED for a claims manager; otherwise it is SUBMITTED.
/// TODO(hardening): a configurable tolerance over the estimate, an invoice date window, and the CHN partner facade (the vendor submits through CHN).
/// </summary>
internal sealed class SubmitVendorInvoiceHandler(ClaimsDbContext db, RequestContext context, IClock clock, ClaimProtection protection)
    : ICommandHandler<SubmitVendorInvoice, VendorInvoiceSubmitResponse>
{
    public async Task<Result<VendorInvoiceSubmitResponse>> HandleAsync(SubmitVendorInvoice command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var number = request.InvoiceNumber.Trim();
        var legalEntity = protection.Current(context);
        var service = await db.ServiceRequests.AsNoTracking().SingleOrDefaultAsync(s => s.LegalEntityId == legalEntity && s.ServiceId == request.ServiceId, cancellationToken).ConfigureAwait(false);
        if (service is null)
        {
            return ClaimSupport.NotFound("service request");
        }

        if (service.Status is not (ServiceRequestRow.Accepted or ServiceRequestRow.Completed))
        {
            return InvoiceSupport.State($"A service request that is {service.Status.ToLowerInvariant()} cannot be invoiced.");
        }

        if (await db.VendorInvoices.AnyAsync(i => i.LegalEntityId == legalEntity && i.VendorPartyId == service.VendorPartyId && i.InvoiceNumber == number, cancellationToken).ConfigureAwait(false))
        {
            return InvoiceSupport.Duplicate();
        }

        var invoiced = await db.VendorInvoices.AsNoTracking().Where(i => i.ServiceId == service.ServiceId && i.Status != VendorInvoiceRow.Rejected)
            .SumAsync(i => (decimal?)i.Amount, cancellationToken).ConfigureAwait(false) ?? 0m;
        string? referral = service.EstimateAmount is not { } estimate
            ? InvoiceSupport.NoEstimate
            : invoiced + request.Amount.Amount > estimate ? InvoiceSupport.OverEstimate : null;

        var now = clock.Now;
        var row = new VendorInvoiceRow
        {
            InvoiceId = Guid.CreateVersion7(), ServiceId = service.ServiceId, ClaimId = service.ClaimId, VendorPartyId = service.VendorPartyId, InvoiceNumber = number,
            InvoiceDate = request.InvoiceDate, Amount = request.Amount.Amount, Currency = "EUR", Status = referral is null ? VendorInvoiceRow.Submitted : VendorInvoiceRow.Referred,
            ReferralReason = referral, SubmittedAt = now, UpdatedAt = now, LegalEntityId = legalEntity, Jurisdiction = service.Jurisdiction, CreatedAt = now, CreatedBy = context.Actor.ToString(),
        };
        db.VendorInvoices.Add(row);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ex.InnerException?.Message.Contains("ux_vendor_invoice_number", StringComparison.Ordinal) == true)
        {
            return InvoiceSupport.Duplicate();
        }

        return new VendorInvoiceSubmitResponse { Invoice = InvoiceSupport.View(row) };
    }
}

internal sealed class SubmitVendorInvoiceAuditor : ICommandAuditor<SubmitVendorInvoice, VendorInvoiceSubmitResponse>
{
    public CommandAuditFacts Describe(SubmitVendorInvoice command, Result<VendorInvoiceSubmitResponse>? result) =>
        result is { IsSuccess: true } ok
            ? InvoiceSupport.Facts(ok.Value.Invoice, null, new { invoiceNumber = ok.Value.Invoice.InvoiceNumber, amount = ok.Value.Invoice.Amount.Amount, status = ok.Value.Invoice.Status.ToString().ToUpperInvariant(), referral = ok.Value.Invoice.ReferralReason?.ToString() })
            : InvoiceSupport.FailedFacts("ServiceRequest", command.Request.ServiceId);
}

/// <summary><c>clm.VendorInvoice.decide</c>.</summary>
internal sealed record DecideVendorInvoice(VendorInvoiceDecideRequest Request) : ICommand<VendorInvoiceDecideResponse>;

internal sealed class DecideVendorInvoiceValidator : AbstractValidator<DecideVendorInvoice>
{
    public DecideVendorInvoiceValidator()
    {
        RuleFor(c => c.Request.ExpectedRecordVersion).GreaterThanOrEqualTo(1);
        RuleFor(c => c.Request.Decision).IsInEnum();
        RuleFor(c => c.Request.ReasonCode).NotEmpty().Matches("^[A-Z][A-Z0-9_]{0,63}$").WithErrorCode("CODE")
            .When(c => c.Request.Decision == VendorInvoiceDecideRequest.DecisionValue.Reject);
    }
}

/// <summary>
/// Decides a SUBMITTED or REFERRED invoice. Reject records the reason. Approve (a REFERRED invoice needs a claims manager, CLM-ERR-AUTHORITY) pays the
/// invoice once: the vendor's verified payee account is mirrored onto the claim, a payment transaction set is built through
/// <see cref="BuildTransactionSet"/> and submitted, so the claim authority limits, four-eyes approval and the BIL disbursement path apply unchanged.
/// A decided invoice no longer changes (CLM-ERR-SERVICE-STATE). Publishes <c>VendorInvoiceApproved</c>.
/// TODO(hardening): partial or final payment type per invoice, payment of an invoice on a closed claim, and an approval limit by invoice amount.
/// </summary>
internal sealed class DecideVendorInvoiceHandler(
    ClaimsDbContext db, RequestContext context, IClock clock, IEventPublisher events, ClaimProtection protection, ServiceSupport support,
    ICommandHandler<BuildTransactionSet, TransactionSetBuildResponse> build,
    ICommandHandler<SubmitTransactionSet, TransactionSetSubmitResponse> submit)
    : ICommandHandler<DecideVendorInvoice, VendorInvoiceDecideResponse>
{
    public async Task<Result<VendorInvoiceDecideResponse>> HandleAsync(DecideVendorInvoice command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var legalEntity = protection.Current(context);
        var invoice = await db.VendorInvoices.SingleOrDefaultAsync(i => i.LegalEntityId == legalEntity && i.InvoiceId == request.InvoiceId.Value, cancellationToken).ConfigureAwait(false);
        if (invoice is null)
        {
            return ClaimSupport.NotFound("vendor invoice");
        }

        if (invoice.RecordVersion != request.ExpectedRecordVersion)
        {
            return ClaimSupport.Stale(invoice.RecordVersion);
        }

        if (invoice.Status is not (VendorInvoiceRow.Submitted or VendorInvoiceRow.Referred))
        {
            return InvoiceSupport.State($"The invoice is {invoice.Status.ToLowerInvariant()} and no longer changes.");
        }

        var now = clock.Now;
        if (request.Decision == VendorInvoiceDecideRequest.DecisionValue.Reject)
        {
            invoice.Status = VendorInvoiceRow.Rejected;
            invoice.RejectReason = request.ReasonCode;
        }
        else
        {
            if (invoice.Status == VendorInvoiceRow.Referred && !context.Roles.Contains(InvoiceSupport.ManagerRole, StringComparer.Ordinal))
            {
                return DomainError.Of(ModuleCode.CLM, "AUTHORITY", $"The invoice is above its service estimate ({invoice.ReferralReason}): it needs a claims manager.");
            }

            var paid = await PayAsync(invoice, legalEntity, now, cancellationToken).ConfigureAwait(false);
            if (paid.IsFailure)
            {
                return paid.Error!;
            }

            invoice.Status = VendorInvoiceRow.Approved;
            invoice.SetId = paid.Value;
        }

        invoice.DecidedAt = now;
        invoice.DecidedBy = context.Actor.ToString();
        invoice.UpdatedAt = now;
        invoice.RecordVersion++;
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ClaimSupport.Stale();
        }

        if (invoice.Status == VendorInvoiceRow.Approved)
        {
            events.Publish(new OutgoingEvent(
                EventDescriptor.From(VendorInvoiceApprovedV1.Descriptor), ClaimEvents.AggregateType, invoice.ClaimId.Value.ToString(),
                new VendorInvoiceApprovedV1 { InvoiceId = new InvoiceId(invoice.InvoiceId), ServiceId = invoice.ServiceId, Amount = new Money(invoice.Amount, Currency.EUR) },
                BusinessKeys.Empty.With("claimId", invoice.ClaimId.Value.ToString()).With("invoiceId", invoice.InvoiceId.ToString("D")))
            {
                OccurredAt = now,
            });
        }

        return new VendorInvoiceDecideResponse { Invoice = InvoiceSupport.View(invoice) };
    }

    /// <summary>Builds and submits the payment set of the invoice; returns the set id.</summary>
    private async Task<Result<Guid>> PayAsync(VendorInvoiceRow invoice, LegalEntityId legalEntity, Instant now, CancellationToken cancellationToken)
    {
        var service = await db.ServiceRequests.AsNoTracking().SingleAsync(s => s.ServiceId == invoice.ServiceId, cancellationToken).ConfigureAwait(false);
        if (service.PayeeAccountId is not { } accountId)
        {
            return ServiceSupport.Payee("The service has no vendor payee account to pay.");
        }

        var (masked, verification, linkError) = await support.LinkPayeeAsync(service.VendorPartyId, accountId, cancellationToken).ConfigureAwait(false);
        if (linkError is not null)
        {
            return linkError;
        }

        if (!ServiceSupport.IsPayable(verification))
        {
            return ServiceSupport.Payee($"The vendor payee account is not verified ({verification}).");
        }

        var claim = await ClaimSupport.LoadAsync(db, legalEntity, invoice.ClaimId, cancellationToken).ConfigureAwait(false);
        if (claim is null)
        {
            return ClaimSupport.NotFound("claim");
        }

        var exposureId = service.ExposureId;
        if (exposureId is null)
        {
            var open = await db.Exposures.AsNoTracking().Where(e => e.ClaimId == claim.ClaimId && e.Status == ClaimStates.Open).Select(e => e.ExposureId).Take(2).ToListAsync(cancellationToken).ConfigureAwait(false);
            if (open.Count != 1)
            {
                return InvoiceSupport.State("The service request names no exposure and the claim does not have exactly one open exposure to pay on.");
            }

            exposureId = open[0];
        }

        // BuildTransactionSet pays only to a payee account captured on the claim: mirror the vendor's BIL account (masked IBAN and status only).
        var view = await db.PayeeAccounts.SingleOrDefaultAsync(a => a.ClaimId == claim.ClaimId && a.PayeeAccountId == accountId, cancellationToken).ConfigureAwait(false);
        if (view is null)
        {
            db.PayeeAccounts.Add(new PayeeAccountViewRow
            {
                PayeeAccountId = accountId, ClaimId = claim.ClaimId, PartyId = service.VendorPartyId, MaskedIban = masked!, VerificationStatus = verification!, UpdatedAt = now,
                LegalEntityId = legalEntity, Jurisdiction = claim.Jurisdiction, CreatedAt = now, CreatedBy = context.Actor.ToString(),
            });
        }
        else
        {
            view.MaskedIban = masked!;
            view.VerificationStatus = verification!;
            view.UpdatedAt = now;
            view.RecordVersion++;
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        var (costType, costCategory) = InvoiceSupport.CostLine(service.ServiceType);
        var buildRequest = new TransactionSetBuildRequest
        {
            ClaimId = claim.ClaimId,
            Transactions =
            [
                new Item
                {
                    Kind = Item.KindValue.Payment, ExposureId = exposureId.Value, CostType = costType, CostCategory = costCategory,
                    Amount = new Money(invoice.Amount, Currency.EUR), PayeePartyId = service.VendorPartyId, PayeeAccountId = accountId, PaymentType = Item.PaymentTypeValue.Partial,
                },
            ],
        };
        using (context.Use(InvoiceSupport.Derived(context.IdempotencyKey, invoice.InvoiceId, "build"), context.DryRun))
        {
            var built = await build.HandleAsync(new BuildTransactionSet(buildRequest), cancellationToken).ConfigureAwait(false);
            if (built.IsFailure)
            {
                return built.Error!;
            }

            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            using (context.Use(InvoiceSupport.Derived(context.IdempotencyKey, invoice.InvoiceId, "submit"), context.DryRun))
            {
                var submitted = await submit.HandleAsync(new SubmitTransactionSet(new TransactionSetSubmitRequest { SetId = built.Value.SetId }), cancellationToken).ConfigureAwait(false);
                if (submitted.IsFailure)
                {
                    return submitted.Error!;
                }
            }

            return built.Value.SetId;
        }
    }
}

internal sealed class DecideVendorInvoiceAuditor : ICommandAuditor<DecideVendorInvoice, VendorInvoiceDecideResponse>
{
    public CommandAuditFacts Describe(DecideVendorInvoice command, Result<VendorInvoiceDecideResponse>? result) =>
        result is { IsSuccess: true } ok
            ? InvoiceSupport.Facts(
                ok.Value.Invoice, new { status = "OPEN" },
                new { status = ok.Value.Invoice.Status.ToString().ToUpperInvariant(), reasonCode = ok.Value.Invoice.RejectReason, setId = ok.Value.Invoice.SetId })
            : InvoiceSupport.FailedFacts("VendorInvoice", command.Request.InvoiceId.Value);
}
