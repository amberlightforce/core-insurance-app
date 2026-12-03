using System.Text.Json;
using CoreIns.Modules.Billing.Contracts;
using CoreIns.Modules.Billing.Contracts.Api;
using CoreIns.Modules.Channels.Contracts.Api;
using CoreIns.Modules.Channels.Domain;
using CoreIns.Modules.Channels.Queries;
using CoreIns.Modules.Channels.Services;
using CoreIns.Modules.Claims.Contracts;
using CoreIns.Modules.Claims.Contracts.Api;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using FluentValidation;

namespace CoreIns.Modules.Channels.Commands;

// ---- chn.PartnerInvoice.createPaymentLink ----------------------------------------------------------------------------------------

internal sealed record CreatePartnerPaymentLink(string InvoiceNumber, PartnerInvoiceCreatePaymentLinkRequest Request) : ICommand<PartnerInvoiceCreatePaymentLinkResponse>;

internal sealed class CreatePartnerPaymentLinkValidator : AbstractValidator<CreatePartnerPaymentLink>
{
    public CreatePartnerPaymentLinkValidator()
    {
        RuleFor(c => c.InvoiceNumber).NotEmpty().MaximumLength(64);
        RuleFor(c => c.Request.PartnerReference).MaximumLength(64);
    }
}

/// <summary>
/// The pay-now check of an invoice of the partner book (same rule as the portal): the invoice must still be open, the amount within what is open, and
/// the permission matrix (<c>payment.pay</c> on the partner channel) must allow it. No money moves here; the answer carries the link of the hosted
/// payment page when the invoice is payable. Nothing is written, so a dry run answers the same.
/// TODO(hardening): sign the link / create a payment-provider session once a hosted payment page exists.
/// </summary>
internal sealed class CreatePartnerPaymentLinkHandler(PartnerServicing partner, PartnerBookLookup book, RequestContext context)
    : ICommandHandler<CreatePartnerPaymentLink, PartnerInvoiceCreatePaymentLinkResponse>
{
    public async Task<Result<PartnerInvoiceCreatePaymentLinkResponse>> HandleAsync(CreatePartnerPaymentLink command, CancellationToken cancellationToken)
    {
        if (await partner.CallerAsync(cancellationToken).ConfigureAwait(false) is not { } caller
            || await book.FindInvoiceAsync(caller, command.InvoiceNumber, cancellationToken).ConfigureAwait(false) is not { } found)
        {
            return PortalServicing.NotFound();
        }

        var invoice = found.Invoice;
        var amount = command.Request.Amount ?? invoice.Open;
        if (amount.Currency.Code != invoice.Open.Currency.Code || amount.Amount <= 0m || !amount.IsRoundedToMinorUnits)
        {
            return DomainError.Of(ModuleCode.CHN, PlatformErrors.Validation, "The amount must be positive, in the invoice currency, with at most the minor units.");
        }

        var unpaid = PortalBillingScope.IsUnpaid(invoice);
        if (unpaid && amount.Amount > invoice.Open.Amount)
        {
            return DomainError.Of(ModuleCode.CHN, PlatformErrors.Validation, "The amount exceeds what is open on the invoice.");
        }

        var objectRef = JsonSerializer.SerializeToElement(new { invoiceNumber = invoice.InvoiceNumber.Value });
        var answer = await partner.EvaluateAsync("payment.pay", amount.Amount, objectRef, false, cancellationToken).ConfigureAwait(false);
        var outcome = answer.Decision.Outcome;
        var reasons = answer.Decision.Reasons.ToList();
        if (!unpaid)
        {
            reasons.Add("NOTHING_TO_PAY");
        }

        var payable = unpaid && outcome == MatrixOutcomes.Allow;
        return new PartnerInvoiceCreatePaymentLinkResponse
        {
            InvoiceId = invoice.InvoiceId, InvoiceNumber = invoice.InvoiceNumber.Value,
            Decision = outcome switch
            {
                MatrixOutcomes.Allow => PartnerInvoiceCreatePaymentLinkResponse.DecisionValue.Allow,
                MatrixOutcomes.Refer => PartnerInvoiceCreatePaymentLinkResponse.DecisionValue.Refer,
                _ => PartnerInvoiceCreatePaymentLinkResponse.DecisionValue.Deny,
            },
            Payable = payable, Amount = amount, PayUrl = payable ? $"/pay/{invoice.InvoiceId.Value:D}" : null, Reasons = reasons, DryRun = context.DryRun,
        };
    }
}

internal sealed class CreatePartnerPaymentLinkAuditor : ICommandAuditor<CreatePartnerPaymentLink, PartnerInvoiceCreatePaymentLinkResponse>
{
    public CommandAuditFacts Describe(CreatePartnerPaymentLink command, Result<PartnerInvoiceCreatePaymentLinkResponse>? result) =>
        new() { BusinessKeys = BusinessKeys.Empty.With("invoiceNumber", command.InvoiceNumber) };
}

// ---- chn.PartnerCollection.report ------------------------------------------------------------------------------------------------

internal sealed record ReportPartnerCollection(PartnerCollectionReportRequest Request) : ICommand<PartnerCollectionReportResponse>;

internal sealed class ReportPartnerCollectionValidator : AbstractValidator<ReportPartnerCollection>
{
    public ReportPartnerCollectionValidator()
    {
        RuleFor(c => c.Request.ReportRef).NotEmpty().MaximumLength(64);
        RuleFor(c => c.Request.ProducerCode).MaximumLength(32);
        RuleFor(c => c.Request.Items).NotEmpty().Must(i => i.Count <= 200).WithMessage("Send 1-200 lines.");
        RuleForEach(c => c.Request.Items).ChildRules(item =>
        {
            item.RuleFor(i => i.InvoiceNumber).NotEmpty().MaximumLength(64);
            item.RuleFor(i => i.Amount.Amount).GreaterThan(0m);
            item.RuleFor(i => i.InsuredReference).MaximumLength(64);
        });
    }
}

/// <summary>
/// A partner reports the premiums it collected for one of its producer codes (BIL applies them to the invoices, or parks them in suspense). Every line must
/// name an invoice of a policy in the partner book: an unknown invoice and one of another book get the same refusal, so the report cannot probe other books.
/// A dry run checks the lines and answers a preview without calling BIL.
/// </summary>
internal sealed class ReportPartnerCollectionHandler(PartnerServicing partner, PartnerBookLookup book, RequestContext context)
    : ICommandHandler<ReportPartnerCollection, PartnerCollectionReportResponse>
{
    public async Task<Result<PartnerCollectionReportResponse>> HandleAsync(ReportPartnerCollection command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (await partner.CallerAsync(cancellationToken).ConfigureAwait(false) is not { } caller)
        {
            return PortalServicing.NotFound();
        }

        var code = PartnerFinanceReader.ProducerCode(caller, request.ProducerCode);
        if (code.IsFailure)
        {
            return code.Error!;
        }

        for (var i = 0; i < request.Items.Count; i++)
        {
            if (await book.FindInvoiceAsync(caller, request.Items[i].InvoiceNumber, cancellationToken).ConfigureAwait(false) is null)
            {
                return DomainError.Of(ModuleCode.CHN, PlatformErrors.Validation, $"Line {i + 1}: the invoice is not an invoice of the partner book.");
            }
        }

        if (context.DryRun)
        {
            return new PartnerCollectionReportResponse
            {
                ProducerCode = code.Value, ReportRef = request.ReportRef, Status = "PREVIEW", LineCount = request.Items.Count, DryRun = true,
                Lines = [.. request.Items.Select((item, index) => new PartnerCollectionLine { LineNo = index + 1, InvoiceNumber = item.InvoiceNumber, Amount = item.Amount, Status = "ACCEPTED" })],
            };
        }

        try
        {
            var response = await partner.Portal.Service<IBillingIntermediaryCollectionService>().ReportAsync(
                new IntermediaryCollectionReportRequest
                {
                    ProducerCode = code.Value, ReportRef = request.ReportRef, ReportDate = request.ReportDate,
                    Items = [.. request.Items.Select(i => new IntermediaryCollectionItem { InvoiceNumber = i.InvoiceNumber, Amount = i.Amount, CollectedOn = i.CollectedOn, InsuredReference = i.InsuredReference })],
                },
                partner.Portal.Step("collection"), cancellationToken).ConfigureAwait(false);
            var c = response.Collection;
            return new PartnerCollectionReportResponse
            {
                CollectionId = c.CollectionId, ProducerCode = c.ProducerCode, ReportRef = c.ReportRef, Status = EnumWire.Of(c.Status), LineCount = c.LineCount,
                AppliedCount = c.AppliedCount, SuspenseCount = c.SuspenseCount, RejectedCount = c.RejectedCount, AppliedAmount = c.AppliedAmount, SuspenseAmount = c.SuspenseAmount,
                Lines = [.. response.PerLineOutcome.Select(l => new PartnerCollectionLine
                {
                    LineNo = l.LineNo, InvoiceNumber = l.InvoiceNumber, Amount = l.Amount, Status = EnumWire.Of(l.Status), ErrorCode = l.ErrorCode,
                })],
            };
        }
        catch (DomainException ex)
        {
            return ex.Error;
        }
    }
}

internal sealed class ReportPartnerCollectionAuditor : ICommandAuditor<ReportPartnerCollection, PartnerCollectionReportResponse>
{
    public CommandAuditFacts Describe(ReportPartnerCollection command, Result<PartnerCollectionReportResponse>? result) =>
        new() { BusinessKeys = BusinessKeys.Empty.With("reportRef", command.Request.ReportRef) };
}

// ---- chn.PartnerVendorService.request --------------------------------------------------------------------------------------------

internal sealed record RequestPartnerVendorService(PartnerVendorServiceRequestRequest Request) : ICommand<PartnerVendorServiceRequestResponse>;

internal sealed class RequestPartnerVendorServiceValidator : AbstractValidator<RequestPartnerVendorService>
{
    public RequestPartnerVendorServiceValidator()
    {
        RuleFor(c => c.Request.VendorPartyId.Value).NotEqual(Guid.Empty);
        RuleFor(c => c.Request.Estimate!.Value.Amount).GreaterThan(0m).When(c => c.Request.Estimate is not null);
    }
}

/// <summary>
/// A partner asks for a vendor service (repairer, assessor, tow) on a claim of its book. CLM applies its own rules (VENDOR role of the party, authority on
/// the estimate); CHN only checks that the claim's policy is in the partner book. A dry run answers a preview without calling CLM.
/// TODO(hardening): a matrix transaction for vendor requests per partner, and the vendors the partner may engage.
/// </summary>
internal sealed class RequestPartnerVendorServiceHandler(PartnerServicing partner, PartnerBookLookup book, RequestContext context)
    : ICommandHandler<RequestPartnerVendorService, PartnerVendorServiceRequestResponse>
{
    public async Task<Result<PartnerVendorServiceRequestResponse>> HandleAsync(RequestPartnerVendorService command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (await partner.CallerAsync(cancellationToken).ConfigureAwait(false) is not { } caller
            || await book.FindClaimAsync(caller, request.ClaimNumber.Value, cancellationToken).ConfigureAwait(false) is not { } claim)
        {
            return PortalServicing.NotFound();
        }

        var type = request.ServiceType.ToString().ToUpperInvariant();
        if (context.DryRun)
        {
            return new PartnerVendorServiceRequestResponse
            {
                ClaimNumber = claim.ClaimNumber, ServiceType = type, Status = "PREVIEW", Estimate = request.Estimate, ScheduledFor = request.ScheduledFor, DryRun = true,
            };
        }

        try
        {
            var response = await partner.Portal.Service<IClaimsServiceService>().RequestAsync(
                new ServiceRequestRequest
                {
                    ClaimId = claim.ClaimId, ServiceType = Enum.Parse<ServiceRequestRequest.ServiceTypeValue>(request.ServiceType.ToString(), true), VendorPartyId = request.VendorPartyId,
                    Estimate = request.Estimate, ScheduledFor = request.ScheduledFor,
                },
                partner.Portal.Step("vendor-service"), cancellationToken).ConfigureAwait(false);
            var s = response.Service;
            return new PartnerVendorServiceRequestResponse
            {
                ServiceId = s.ServiceId, ClaimNumber = claim.ClaimNumber, ServiceType = EnumWire.Of(s.ServiceType), VendorName = s.VendorName, Status = EnumWire.Of(s.Status),
                Estimate = s.Estimate, ScheduledFor = s.ScheduledFor, RequestedAt = s.RequestedAt,
            };
        }
        catch (DomainException ex)
        {
            return ex.Error;
        }
    }
}

internal sealed class RequestPartnerVendorServiceAuditor : ICommandAuditor<RequestPartnerVendorService, PartnerVendorServiceRequestResponse>
{
    public CommandAuditFacts Describe(RequestPartnerVendorService command, Result<PartnerVendorServiceRequestResponse>? result) =>
        new() { BusinessKeys = BusinessKeys.Empty.With("claimNumber", command.Request.ClaimNumber.Value) };
}

// ---- chn.PartnerVendorInvoice.submit ---------------------------------------------------------------------------------------------

internal sealed record SubmitPartnerVendorInvoice(PartnerVendorInvoiceSubmitRequest Request) : ICommand<PartnerVendorInvoiceSubmitResponse>;

internal sealed class SubmitPartnerVendorInvoiceValidator : AbstractValidator<SubmitPartnerVendorInvoice>
{
    public SubmitPartnerVendorInvoiceValidator()
    {
        RuleFor(c => c.Request.InvoiceNumber).NotEmpty().MaximumLength(64);
        RuleFor(c => c.Request.Amount.Amount).GreaterThan(0m);
        RuleFor(c => c.Request.ServiceId).NotEqual(Guid.Empty);
    }
}

/// <summary>
/// An invoice for a vendor service. The service must be one of the claim named in the request and that claim's policy must be in the partner book
/// (CLM lists the services of the claim, so a service id of another claim is not found). CLM then applies its rules (service state, duplicate number,
/// over-estimate referral). A dry run answers a preview without calling CLM.
/// TODO(hardening): bind the caller to the vendor party of the service (the partner has no vendor party link yet), so only the service's own vendor invoices it.
/// </summary>
internal sealed class SubmitPartnerVendorInvoiceHandler(PartnerServicing partner, PartnerBookLookup book, RequestContext context)
    : ICommandHandler<SubmitPartnerVendorInvoice, PartnerVendorInvoiceSubmitResponse>
{
    public async Task<Result<PartnerVendorInvoiceSubmitResponse>> HandleAsync(SubmitPartnerVendorInvoice command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (await partner.CallerAsync(cancellationToken).ConfigureAwait(false) is not { } caller
            || await book.FindClaimAsync(caller, request.ClaimNumber.Value, cancellationToken).ConfigureAwait(false) is not { } claim)
        {
            return PortalServicing.NotFound();
        }

        try
        {
            var services = await partner.Portal.Service<IClaimsServiceService>().ListAsync(claim.ClaimId.Value.ToString("D"), cancellationToken).ConfigureAwait(false);
            if (!services.Items.Any(s => s.ServiceId == request.ServiceId))
            {
                return PortalServicing.NotFound();
            }

            if (context.DryRun)
            {
                return new PartnerVendorInvoiceSubmitResponse
                {
                    ServiceId = request.ServiceId, ClaimNumber = claim.ClaimNumber, InvoiceNumber = request.InvoiceNumber, InvoiceDate = request.InvoiceDate, Amount = request.Amount,
                    Status = "PREVIEW", DryRun = true,
                };
            }

            var response = await partner.Portal.Service<IClaimsVendorInvoiceService>().SubmitAsync(
                new VendorInvoiceSubmitRequest { ServiceId = request.ServiceId, InvoiceNumber = request.InvoiceNumber, InvoiceDate = request.InvoiceDate, Amount = request.Amount },
                partner.Portal.Step("vendor-invoice"), cancellationToken).ConfigureAwait(false);
            var i = response.Invoice;
            return new PartnerVendorInvoiceSubmitResponse
            {
                InvoiceId = i.InvoiceId, ServiceId = i.ServiceId, ClaimNumber = claim.ClaimNumber, InvoiceNumber = i.InvoiceNumber, InvoiceDate = i.InvoiceDate, Amount = i.Amount,
                Status = EnumWire.Of(i.Status),
            };
        }
        catch (DomainException ex)
        {
            return ex.Error;
        }
    }
}

internal sealed class SubmitPartnerVendorInvoiceAuditor : ICommandAuditor<SubmitPartnerVendorInvoice, PartnerVendorInvoiceSubmitResponse>
{
    public CommandAuditFacts Describe(SubmitPartnerVendorInvoice command, Result<PartnerVendorInvoiceSubmitResponse>? result) =>
        new() { BusinessKeys = BusinessKeys.Empty.With("claimNumber", command.Request.ClaimNumber.Value) };
}
