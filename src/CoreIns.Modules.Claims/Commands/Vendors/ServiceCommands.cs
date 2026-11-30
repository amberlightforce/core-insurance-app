using CoreIns.Modules.Billing.Contracts;
using CoreIns.Modules.Billing.Contracts.Api;
using CoreIns.Modules.Claims.Authority;
using CoreIns.Modules.Claims.Contracts.Api;
using CoreIns.Modules.Claims.Contracts.Events;
using CoreIns.Modules.Claims.Domain;
using CoreIns.Modules.Claims.Persistence;
using CoreIns.Modules.Party.Contracts;
using CoreIns.Modules.Party.Contracts.Api;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Authority;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Events;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Dsar;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using AuthorityCheckRequest = CoreIns.Platform.Authority.AuthorityCheckRequest;

namespace CoreIns.Modules.Claims.Commands.Vendors;

/// <summary>Errors, views and the shared rules of vendor service requests (BO-CLM-09).</summary>
internal sealed class ServiceSupport(
    ClaimsDbContext db, RequestContext context, IClock clock, IAuthorityService authority, IServiceProvider services)
{
    private const string PayeePurpose = "CLAIM_PAYMENT";

    public static DomainError Vendor(string message) => DomainError.Of(ModuleCode.CLM, "SERVICE-VENDOR", message);

    public static DomainError State(string message) => DomainError.Of(ModuleCode.CLM, "SERVICE-STATE", message);

    public static DomainError Payee(string message) => DomainError.Of(ModuleCode.CLM, "SERVICE-PAYEE", message);

    /// <summary>True when the BIL verification status of a payee account lets a claim payment go out (VoP matched or confirmed).</summary>
    public static bool IsPayable(string? verification) =>
        verification is not null && (verification == Codes.Of(PayeeVerificationStatus.Confirmed) || verification == Codes.Of(PayeeVerificationStatus.VoPMatched));

    public static string TypeCode(ServiceRequestRequest.ServiceTypeValue type) => Codes.Of(type);

    /// <summary>True when the claim's insured is under a data-subject restriction of the claim file: vendor names are then hidden.</summary>
    public async Task<bool> IsRestrictedAsync(PartyId insured, CancellationToken cancellationToken) =>
        await db.Set<DsarRestrictionRow>().AnyAsync(d => d.SubjectPartyId == insured && d.RecordClass == DsarRetentionPolicy.ClaimFile, cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<ServiceView>> ViewsAsync(IReadOnlyList<ServiceRequestRow> rows, PartyId insured, CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var hide = await IsRestrictedAsync(insured, cancellationToken).ConfigureAwait(false);
        var vendors = rows.Select(r => r.VendorPartyId).Distinct().ToList();
        var names = hide
            ? []
            : await db.VendorRefs.AsNoTracking().Where(v => vendors.Contains(v.VendorPartyId)).ToDictionaryAsync(v => v.VendorPartyId, v => v.VendorName, cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(r => View(r, names.GetValueOrDefault(r.VendorPartyId)))];
    }

    public static ServiceView View(ServiceRequestRow row, string? vendorName) => new()
    {
        ServiceId = row.ServiceId,
        ClaimId = row.ClaimId,
        ExposureId = row.ExposureId,
        ServiceType = Codes.Map<ServiceTypeCode, ServiceView.ServiceTypeValue>(Codes.Parse<ServiceTypeCode>(row.ServiceType)),
        VendorPartyId = row.VendorPartyId,
        VendorName = vendorName,
        Status = Codes.Map<ServiceStatusCode, ServiceView.StatusValue>(Codes.Parse<ServiceStatusCode>(row.Status)),
        Estimate = row.EstimateAmount is { } amount ? new Money(amount, Currency.EUR) : null,
        ScheduledFor = row.ScheduledFor,
        PayeeAccountId = row.PayeeAccountId,
        MaskedIban = row.MaskedIban,
        PayeeVerification = row.PayeeVerification,
        CancelReason = row.CancelReason,
        RequestedAt = row.RequestedAt,
        AcceptedAt = row.AcceptedAt,
        CompletedAt = row.CompletedAt,
        CancelledAt = row.CancelledAt,
        RecordVersion = row.RecordVersion,
    };

    /// <summary>The view of one row for a command result (the claim is read for the restriction flag).</summary>
    public async Task<ServiceView> ViewAsync(ServiceRequestRow row, CancellationToken cancellationToken)
    {
        var insured = await db.Claims.AsNoTracking().Where(c => c.ClaimId == row.ClaimId).Select(c => c.InsuredPartyId).SingleAsync(cancellationToken).ConfigureAwait(false);
        return (await ViewsAsync([row], insured, cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>The estimate must be a positive euro amount (the slice's single currency).</summary>
    public static DomainError? CheckEstimate(Money? estimate) =>
        estimate is null || (estimate.Value.Amount > 0m && estimate.Value.Currency == Currency.EUR && estimate.Value.IsRoundedToMinorUnits)
            ? null
            : DomainError.Of(ModuleCode.CLM, "VALIDATION", "The estimate must be a positive euro amount with at most two decimals.");

    /// <summary>Authority <c>CLM.SERVICE</c> on the estimate (the amount a service may commit); a refusal is CLM-ERR-AUTHORITY.</summary>
    public async Task<DomainError?> CheckAuthorityAsync(Guid serviceId, Money? estimate, CancellationToken cancellationToken)
    {
        if (estimate is null)
        {
            return null;
        }

        var check = await authority.CheckAsync(new AuthorityCheckRequest(
            context.Actor, context.Roles, ClaimsAuthorityTypes.Service,
            new Dictionary<string, DimensionValue>(StringComparer.Ordinal) { [ClaimsAuthorityTypes.AmountDimension] = DimensionValue.Of(ClaimMoney.Eur(estimate.Value.Amount)) },
            new ObjectRef(ModuleCode.CLM, "ServiceRequest", serviceId.ToString("D")), clock.Now), cancellationToken).ConfigureAwait(false);
        context.AuthorityChecks.Add(check);
        return check.Decision == AuthorityDecision.Allow
            ? null
            : DomainError.Of(ModuleCode.CLM, "AUTHORITY", $"{check.Type} on {estimate.Value.Amount:0.00}: {check.ReasonCode}.");
    }

    /// <summary>
    /// The vendor must be a PTY organisation party holding the VENDOR role today (REQ-PTY-096: PTY already demands an AFM before it assigns the role).
    /// Returns the organisation name for the display copy. PTY down or absent fails closed.
    /// </summary>
    public async Task<(string? Name, DomainError? Error)> ResolveVendorAsync(PartyId vendor, CancellationToken cancellationToken)
    {
        if (services.GetService<IPartyPartyService>() is not { } parties || services.GetService<IPartyPartyRoleService>() is not { } roles)
        {
            return (null, DomainError.Of(ModuleCode.CLM, "DEPENDENCY-UNAVAILABLE", "The party service is not available. Try again shortly."));
        }

        try
        {
            var party = (await parties.GetAsync(vendor.Value.ToString("D"), cancellationToken: cancellationToken).ConfigureAwait(false)).Party;
            if (party.PartyType != PartyType.Organisation)
            {
                return (null, Vendor("A vendor must be an organisation party."));
            }

            var held = await roles.QueryAsync(vendor, roleType: "VENDOR", cancellationToken: cancellationToken).ConfigureAwait(false);
            if (held.Items.Count == 0)
            {
                return (null, Vendor("The party does not hold the VENDOR role."));
            }

            var name = party.Names.Select(n => n.OrganisationName ?? n.TradeName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
            return (name ?? vendor.Value.ToString("D"), null);
        }
        catch (DomainException ex) when (ex.Error.Code.Module == ModuleCode.PTY)
        {
            return (null, Vendor("The vendor is not a party of this legal entity."));
        }
    }

    /// <summary>
    /// Links a BIL payee account to the service: the account must belong to the vendor party and carry the claim-payment purpose. Only BIL's account id,
    /// the masked IBAN and the verification status are kept (BIL-09 verifies; BO-CLM-10 refuses to pay an unverified account).
    /// </summary>
    public async Task<(string? Masked, string? Verification, DomainError? Error)> LinkPayeeAsync(PartyId vendor, Guid payeeAccountId, CancellationToken cancellationToken)
    {
        if (services.GetService<IBillingPayeeAccountService>() is not { } payees)
        {
            return (null, null, DomainError.Of(ModuleCode.CLM, "DEPENDENCY-UNAVAILABLE", "The billing service is not available. Try again shortly."));
        }

        try
        {
            var account = await payees.GetAsync(payeeAccountId.ToString("D"), purpose: PayeePurpose, cancellationToken: cancellationToken).ConfigureAwait(false);
            return account.PartyId != vendor
                ? (null, null, Payee("The payee account does not belong to the vendor."))
                : (account.MaskedIban, Codes.Of(account.VerificationStatus), null);
        }
        catch (DomainException ex) when (ex.Error.Code.Module == ModuleCode.BIL)
        {
            return (null, null, Payee("The payee account does not exist for claim payments."));
        }
    }

    public static CommandAuditFacts Facts(ServiceView view, object? before, object after) => new()
    {
        ObjectRef = new ObjectRef(ModuleCode.CLM, "ServiceRequest", view.ServiceId.ToString("D")),
        BusinessKeys = BusinessKeys.Empty.With("claimId", view.ClaimId.Value.ToString()).With("serviceId", view.ServiceId.ToString("D")),
        Changes = AuditDiff.Compute(before, after),
    };
}

/// <summary>Service type codes of <c>clm.service_request.service_type</c>.</summary>
internal enum ServiceTypeCode
{
    Repairer,
    Assessor,
    Tow,
}

/// <summary>Service status codes of <c>clm.service_request.status</c>.</summary>
internal enum ServiceStatusCode
{
    Requested,
    Accepted,
    Completed,
    Cancelled,
}

/// <summary><c>clm.Service.request</c>.</summary>
internal sealed record RequestService(ServiceRequestRequest Request) : ICommand<ServiceRequestResponse>;

internal sealed class RequestServiceValidator : AbstractValidator<RequestService>
{
    public RequestServiceValidator()
    {
        RuleFor(c => c.Request.ServiceType).IsInEnum();
        RuleFor(c => c.Request.VendorPartyId.Value).NotEqual(Guid.Empty);
    }
}

/// <summary>
/// Requests a service from a vendor on an open claim (REQ-CLM-188): the vendor must be a PTY organisation party holding the VENDOR role. The
/// estimate, when given, is checked against authority <c>CLM.SERVICE</c>. Publishes <c>ServiceRequested</c>. The vendor's name is kept as a display
/// copy in <c>clm.vendor_ref</c>; no bank detail is read or stored here.
/// TODO(hardening): the claimant's consent to a named repairer, and a vendor-specific capacity or panel check.
/// </summary>
internal sealed class RequestServiceHandler(
    ClaimsDbContext db, RequestContext context, IClock clock, IEventPublisher events, ClaimProtection protection, ServiceSupport support)
    : ICommandHandler<RequestService, ServiceRequestResponse>
{
    public async Task<Result<ServiceRequestResponse>> HandleAsync(RequestService command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (ServiceSupport.CheckEstimate(request.Estimate) is { } invalid)
        {
            return invalid;
        }

        var legalEntity = protection.Current(context);
        var claim = await ClaimSupport.LoadAsync(db, legalEntity, request.ClaimId, cancellationToken).ConfigureAwait(false);
        if (claim is null)
        {
            return ClaimSupport.NotFound("claim");
        }

        if (claim.Status != ClaimStates.Open)
        {
            return ServiceSupport.State("A service can be requested only on an open claim.");
        }

        if (request.ExposureId is { } exposureId
            && !await db.Exposures.AnyAsync(e => e.ClaimId == claim.ClaimId && e.ExposureId == exposureId, cancellationToken).ConfigureAwait(false))
        {
            return ClaimSupport.NotFound("exposure");
        }

        var (name, vendorError) = await support.ResolveVendorAsync(request.VendorPartyId, cancellationToken).ConfigureAwait(false);
        if (vendorError is not null)
        {
            return vendorError;
        }

        var serviceId = Guid.CreateVersion7();
        if (await support.CheckAuthorityAsync(serviceId, request.Estimate, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            return refused;
        }

        var now = clock.Now;
        var vendorRef = await db.VendorRefs.SingleOrDefaultAsync(v => v.LegalEntityId == legalEntity && v.VendorPartyId == request.VendorPartyId, cancellationToken).ConfigureAwait(false);
        if (vendorRef is null)
        {
            db.VendorRefs.Add(new VendorRefRow
            {
                VendorRefId = Guid.CreateVersion7(), LegalEntityId = legalEntity, Jurisdiction = claim.Jurisdiction, CreatedAt = now, CreatedBy = context.Actor.ToString(),
                VendorPartyId = request.VendorPartyId, VendorName = name!, UpdatedAt = now,
            });
        }
        else if (!string.Equals(vendorRef.VendorName, name, StringComparison.Ordinal))
        {
            vendorRef.VendorName = name!;
            vendorRef.UpdatedAt = now;
            vendorRef.RecordVersion++;
        }

        var row = new ServiceRequestRow
        {
            ServiceId = serviceId,
            LegalEntityId = legalEntity,
            Jurisdiction = claim.Jurisdiction,
            CreatedAt = now,
            CreatedBy = context.Actor.ToString(),
            ClaimId = claim.ClaimId,
            ExposureId = request.ExposureId,
            ServiceType = ServiceSupport.TypeCode(request.ServiceType),
            VendorPartyId = request.VendorPartyId,
            Status = ServiceRequestRow.Requested,
            EstimateAmount = request.Estimate?.Amount,
            EstimateCurrency = request.Estimate is null ? null : "EUR",
            ScheduledFor = request.ScheduledFor,
            RequestedAt = now,
            UpdatedAt = now,
        };
        db.ServiceRequests.Add(row);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        events.Publish(new OutgoingEvent(
            EventDescriptor.From(ServiceRequestedV1.Descriptor), ClaimEvents.AggregateType, claim.ClaimId.Value.ToString(),
            new ServiceRequestedV1 { ServiceId = serviceId, ClaimId = claim.ClaimId, VendorPartyId = request.VendorPartyId, ServiceType = row.ServiceType },
            BusinessKeys.Empty.With("claimId", claim.ClaimId.Value.ToString()).With("serviceId", serviceId.ToString("D")))
        {
            OccurredAt = now,
        });
        var shown = await support.IsRestrictedAsync(claim.InsuredPartyId, cancellationToken).ConfigureAwait(false) ? null : name;
        return new ServiceRequestResponse { Service = ServiceSupport.View(row, shown) };
    }
}

internal sealed class RequestServiceAuditor : ICommandAuditor<RequestService, ServiceRequestResponse>
{
    public CommandAuditFacts Describe(RequestService command, Result<ServiceRequestResponse>? result) =>
        result is { IsSuccess: true } ok
            ? ServiceSupport.Facts(
                ok.Value.Service, null,
                new { serviceType = command.Request.ServiceType.ToString().ToUpperInvariant(), vendorPartyId = ok.Value.Service.VendorPartyId, status = "REQUESTED", estimate = command.Request.Estimate?.Amount })
            : new CommandAuditFacts
            {
                ObjectRef = ObjectRef.For(ModuleCode.CLM, "Claim", command.Request.ClaimId),
                BusinessKeys = BusinessKeys.Empty.With("claimId", command.Request.ClaimId.Value.ToString()),
            };
}

/// <summary><c>clm.Service.update</c>.</summary>
internal sealed record UpdateService(Guid ServiceId, ServiceUpdateRequest Request) : ICommand<ServiceUpdateResponse>;

internal sealed class UpdateServiceValidator : AbstractValidator<UpdateService>
{
    public UpdateServiceValidator()
    {
        RuleFor(c => c.Request.ExpectedRecordVersion).GreaterThanOrEqualTo(1);
        RuleFor(c => c.Request.Status).IsInEnum().When(c => c.Request.Status is not null);
    }
}

/// <summary>
/// Moves a service REQUESTED -> ACCEPTED -> COMPLETED and edits its estimate, schedule or vendor payee account while it is open. A completed or
/// cancelled service no longer changes (CLM-ERR-SERVICE-STATE). A payee account must be the vendor's own BIL account (CLM-ERR-SERVICE-PAYEE); CLM keeps
/// BIL's id, the masked IBAN and the verification status only.
/// </summary>
internal sealed class UpdateServiceHandler(
    ClaimsDbContext db, RequestContext context, IClock clock, ClaimProtection protection, ServiceSupport support)
    : ICommandHandler<UpdateService, ServiceUpdateResponse>
{
    public async Task<Result<ServiceUpdateResponse>> HandleAsync(UpdateService command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (ServiceSupport.CheckEstimate(request.Estimate) is { } invalid)
        {
            return invalid;
        }

        var legalEntity = protection.Current(context);
        var row = await db.ServiceRequests.SingleOrDefaultAsync(s => s.LegalEntityId == legalEntity && s.ServiceId == command.ServiceId, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return ClaimSupport.NotFound("service request");
        }

        if (row.RecordVersion != request.ExpectedRecordVersion)
        {
            return ClaimSupport.Stale(row.RecordVersion);
        }

        if (row.Status is ServiceRequestRow.Completed or ServiceRequestRow.Cancelled)
        {
            return ServiceSupport.State($"The service request is {row.Status.ToLowerInvariant()} and no longer changes.");
        }

        var now = clock.Now;
        if (request.Status is { } target)
        {
            var next = Codes.Of(target);
            var allowed = (row.Status, next) is (ServiceRequestRow.Requested, ServiceRequestRow.Accepted) or (ServiceRequestRow.Accepted, ServiceRequestRow.Completed);
            if (!allowed)
            {
                return ServiceSupport.State($"A service request that is {row.Status.ToLowerInvariant()} cannot move to {next.ToLowerInvariant()}.");
            }

            row.Status = next;
            if (next == ServiceRequestRow.Accepted)
            {
                row.AcceptedAt = now;
            }
            else
            {
                row.CompletedAt = now;
            }
        }

        if (request.Estimate is { } estimate)
        {
            if (await support.CheckAuthorityAsync(row.ServiceId, estimate, cancellationToken).ConfigureAwait(false) is { } refused)
            {
                return refused;
            }

            row.EstimateAmount = estimate.Amount;
            row.EstimateCurrency = "EUR";
        }

        if (request.ScheduledFor is { } scheduled)
        {
            row.ScheduledFor = scheduled;
        }

        if (request.PayeeAccountId is { } payeeAccountId)
        {
            var (masked, verification, error) = await support.LinkPayeeAsync(row.VendorPartyId, payeeAccountId, cancellationToken).ConfigureAwait(false);
            if (error is not null)
            {
                return error;
            }

            row.PayeeAccountId = payeeAccountId;
            row.MaskedIban = masked;
            row.PayeeVerification = verification;
            var vendorRef = await db.VendorRefs.SingleOrDefaultAsync(v => v.LegalEntityId == legalEntity && v.VendorPartyId == row.VendorPartyId, cancellationToken).ConfigureAwait(false);
            if (vendorRef is not null)
            {
                vendorRef.PayeeAccountId = payeeAccountId;
                vendorRef.UpdatedAt = now;
                vendorRef.RecordVersion++;
            }
        }

        row.UpdatedAt = now;
        row.RecordVersion++;
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ClaimSupport.Stale();
        }

        return new ServiceUpdateResponse { Service = await support.ViewAsync(row, cancellationToken).ConfigureAwait(false) };
    }
}

internal sealed class UpdateServiceAuditor : ICommandAuditor<UpdateService, ServiceUpdateResponse>
{
    public CommandAuditFacts Describe(UpdateService command, Result<ServiceUpdateResponse>? result) =>
        result is { IsSuccess: true } ok
            ? ServiceSupport.Facts(
                ok.Value.Service, new { recordVersion = command.Request.ExpectedRecordVersion },
                new { status = ok.Value.Service.Status.ToString().ToUpperInvariant(), estimate = ok.Value.Service.Estimate?.Amount, payeeAccountId = ok.Value.Service.PayeeAccountId, recordVersion = ok.Value.Service.RecordVersion })
            : new CommandAuditFacts
            {
                ObjectRef = new ObjectRef(ModuleCode.CLM, "ServiceRequest", command.ServiceId.ToString("D")),
                BusinessKeys = BusinessKeys.Empty.With("serviceId", command.ServiceId.ToString("D")),
            };
}

/// <summary><c>clm.Service.cancel</c>.</summary>
internal sealed record CancelService(ServiceCancelRequest Request) : ICommand<ServiceCancelResponse>;

internal sealed class CancelServiceValidator : AbstractValidator<CancelService>
{
    public CancelServiceValidator()
    {
        RuleFor(c => c.Request.ExpectedRecordVersion).GreaterThanOrEqualTo(1);
        RuleFor(c => c.Request.ReasonCode).NotEmpty().Matches("^[A-Z][A-Z0-9_]{0,63}$").WithErrorCode("CODE");
    }
}

/// <summary>
/// Cancels a service request that is requested or accepted; a completed service cannot be cancelled (CLM-ERR-SERVICE-STATE). Cancelling a cancelled
/// request returns it unchanged.
/// </summary>
internal sealed class CancelServiceHandler(ClaimsDbContext db, RequestContext context, IClock clock, ClaimProtection protection, ServiceSupport support)
    : ICommandHandler<CancelService, ServiceCancelResponse>
{
    public async Task<Result<ServiceCancelResponse>> HandleAsync(CancelService command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var row = await db.ServiceRequests.SingleOrDefaultAsync(s => s.LegalEntityId == protection.Current(context) && s.ServiceId == request.ServiceId, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return ClaimSupport.NotFound("service request");
        }

        if (row.Status == ServiceRequestRow.Cancelled)
        {
            return new ServiceCancelResponse { Service = await support.ViewAsync(row, cancellationToken).ConfigureAwait(false) };
        }

        if (row.Status == ServiceRequestRow.Completed)
        {
            return ServiceSupport.State("A completed service cannot be cancelled.");
        }

        if (row.RecordVersion != request.ExpectedRecordVersion)
        {
            return ClaimSupport.Stale(row.RecordVersion);
        }

        var now = clock.Now;
        row.Status = ServiceRequestRow.Cancelled;
        row.CancelReason = request.ReasonCode;
        row.CancelledAt = now;
        row.UpdatedAt = now;
        row.RecordVersion++;
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ClaimSupport.Stale();
        }

        return new ServiceCancelResponse { Service = await support.ViewAsync(row, cancellationToken).ConfigureAwait(false) };
    }
}

internal sealed class CancelServiceAuditor : ICommandAuditor<CancelService, ServiceCancelResponse>
{
    public CommandAuditFacts Describe(CancelService command, Result<ServiceCancelResponse>? result) =>
        result is { IsSuccess: true } ok
            ? ServiceSupport.Facts(ok.Value.Service, new { status = "OPEN" }, new { status = "CANCELLED", reasonCode = command.Request.ReasonCode })
            : new CommandAuditFacts
            {
                ObjectRef = new ObjectRef(ModuleCode.CLM, "ServiceRequest", command.Request.ServiceId.ToString("D")),
                BusinessKeys = BusinessKeys.Empty.With("serviceId", command.Request.ServiceId.ToString("D")),
            };
}
