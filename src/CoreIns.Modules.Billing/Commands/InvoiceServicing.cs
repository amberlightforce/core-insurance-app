using System.Globalization;
using CoreIns.Modules.Billing.Contracts;
using CoreIns.Modules.Billing.Contracts.Api;
using CoreIns.Modules.Billing.Domain;
using CoreIns.Modules.Billing.Persistence;
using CoreIns.Modules.Billing.Services;
using CoreIns.Modules.Documents.Contracts;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Modules.Billing.Commands;

/// <summary><c>bil.Invoice.sendCopy</c> (BO-BIL-05): asks DOC for a copy of an issued invoice; the invoice does not change.</summary>
internal sealed record SendInvoiceCopy(InvoiceSendCopyRequest Request) : ICommand<InvoiceSendCopyResponse>;

/// <summary><c>bil.Invoice.dispute</c> (BO-BIL-05): flags an invoice or some of its items as disputed, or lifts the flag.</summary>
internal sealed record DisputeInvoice(InvoiceDisputeRequest Request) : ICommand<InvoiceDisputeResponse>;

internal sealed class SendInvoiceCopyValidator : AbstractValidator<SendInvoiceCopy>
{
    public SendInvoiceCopyValidator() => RuleFor(c => c.Request.InvoiceId).NotEmpty();
}

internal sealed class DisputeInvoiceValidator : AbstractValidator<DisputeInvoice>
{
    public DisputeInvoiceValidator()
    {
        RuleFor(c => c.Request.InvoiceId).NotEmpty();
        RuleFor(c => c.Request.Comment).MaximumLength(500);
        RuleFor(c => c.Request.ItemIds).Must(i => i is null || i.Count <= 200).WithMessage("At most 200 items per call.");
        RuleFor(c => c.Request.ReasonCode).Must(AllocationReversalRules.ValidReason).WithErrorCode("REASON_CODE")
            .When(c => c.Request.ReasonCode is not null)
            .WithMessage("The reason is a code of capital letters, digits and underscores.");
    }
}

/// <summary>
/// Invoice servicing (BO-BIL-05, REQ-BIL-085..102). A copy is a DOC request (template <c>DT-INVOICE-COPY</c>) to the payer of the billing account; an invoice of
/// another legal entity is not found. A dispute is a flag per invoice or item: its amount is left out of the arrears the non-payment process chases, and an open
/// delinquency case of the term is put on hold (the CMP clock pauses and a WRK review task is raised) until the term's last dispute is released.
/// TODO(hardening): copy numbering and a copy limit per invoice, a dispute authority limit, a customer-visible dispute acknowledgement letter, dispute ageing
/// and an escalation task, the credit-note outcome of an upheld dispute.
/// </summary>
internal static class InvoiceServicing
{
    public const string CopyTemplate = "DT-INVOICE-COPY";

    private static readonly string[] Unpaid =
    [
        Codes.Of(InvoiceState.Billed), Codes.Of(InvoiceState.Due), Codes.Of(InvoiceState.PartiallyPaid), Codes.Of(InvoiceState.Overdue),
    ];

    private static readonly string[] Issued =
    [
        Codes.Of(InvoiceState.Billed), Codes.Of(InvoiceState.Due), Codes.Of(InvoiceState.PartiallyPaid), Codes.Of(InvoiceState.Overdue), Codes.Of(InvoiceState.Paid),
        Codes.Of(InvoiceState.WrittenOff),
    ];

    public static bool IsUnpaid(string state) => Unpaid.Contains(state);

    public static bool IsIssued(string state) => Issued.Contains(state);
}

internal sealed class SendInvoiceCopyHandler(BillingDbContext db, LedgerWriter ledger, IServiceProvider services) : ICommandHandler<SendInvoiceCopy, InvoiceSendCopyResponse>
{
    public async Task<Result<InvoiceSendCopyResponse>> HandleAsync(SendInvoiceCopy command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var invoiceId = request.InvoiceId;
        var invoice = await db.Invoices.AsNoTracking().FirstOrDefaultAsync(i => i.InvoiceId == invoiceId && i.LegalEntityId == ledger.LegalEntityId, cancellationToken).ConfigureAwait(false);
        if (invoice is null)
        {
            return BillingErrors.NotFound("invoice");
        }

        if (!InvoiceServicing.IsIssued(invoice.State))
        {
            return AccountRules.NotEligible($"The invoice is {invoice.State}; a copy is only sent of an issued invoice.");
        }

        var account = await db.Accounts.AsNoTracking().SingleAsync(a => a.BillingAccountId == invoice.BillingAccountId, cancellationToken).ConfigureAwait(false);
        var plan = await db.PlanInstances.AsNoTracking().FirstOrDefaultAsync(p => p.TermId == invoice.TermId, cancellationToken).ConfigureAwait(false);
        var language = request.Language == InvoiceSendCopyRequest.LanguageValue.En ? "en" : "el";
        var medium = request.Medium switch
        {
            InvoiceSendCopyRequest.MediumValue.Email => "EMAIL",
            InvoiceSendCopyRequest.MediumValue.RegisteredPost => "REGISTERED_POST",
            _ => null,
        };
        var outcome = await services.GetRequiredService<IDocumentRequestService>().RequestAsync(
            new DocumentRequestSpec(
                InvoiceServicing.CopyTemplate,
                // Every call asks for one more copy; a replay of the same HTTP request is answered by the command idempotency layer.
                $"{invoice.InvoiceNumber}-{Guid.CreateVersion7():N}",
                new ObjectRef(ModuleCode.BIL, "Invoice", invoice.InvoiceId.Value.ToString("D")),
                account.PayerPartyId,
                language,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["customerName"] = await new PartyDisplayName(services).ResolveAsync(account.PayerPartyId, cancellationToken).ConfigureAwait(false),
                    ["policyNo"] = plan?.PolicyNumber ?? string.Empty,
                    ["invoiceNumber"] = invoice.InvoiceNumber,
                    ["issueDate"] = invoice.IssueDate.ToString(),
                    ["dueDate"] = invoice.DueDate.ToString(),
                    ["total"] = invoice.Total.ToString("0.00", CultureInfo.InvariantCulture),
                    ["currency"] = invoice.Currency,
                },
                medium),
            cancellationToken).ConfigureAwait(false);
        return new InvoiceSendCopyResponse
        {
            InvoiceId = invoice.InvoiceId,
            DocumentId = outcome.DocumentId,
            DocumentNumber = outcome.DocumentNumber.ToString(),
            Status = outcome.Status,
            Medium = outcome.Medium,
        };
    }
}

internal sealed class DisputeInvoiceHandler(BillingDbContext db, LedgerWriter ledger, TermBilling billing, NonpayService nonpay, RequestContext context, IClock clock)
    : ICommandHandler<DisputeInvoice, InvoiceDisputeResponse>
{
    public async Task<Result<InvoiceDisputeResponse>> HandleAsync(DisputeInvoice command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var invoiceId = request.InvoiceId;
        var invoice = await db.Invoices.AsNoTracking().FirstOrDefaultAsync(i => i.InvoiceId == invoiceId && i.LegalEntityId == ledger.LegalEntityId, cancellationToken).ConfigureAwait(false);
        if (invoice is null)
        {
            return BillingErrors.NotFound("invoice");
        }

        if (invoice.Kind != "INVOICE")
        {
            return AccountRules.NotEligible("Only an invoice can be disputed, not a credit note.");
        }

        var release = request.Release == true;
        if (!release)
        {
            if (!InvoiceServicing.IsUnpaid(invoice.State))
            {
                return AccountRules.NotEligible($"The invoice is {invoice.State}; only an unpaid invoice can be disputed.");
            }

            if (string.IsNullOrWhiteSpace(request.ReasonCode))
            {
                return DelinquencyData.Invalid("reasonCode is required to open a dispute.");
            }
        }

        await billing.LockTermAsync(invoice.TermId, cancellationToken).ConfigureAwait(false);
        var itemIds = (request.ItemIds ?? []).Distinct().ToList();
        if (itemIds.Count > 0)
        {
            var known = await db.InvoiceItems.AsNoTracking().CountAsync(i => i.InvoiceId == invoice.InvoiceId && itemIds.Contains(i.InvoiceItemId), cancellationToken).ConfigureAwait(false);
            if (known != itemIds.Count)
            {
                return BillingErrors.NotFound("invoice item");
            }
        }

        var open = await db.InvoiceDisputes.Where(d => d.InvoiceId == invoice.InvoiceId && d.State == InvoiceDisputeStates.Open).ToListAsync(cancellationToken).ConfigureAwait(false);
        var now = clock.Now;
        var actor = context.Actor.ToString();
        var changed = 0;
        if (release)
        {
            foreach (var dispute in open.Where(d => itemIds.Count == 0 || (d.InvoiceItemId is { } item && itemIds.Contains(item))))
            {
                dispute.State = InvoiceDisputeStates.Released;
                dispute.ReleasedBy = actor;
                dispute.ReleasedAt = now;
                changed++;
            }
        }
        else if (!open.Any(d => d.InvoiceItemId is null))
        {
            // A whole-invoice dispute covers every item, so an item dispute beside it adds nothing.
            var targets = itemIds.Count == 0
                ? new List<Guid?> { null }
                : itemIds.Where(i => open.All(d => d.InvoiceItemId != i)).Select(i => (Guid?)i).ToList();
            foreach (var target in targets)
            {
                db.InvoiceDisputes.Add(new InvoiceDisputeRow
                {
                    DisputeId = Guid.CreateVersion7(),
                    LegalEntityId = invoice.LegalEntityId,
                    InvoiceId = invoice.InvoiceId,
                    TermId = invoice.TermId,
                    InvoiceItemId = target,
                    ReasonCode = request.ReasonCode!,
                    Comment = request.Comment,
                    State = InvoiceDisputeStates.Open,
                    OpenedBy = actor,
                    OpenedAt = now,
                });
                changed++;
            }
        }

        if (changed > 0)
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        var onHold = await nonpay.SyncDisputeHoldAsync(invoice.TermId, cancellationToken).ConfigureAwait(false);
        var openNow = await db.InvoiceDisputes.AsNoTracking().CountAsync(d => d.InvoiceId == invoice.InvoiceId && d.State == InvoiceDisputeStates.Open, cancellationToken).ConfigureAwait(false);
        return new InvoiceDisputeResponse { InvoiceId = invoice.InvoiceId, OpenDisputes = openNow, Changed = changed, DelinquencyOnHold = onHold };
    }
}

/// <summary>Audit facts of the invoice servicing commands: the invoice and what was asked; no personal data.</summary>
internal sealed class InvoiceServicingAuditor<TCommand, TResult> : ICommandAuditor<TCommand, TResult>
    where TCommand : ICommand<TResult>
{
    public CommandAuditFacts Describe(TCommand command, Result<TResult>? result)
    {
        Guid invoice;
        string detail;
        switch (command)
        {
            case SendInvoiceCopy c:
                invoice = c.Request.InvoiceId.Value;
                detail = c.Request.Medium?.ToString() ?? "default";
                break;
            case DisputeInvoice c:
                invoice = c.Request.InvoiceId.Value;
                detail = c.Request.Release == true ? "RELEASE" : c.Request.ReasonCode ?? string.Empty;
                break;
            default:
                invoice = Guid.Empty;
                detail = string.Empty;
                break;
        }

        return new CommandAuditFacts
        {
            ObjectRef = new ObjectRef(ModuleCode.BIL, "Invoice", invoice.ToString("D")),
            BusinessKeys = BusinessKeys.Empty.With("invoiceId", invoice.ToString("D")),
            Changes = result is { IsSuccess: true } ? AuditDiff.Compute(null, new { operation = typeof(TCommand).Name, detail }) : [],
        };
    }
}
