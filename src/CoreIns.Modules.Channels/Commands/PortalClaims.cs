using System.Text.Json;
using CoreIns.Modules.Channels.Contracts.Api;
using CoreIns.Modules.Channels.Domain;
using CoreIns.Modules.Channels.Persistence;
using CoreIns.Modules.Channels.Queries;
using CoreIns.Modules.Channels.Services;
using CoreIns.Modules.Claims.Contracts;
using CoreIns.Modules.Claims.Contracts.Api;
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

namespace CoreIns.Modules.Channels.Commands;

/// <summary>
/// Shared claim reporting of the portal and the partner API (BO-CHN-07): builds the FNOL for <c>clm.Fnol.submit</c>, calls CLM in-process with a
/// deterministic key per outer request, and remembers the report (ids only) in CHN. Ownership and permission checks are the callers' job.
/// </summary>
internal sealed class ClaimReporting(PortalServicing portal, ChannelsDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock)
{
    private const string Line = "MOTOR";

    public async Task<Result<FnolSubmitResponse>> SubmitAsync(
        PolicyId policy, Instant lossAt, string lossCause, string lossLocation, string description, IReadOnlyList<Guid>? attachments, string channel,
        PartyId? reporter, string? producerCode, object metadata, CancellationToken cancellationToken)
    {
        var request = new FnolSubmitRequest
        {
            LineOfBusiness = Line,
            PolicyId = policy,
            LossAt = lossAt,
            LossCause = lossCause,
            LossLocation = lossLocation,
            Description = description,
            Channel = channel,
            ReceiptMedium = "ELECTRONIC",
            AttachmentRefs = attachments is { Count: > 0 } ? attachments : null,
            Reporter = reporter is { } party ? new FnolSubmitRequest.ReporterDetail { PartyId = party, Relationship = "CUSTOMER" } : null,
            ChannelMetadata = JsonSerializer.SerializeToElement(metadata),
            // A customer or partner cannot weigh duplicate candidates: staff see the flag and decide (REQ-CLM-041).
            DuplicateDecision = new DuplicateDecision { Action = DuplicateDecision.ActionValue.Override, ReasonCode = "CHANNEL_REPORT" },
        };
        FnolSubmitResponse response;
        try
        {
            response = await portal.Service<IClaimsFnolService>().SubmitAsync(request, portal.Step("fnol"), cancellationToken).ConfigureAwait(false);
        }
        catch (DomainException ex)
        {
            return ex.Error;
        }

        var entity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        if (!await db.ClaimReports.AnyAsync(r => r.LegalEntityId == entity && r.ClaimId == response.ClaimId, cancellationToken).ConfigureAwait(false))
        {
            db.ClaimReports.Add(new ClaimReportRow
            {
                ReportId = Guid.CreateVersion7(), LegalEntityId = entity, ClaimId = response.ClaimId, ClaimNumber = response.ClaimNumber, PolicyId = policy,
                PartyId = reporter, ProducerCode = producerCode, Channel = channel, ReportedBy = context.Actor.ToString(), ReportedAt = clock.Now,
            });
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return response;
    }

    public static string Status(FnolSubmitResponse response) => response.Claim.Status.ToString().ToUpperInvariant();
}

// ---- chn.PortalClaim.report ------------------------------------------------------------------------------------------------------

internal sealed record ReportPortalClaim(PortalClaimReportRequest Request) : ICommand<PortalClaimReportResponse>;

internal sealed class ReportPortalClaimValidator : AbstractValidator<ReportPortalClaim>
{
    public ReportPortalClaimValidator()
    {
        RuleFor(c => c.Request.PolicyId.Value).NotEqual(Guid.Empty);
        RuleFor(c => c.Request.LossCause).NotEmpty().Matches("^[A-Z][A-Z0-9_]{0,63}$");
        RuleFor(c => c.Request.LossLocation).NotEmpty().MaximumLength(500);
        RuleFor(c => c.Request.Description).NotEmpty().MaximumLength(4000);
        RuleFor(c => c.Request.AttachmentRefs).Must(a => a is null || a.Count <= 20);
        RuleFor(c => c.Request.ConsentAcknowledged).Equal(true).WithMessage("The customer must confirm the details and agree to be contacted.");
    }
}

/// <summary>
/// The customer reports a loss on an own policy. Ownership first (another customer's policy is a 404 and never reaches CLM), then the matrix
/// (<c>claim.notify</c>, DENY refuses), then CLM registers the claim on the WEB_DIRECT channel.
/// TODO(hardening): check that the attachment refs were uploaded by this customer (DOC upload ownership).
/// </summary>
internal sealed class ReportPortalClaimHandler(PortalServicing portal, ClaimReporting reporting) : ICommandHandler<ReportPortalClaim, PortalClaimReportResponse>
{
    public async Task<Result<PortalClaimReportResponse>> HandleAsync(ReportPortalClaim command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (await portal.CallerAsync(cancellationToken).ConfigureAwait(false) is not { } caller || !await portal.OwnsPolicyAsync(request.PolicyId, cancellationToken).ConfigureAwait(false))
        {
            return PortalServicing.NotFound();
        }

        var objectRef = JsonSerializer.SerializeToElement(new { policyId = request.PolicyId.Value.ToString("D") });
        var answer = await portal.EvaluateAsync("claim.notify", null, objectRef, false, cancellationToken).ConfigureAwait(false);
        if (answer.Decision.Outcome == MatrixOutcomes.Deny)
        {
            return PortalServicing.NotPermitted();
        }

        var result = await reporting.SubmitAsync(
            request.PolicyId, request.LossAt, request.LossCause, request.LossLocation, request.Description, request.AttachmentRefs, ClaimReportChannels.Portal,
            caller.PartyId, null, new { consentAcknowledged = true }, cancellationToken).ConfigureAwait(false);
        return result.IsFailure
            ? result.Error!
            : new PortalClaimReportResponse
            {
                ClaimNumber = result.Value.ClaimNumber, PolicyNumber = result.Value.Claim.PolicyNumber, Status = ClaimReporting.Status(result.Value),
                RequiredDocuments = result.Value.RequiredDocuments ?? [],
            };
    }
}

internal sealed class ReportPortalClaimAuditor : ICommandAuditor<ReportPortalClaim, PortalClaimReportResponse>
{
    public CommandAuditFacts Describe(ReportPortalClaim command, Result<PortalClaimReportResponse>? result) =>
        new() { BusinessKeys = BusinessKeys.Empty.With("policyId", command.Request.PolicyId.Value.ToString("D")) };
}

// ---- chn.PartnerClaim.report -----------------------------------------------------------------------------------------------------

internal sealed record ReportPartnerClaim(PartnerClaimReportRequest Request) : ICommand<PartnerClaimReportResponse>;

internal sealed class ReportPartnerClaimValidator : AbstractValidator<ReportPartnerClaim>
{
    public ReportPartnerClaimValidator()
    {
        RuleFor(c => c.Request.LossCause).NotEmpty().Matches("^[A-Z][A-Z0-9_]{0,63}$");
        RuleFor(c => c.Request.LossLocation).NotEmpty().MaximumLength(500);
        RuleFor(c => c.Request.Description).NotEmpty().MaximumLength(4000);
        RuleFor(c => c.Request.AttachmentRefs).Must(a => a is null || a.Count <= 20);
        RuleFor(c => c.Request.PartnerReference).MaximumLength(64);
    }
}

/// <summary>
/// A partner reports a loss on a policy of its book (producer of record in the producer codes of the partner that owns the caller's approved client).
/// Anything else is a 404. The permission matrix decides first (<c>claim.notify</c> on the API channel for the PARTNER actor; DENY is a 403, REFER
/// raises a ticket and does not report), then the claim is registered on the PARTNER_API channel.
/// </summary>
internal sealed class ReportPartnerClaimHandler(PartnerScope partners, ClaimReporting reporting, PermissionMatrixService matrix) : ICommandHandler<ReportPartnerClaim, PartnerClaimReportResponse>
{
    public async Task<Result<PartnerClaimReportResponse>> HandleAsync(ReportPartnerClaim command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (await partners.ResolveAsync(cancellationToken).ConfigureAwait(false) is not { } caller
            || await partners.FindPolicyAsync(caller, request.PolicyNumber, cancellationToken).ConfigureAwait(false) is not { } policy)
        {
            return PortalServicing.NotFound();
        }

        var objectRef = JsonSerializer.SerializeToElement(new { policyNumber = policy.PolicyNumber.Value });
        var answer = await matrix.EvaluateAsync(new PermissionCheck("claim.notify", partners.MatrixChannel, null, null, null, objectRef, true), cancellationToken).ConfigureAwait(false);
        if (answer.IsFailure || answer.Value.Decision.Outcome != MatrixOutcomes.Allow)
        {
            return PortalServicing.NotPermitted();
        }

        var result = await reporting.SubmitAsync(
            policy.PolicyId, request.LossAt, request.LossCause, request.LossLocation, request.Description, request.AttachmentRefs, ClaimReportChannels.Partner,
            null, policy.ProducerCode, new { producerCode = policy.ProducerCode, partnerReference = request.PartnerReference }, cancellationToken).ConfigureAwait(false);
        return result.IsFailure
            ? result.Error!
            : new PartnerClaimReportResponse
            {
                ClaimNumber = result.Value.ClaimNumber, PolicyNumber = policy.PolicyNumber, Status = ClaimReporting.Status(result.Value),
                RequiredDocuments = result.Value.RequiredDocuments ?? [],
            };
    }
}

internal sealed class ReportPartnerClaimAuditor : ICommandAuditor<ReportPartnerClaim, PartnerClaimReportResponse>
{
    public CommandAuditFacts Describe(ReportPartnerClaim command, Result<PartnerClaimReportResponse>? result) =>
        new() { BusinessKeys = BusinessKeys.Empty.With("policyNumber", command.Request.PolicyNumber.Value) };
}

// ---- chn.PortalClaim.proposePayee ------------------------------------------------------------------------------------------------

internal sealed record ProposeClaimPayee(string ClaimNumber, PortalClaimPayeeProposalRequest Request) : ICommand<PortalClaimPayeeProposalResponse>;

internal sealed class ProposeClaimPayeeValidator : AbstractValidator<ProposeClaimPayee>
{
    public ProposeClaimPayeeValidator()
    {
        RuleFor(c => c.ClaimNumber).NotEmpty().MaximumLength(64);
        RuleFor(c => c.Request.Note).MaximumLength(500);
    }
}

/// <summary>
/// The claimant of an own, open claim says who should be paid. Nothing about a bank account is accepted or stored: a row records the proposal and a
/// staff ticket carries the relationship and the free-text note; staff capture the account in CLM (<c>clm.PayeeAccount.capture</c>).
/// TODO(hardening): call CLM directly once clm.PayeeAccount.* is exposed to CHN in-process.
/// </summary>
internal sealed class ProposeClaimPayeeHandler(PortalServicing portal, PortalClaimReader claims, ChannelsDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock)
    : ICommandHandler<ProposeClaimPayee, PortalClaimPayeeProposalResponse>
{
    public async Task<Result<PortalClaimPayeeProposalResponse>> HandleAsync(ProposeClaimPayee command, CancellationToken cancellationToken)
    {
        if (await portal.CallerAsync(cancellationToken).ConfigureAwait(false) is not { } caller
            || await claims.FindOwnAsync(command.ClaimNumber, cancellationToken).ConfigureAwait(false) is not { } claim)
        {
            return PortalServicing.NotFound();
        }

        if (claim.Status != "OPEN")
        {
            return PortalServicing.NotPermitted();
        }

        var relationship = command.Request.Relationship.ToString().ToUpperInvariant();
        var ticket = await portal.RaiseTicketAsync(
            "portal.claim.payee-proposal", new { claimNumber = claim.ClaimNumber.Value, relationship, note = command.Request.Note }, cancellationToken).ConfigureAwait(false);
        var entity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var row = new ClaimPayeeProposalRow
        {
            ProposalId = Guid.CreateVersion7(), LegalEntityId = entity, ClaimId = claim.ClaimId, ClaimNumber = claim.ClaimNumber, PartyId = caller.PartyId,
            Relationship = relationship, Status = ClaimPayeeProposalStatuses.Proposed, TicketId = ticket, CreatedBy = context.Actor.ToString(), CreatedAt = clock.Now,
        };
        db.ClaimPayeeProposals.Add(row);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new PortalClaimPayeeProposalResponse
        {
            ProposalId = row.ProposalId, ClaimNumber = claim.ClaimNumber, Status = PortalClaimPayeeProposalResponse.StatusValue.Proposed, TicketId = ticket,
        };
    }
}

internal sealed class ProposeClaimPayeeAuditor : ICommandAuditor<ProposeClaimPayee, PortalClaimPayeeProposalResponse>
{
    public CommandAuditFacts Describe(ProposeClaimPayee command, Result<PortalClaimPayeeProposalResponse>? result) =>
        new() { BusinessKeys = BusinessKeys.Empty.With("claimNumber", command.ClaimNumber) };
}
