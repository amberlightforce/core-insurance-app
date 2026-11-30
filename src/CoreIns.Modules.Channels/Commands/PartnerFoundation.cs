using System.Text.Json;
using System.Text.RegularExpressions;
using CoreIns.Modules.Channels.Contracts.Api;
using CoreIns.Modules.Channels.Domain;
using CoreIns.Modules.Channels.Persistence;
using CoreIns.Modules.Channels.Services;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Channels.Commands;

/// <summary>Mapping, errors and access rules shared by the partner API foundation commands (BO-CHN-08).</summary>
internal static partial class PartnerSupport
{
    /// <summary>The webhook event types a client can subscribe to. TODO(hardening): claim and invoice events once a policy reference is on their envelope (partner book filter).</summary>
    public static readonly string[] SupportedEventTypes = ["pol.RenewalOffered"];

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$")]
    public static partial Regex CodePattern();

    [GeneratedRegex("^[0-9a-f]{64}$")]
    public static partial Regex ThumbprintPattern();

    public static DomainError NotFound() => DomainError.Of(ModuleCode.CHN, "NOT-FOUND", "Not found.");

    public static DomainError WrongState(string what) => DomainError.Of(ModuleCode.CHN, "WRONG-STATE", what);

    public static DomainError Taken(string what) => DomainError.Of(ModuleCode.CHN, "CODE-TAKEN", what);

    public static TEnum Pascal<TEnum>(string value) where TEnum : struct, Enum =>
        Enum.Parse<TEnum>(string.Concat(value.Split('_').Select(w => char.ToUpperInvariant(w[0]) + w[1..].ToLowerInvariant())));

    public static ApiProduct ToView(ApiProductRow r) => new()
    {
        ProductId = r.ProductId, Code = r.Code, Name = r.Name, Description = r.Description, Version = r.Version, Scopes = r.Scopes, RateLimitPerMinute = r.RateLimitPerMinute,
        State = Pascal<ApiProduct.StateValue>(r.State), CreatedAt = r.CreatedAt, UpdatedAt = r.UpdatedAt,
    };

    public static Partner ToView(PartnerRow r) => new()
    {
        PartnerId = r.PartnerId, PartnerCode = r.PartnerCode, LegalName = r.LegalName, CountryCode = r.CountryCode, ProducerCodes = r.ProducerCodes, ContactEmail = r.ContactEmail,
        State = Pascal<Partner.StateValue>(r.State), CreatedAt = r.CreatedAt,
    };

    public static PartnerClient ToView(ClientRow r) => new()
    {
        ClientId = r.ClientId, PartnerId = r.PartnerId, Name = r.Name, ActorSubject = r.ActorSubject, CertificateThumbprint = r.CertificateThumbprint, ProductIds = r.ProductIds,
        State = Pascal<PartnerClient.StateValue>(r.State), StateReason = r.StateReason, CreatedAt = r.CreatedAt, UpdatedAt = r.UpdatedAt,
    };

    public static Contracts.Api.WebhookSubscription ToView(WebhookSubscriptionRow r) => new()
    {
        SubscriptionId = r.SubscriptionId, ClientId = r.ClientId, Endpoint = r.Endpoint, EventTypes = r.EventTypes,
        State = Pascal<Contracts.Api.WebhookSubscription.StateValue>(r.State), VerifiedAt = r.VerifiedAt, CreatedAt = r.CreatedAt,
    };

    public static Contracts.Api.WebhookDelivery ToView(WebhookDeliveryRow r) => new()
    {
        DeliveryId = new DeliveryId(r.DeliveryId), SubscriptionId = r.SubscriptionId, EventId = r.EventId, EventType = r.EventType,
        State = Pascal<Contracts.Api.WebhookDelivery.StateValue>(r.State), Attempts = r.Attempts, LastStatusCode = r.LastStatusCode, LastError = r.LastError,
        NextAttemptAt = r.NextAttemptAt, DeliveredAt = r.DeliveredAt, CreatedAt = r.CreatedAt,
    };
}

/// <summary>
/// Who may work on a client's resources: staff and platform roles on any client; a partner caller only on the client its own token belongs to (the
/// client must be approved, so a suspended client loses webhook management too).
/// </summary>
internal sealed class PartnerAdminAccess(RequestContext context, PartnerScope partners)
{
    public bool IsStaff => PortalScope.IsStaff(context);

    public Task<PartnerCaller?> CallerAsync(CancellationToken cancellationToken) => partners.ResolveAsync(cancellationToken);

    public async Task<bool> MayUseAsync(Guid clientId, CancellationToken cancellationToken) =>
        IsStaff || (await partners.ResolveAsync(cancellationToken).ConfigureAwait(false) is { } caller && caller.ClientId == clientId);
}

// ---- chn.ApiProduct.* ---------------------------------------------------------------------------------------------------------------

internal sealed record CreateApiProduct(ApiProductCreateRequest Request) : ICommand<ApiProductCreateResponse>;

internal sealed class CreateApiProductValidator : AbstractValidator<CreateApiProduct>
{
    public CreateApiProductValidator()
    {
        RuleFor(c => c.Request.Code).NotEmpty().Matches(PartnerSupport.CodePattern());
        RuleFor(c => c.Request.Name).NotEmpty().MaximumLength(200);
        RuleFor(c => c.Request.Description).MaximumLength(1000);
        RuleFor(c => c.Request.Version).Matches("^v[0-9]{1,3}$").When(c => c.Request.Version is not null);
        RuleFor(c => c.Request.Scopes).NotEmpty().Must(s => s.Count <= 50 && s.All(x => PartnerSupport.CodePattern().IsMatch(x)));
        RuleFor(c => c.Request.RateLimitPerMinute).InclusiveBetween(1, 100000);
    }
}

/// <summary><c>chn.ApiProduct.create</c>: a DRAFT product; code and version are unique.</summary>
internal sealed class CreateApiProductHandler(ChannelsDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock) : ICommandHandler<CreateApiProduct, ApiProductCreateResponse>
{
    public async Task<Result<ApiProductCreateResponse>> HandleAsync(CreateApiProduct command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var entity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var version = request.Version ?? "v1";
        if (await db.ApiProducts.AnyAsync(p => p.LegalEntityId == entity && p.Code == request.Code && p.Version == version, cancellationToken).ConfigureAwait(false))
        {
            return PartnerSupport.Taken("An API product with this code and version exists.");
        }

        var now = clock.Now;
        var row = new ApiProductRow
        {
            ProductId = Guid.CreateVersion7(), LegalEntityId = entity, Code = request.Code, Name = request.Name.Trim(), Description = request.Description, Version = version,
            Scopes = [.. request.Scopes.Distinct(StringComparer.Ordinal)], RateLimitPerMinute = request.RateLimitPerMinute, State = ApiProductStates.Draft,
            CreatedBy = context.Actor.ToString(), CreatedAt = now, UpdatedAt = now,
        };
        db.ApiProducts.Add(row);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            return PartnerSupport.Taken("An API product with this code and version exists.");
        }

        return new ApiProductCreateResponse { Product = PartnerSupport.ToView(row) };
    }
}

/// <summary>Lifecycle step of a product: from one of the allowed states to the target; repeating the target is a no-op.</summary>
internal sealed class ApiProductTransition(ChannelsDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock)
{
    public async Task<Result<ApiProduct>> RunAsync(Guid productId, string target, string[] from, CancellationToken cancellationToken)
    {
        var entity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var row = await db.ApiProducts.SingleOrDefaultAsync(p => p.LegalEntityId == entity && p.ProductId == productId, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return PartnerSupport.NotFound();
        }

        if (row.State == target)
        {
            return PartnerSupport.ToView(row);
        }

        if (!from.Contains(row.State, StringComparer.Ordinal))
        {
            return PartnerSupport.WrongState($"A {row.State} product cannot become {target}.");
        }

        row.State = target;
        row.UpdatedAt = clock.Now;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return PartnerSupport.ToView(row);
    }
}

internal sealed record PublishApiProduct(ApiProductPublishRequest Request) : ICommand<ApiProductPublishResponse>;

internal sealed class PublishApiProductHandler(ApiProductTransition transition) : ICommandHandler<PublishApiProduct, ApiProductPublishResponse>
{
    public async Task<Result<ApiProductPublishResponse>> HandleAsync(PublishApiProduct command, CancellationToken cancellationToken)
    {
        var result = await transition.RunAsync(command.Request.ProductId, ApiProductStates.Published, [ApiProductStates.Draft], cancellationToken).ConfigureAwait(false);
        return result.IsFailure ? result.Error! : new ApiProductPublishResponse { Product = result.Value };
    }
}

internal sealed record DeprecateApiProduct(ApiProductDeprecateRequest Request) : ICommand<ApiProductDeprecateResponse>;

internal sealed class DeprecateApiProductHandler(ApiProductTransition transition) : ICommandHandler<DeprecateApiProduct, ApiProductDeprecateResponse>
{
    public async Task<Result<ApiProductDeprecateResponse>> HandleAsync(DeprecateApiProduct command, CancellationToken cancellationToken)
    {
        var result = await transition.RunAsync(command.Request.ProductId, ApiProductStates.Deprecated, [ApiProductStates.Published], cancellationToken).ConfigureAwait(false);
        return result.IsFailure ? result.Error! : new ApiProductDeprecateResponse { Product = result.Value };
    }
}

internal sealed record RetireApiProduct(ApiProductRetireRequest Request) : ICommand<ApiProductRetireResponse>;

internal sealed class RetireApiProductHandler(ApiProductTransition transition) : ICommandHandler<RetireApiProduct, ApiProductRetireResponse>
{
    public async Task<Result<ApiProductRetireResponse>> HandleAsync(RetireApiProduct command, CancellationToken cancellationToken)
    {
        var result = await transition.RunAsync(command.Request.ProductId, ApiProductStates.Retired, [ApiProductStates.Draft, ApiProductStates.Deprecated], cancellationToken).ConfigureAwait(false);
        return result.IsFailure ? result.Error! : new ApiProductRetireResponse { Product = result.Value };
    }
}

// ---- chn.Partner.register -----------------------------------------------------------------------------------------------------------

internal sealed record RegisterPartner(PartnerRegisterRequest Request) : ICommand<PartnerRegisterResponse>;

internal sealed class RegisterPartnerValidator : AbstractValidator<RegisterPartner>
{
    public RegisterPartnerValidator()
    {
        RuleFor(c => c.Request.PartnerCode).NotEmpty().Matches(PartnerSupport.CodePattern());
        RuleFor(c => c.Request.LegalName).NotEmpty().MaximumLength(200);
        RuleFor(c => c.Request.CountryCode).Matches("^[A-Z]{2}$");
        RuleFor(c => c.Request.ProducerCodes).NotEmpty().Must(p => p.Count <= 50 && p.All(x => PartnerSupport.CodePattern().IsMatch(x)));
        RuleFor(c => c.Request.ContactEmail).MaximumLength(200).Must(e => e is null || (e.Contains('@', StringComparison.Ordinal) && !e.Any(char.IsWhiteSpace))).When(c => c.Request.ContactEmail is not null);
    }
}

/// <summary>
/// <c>chn.Partner.register</c>: onboards a partner organisation with the producer codes it may act for. TODO(hardening): check the codes against the PTY
/// producer directory and the onboarding checklist (licence, GDPR agreement) once those contracts exist.
/// </summary>
internal sealed class RegisterPartnerHandler(ChannelsDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock) : ICommandHandler<RegisterPartner, PartnerRegisterResponse>
{
    public async Task<Result<PartnerRegisterResponse>> HandleAsync(RegisterPartner command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var entity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        if (await db.Partners.AnyAsync(p => p.LegalEntityId == entity && p.PartnerCode == request.PartnerCode, cancellationToken).ConfigureAwait(false))
        {
            return PartnerSupport.Taken("A partner with this code exists.");
        }

        var row = new PartnerRow
        {
            PartnerId = Guid.CreateVersion7(), LegalEntityId = entity, PartnerCode = request.PartnerCode, LegalName = request.LegalName.Trim(), CountryCode = request.CountryCode,
            ProducerCodes = [.. request.ProducerCodes.Distinct(StringComparer.Ordinal)], ContactEmail = request.ContactEmail, State = PartnerStates.Active,
            CreatedBy = context.Actor.ToString(), CreatedAt = clock.Now,
        };
        db.Partners.Add(row);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            return PartnerSupport.Taken("A partner with this code exists.");
        }

        return new PartnerRegisterResponse { Partner = PartnerSupport.ToView(row) };
    }
}

// ---- chn.Client.* -------------------------------------------------------------------------------------------------------------------

internal sealed record RequestClient(ClientRequestRequest Request) : ICommand<ClientRequestResponse>;

internal sealed class RequestClientValidator : AbstractValidator<RequestClient>
{
    public RequestClientValidator()
    {
        RuleFor(c => c.Request.PartnerId).NotEqual(Guid.Empty);
        RuleFor(c => c.Request.Name).NotEmpty().MaximumLength(200);
        RuleFor(c => c.Request.ActorSubject).NotEmpty().MaximumLength(200).Must(s => s.Trim() == s && !s.Any(char.IsControl));
        RuleFor(c => c.Request.ProductIds).NotEmpty().Must(p => p.Count <= 50);
    }
}

/// <summary>
/// <c>chn.Client.request</c>: a REQUESTED client. The platform issues and validates the token (D-ARC-03); CHN records the token subject and the SHA-256
/// thumbprint of the client certificate the token is bound to, and the products the client wants.
/// </summary>
internal sealed class RequestClientHandler(ChannelsDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock) : ICommandHandler<RequestClient, ClientRequestResponse>
{
    public async Task<Result<ClientRequestResponse>> HandleAsync(RequestClient command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var entity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var thumbprint = request.CertificateThumbprint.Trim().Replace(":", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
        if (!PartnerSupport.ThumbprintPattern().IsMatch(thumbprint))
        {
            return DomainError.Of(ModuleCode.CHN, "CERTIFICATE-INVALID", "The certificate thumbprint must be a SHA-256 value (64 hex characters).");
        }

        var partner = await db.Partners.AsNoTracking().SingleOrDefaultAsync(p => p.LegalEntityId == entity && p.PartnerId == request.PartnerId, cancellationToken).ConfigureAwait(false);
        if (partner is null)
        {
            return PartnerSupport.NotFound();
        }

        if (partner.State != PartnerStates.Active)
        {
            return PartnerSupport.WrongState("The partner is not active.");
        }

        var productIds = request.ProductIds.Distinct().ToArray();
        var found = await db.ApiProducts.AsNoTracking().CountAsync(p => p.LegalEntityId == entity && productIds.Contains(p.ProductId) && p.State != ApiProductStates.Retired, cancellationToken).ConfigureAwait(false);
        if (found != productIds.Length)
        {
            return PartnerSupport.NotFound();
        }

        if (await db.Clients.AnyAsync(c => c.LegalEntityId == entity && c.ActorSubject == request.ActorSubject && c.State != ClientStates.Revoked, cancellationToken).ConfigureAwait(false))
        {
            return PartnerSupport.Taken("A live client already uses this token subject.");
        }

        var now = clock.Now;
        var row = new ClientRow
        {
            ClientId = Guid.CreateVersion7(), LegalEntityId = entity, PartnerId = partner.PartnerId, Name = request.Name.Trim(), ActorSubject = request.ActorSubject,
            CertificateThumbprint = thumbprint, ProductIds = productIds, State = ClientStates.Requested, RequestedBy = context.Actor.ToString(), CreatedAt = now, UpdatedAt = now,
        };
        db.Clients.Add(row);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            return PartnerSupport.Taken("A live client already uses this token subject.");
        }

        return new ClientRequestResponse { Client = PartnerSupport.ToView(row) };
    }
}

/// <summary>Lifecycle step of a client; repeating the target state is a no-op.</summary>
internal sealed class ClientTransition(ChannelsDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock)
{
    public async Task<Result<PartnerClient>> RunAsync(Guid clientId, string target, string[] from, string? reason, bool separateApprover, CancellationToken cancellationToken)
    {
        var entity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var row = await db.Clients.SingleOrDefaultAsync(c => c.LegalEntityId == entity && c.ClientId == clientId, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return PartnerSupport.NotFound();
        }

        if (row.State == target)
        {
            return PartnerSupport.ToView(row);
        }

        if (!from.Contains(row.State, StringComparer.Ordinal))
        {
            return PartnerSupport.WrongState($"A {row.State} client cannot become {target}.");
        }

        var actor = context.Actor.ToString();
        if (separateApprover && row.State == ClientStates.Requested && string.Equals(row.RequestedBy, actor, StringComparison.Ordinal))
        {
            return DomainError.Of(ModuleCode.CHN, "SELF-APPROVAL", "The person who requested the client cannot approve it.");
        }

        row.State = target;
        row.StateReason = reason?.Trim();
        row.DecidedBy = actor;
        row.UpdatedAt = clock.Now;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return PartnerSupport.ToView(row);
    }
}

internal sealed record ApproveClient(ClientApproveRequest Request) : ICommand<ClientApproveResponse>;

/// <summary><c>chn.Client.approve</c>: REQUESTED (by a different person) or SUSPENDED (reinstated) becomes APPROVED.</summary>
internal sealed class ApproveClientHandler(ClientTransition transition) : ICommandHandler<ApproveClient, ClientApproveResponse>
{
    public async Task<Result<ClientApproveResponse>> HandleAsync(ApproveClient command, CancellationToken cancellationToken)
    {
        var result = await transition.RunAsync(command.Request.ClientId, ClientStates.Approved, [ClientStates.Requested, ClientStates.Suspended], null, true, cancellationToken).ConfigureAwait(false);
        return result.IsFailure ? result.Error! : new ClientApproveResponse { Client = result.Value };
    }
}

internal sealed record SuspendClient(ClientSuspendRequest Request) : ICommand<ClientSuspendResponse>;

internal sealed class SuspendClientValidator : AbstractValidator<SuspendClient>
{
    public SuspendClientValidator() => RuleFor(c => c.Request.Reason).NotEmpty().MaximumLength(500);
}

/// <summary><c>chn.Client.suspend</c>: an APPROVED client is refused everywhere (partner scope, webhook management, deliveries pause) until it is approved again.</summary>
internal sealed class SuspendClientHandler(ClientTransition transition) : ICommandHandler<SuspendClient, ClientSuspendResponse>
{
    public async Task<Result<ClientSuspendResponse>> HandleAsync(SuspendClient command, CancellationToken cancellationToken)
    {
        var result = await transition.RunAsync(command.Request.ClientId, ClientStates.Suspended, [ClientStates.Approved], command.Request.Reason, false, cancellationToken).ConfigureAwait(false);
        return result.IsFailure ? result.Error! : new ClientSuspendResponse { Client = result.Value };
    }
}

internal sealed record RevokeClient(ClientRevokeRequest Request) : ICommand<ClientRevokeResponse>;

internal sealed class RevokeClientValidator : AbstractValidator<RevokeClient>
{
    public RevokeClientValidator() => RuleFor(c => c.Request.Reason).NotEmpty().MaximumLength(500);
}

/// <summary><c>chn.Client.revoke</c>: final; the token subject can be used by a new client afterwards.</summary>
internal sealed class RevokeClientHandler(ClientTransition transition) : ICommandHandler<RevokeClient, ClientRevokeResponse>
{
    public async Task<Result<ClientRevokeResponse>> HandleAsync(RevokeClient command, CancellationToken cancellationToken)
    {
        var result = await transition.RunAsync(command.Request.ClientId, ClientStates.Revoked, [ClientStates.Requested, ClientStates.Approved, ClientStates.Suspended], command.Request.Reason, false, cancellationToken).ConfigureAwait(false);
        return result.IsFailure ? result.Error! : new ClientRevokeResponse { Client = result.Value };
    }
}

// ---- chn.Webhook.* ------------------------------------------------------------------------------------------------------------------

internal sealed record SubscribeWebhook(WebhookSubscribeRequest Request) : ICommand<WebhookSubscribeResponse>;

internal sealed class SubscribeWebhookValidator : AbstractValidator<SubscribeWebhook>
{
    public SubscribeWebhookValidator()
    {
        RuleFor(c => c.Request.ClientId).NotEqual(Guid.Empty);
        RuleFor(c => c.Request.Endpoint).NotEmpty().MaximumLength(500);
        RuleFor(c => c.Request.EventTypes).NotEmpty().Must(t => t.All(x => PartnerSupport.SupportedEventTypes.Contains(x, StringComparer.Ordinal)))
            .WithMessage("Unsupported event type. Supported: " + string.Join(", ", PartnerSupport.SupportedEventTypes));
    }
}

/// <summary>
/// <c>chn.Webhook.subscribe</c>: registers an HTTPS endpoint for an approved client and returns the signing secret once. The subscription starts
/// PENDING_VERIFICATION; no event is sent before <c>chn.Webhook.verify</c> succeeds.
/// </summary>
internal sealed class SubscribeWebhookHandler(ChannelsDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock, PartnerAdminAccess access, WebhookSecretProtector secrets)
    : ICommandHandler<SubscribeWebhook, WebhookSubscribeResponse>
{
    public async Task<Result<WebhookSubscribeResponse>> HandleAsync(SubscribeWebhook command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var entity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        if (!await access.MayUseAsync(request.ClientId, cancellationToken).ConfigureAwait(false))
        {
            return PartnerSupport.NotFound();
        }

        var client = await db.Clients.AsNoTracking().SingleOrDefaultAsync(c => c.LegalEntityId == entity && c.ClientId == request.ClientId, cancellationToken).ConfigureAwait(false);
        if (client is null)
        {
            return PartnerSupport.NotFound();
        }

        if (client.State != ClientStates.Approved)
        {
            return PartnerSupport.WrongState("The client is not approved.");
        }

        if (!WebhookEndpoint.IsAcceptable(request.Endpoint, out var uri) || uri is null)
        {
            return DomainError.Of(ModuleCode.CHN, "ENDPOINT-NOT-HTTPS", "The webhook endpoint must be an https address on a public host.");
        }

        var plainSecret = WebhookSigner.NewSecret();
        var subscriptionId = Guid.CreateVersion7();
        var row = new WebhookSubscriptionRow
        {
            SubscriptionId = subscriptionId, LegalEntityId = entity, ClientId = client.ClientId, Endpoint = uri.AbsoluteUri, EventTypes = [.. request.EventTypes.Distinct(StringComparer.Ordinal)],
            Secret = await secrets.ProtectAsync(entity, subscriptionId, plainSecret, cancellationToken).ConfigureAwait(false), State = WebhookSubscriptionStates.PendingVerification, CreatedAt = clock.Now,
        };
        db.WebhookSubscriptions.Add(row);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new WebhookSubscribeResponse { Subscription = PartnerSupport.ToView(row), SigningSecret = plainSecret };
    }
}

internal sealed record VerifyWebhook(WebhookVerifyRequest Request) : ICommand<WebhookVerifyResponse>;

/// <summary><c>chn.Webhook.verify</c>: sends a signed <c>webhook.ping</c>; a 2xx answer proves the endpoint and the secret, and the subscription becomes ACTIVE.</summary>
internal sealed class VerifyWebhookHandler(ChannelsDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock, PartnerAdminAccess access, WebhookSender sender)
    : ICommandHandler<VerifyWebhook, WebhookVerifyResponse>
{
    public async Task<Result<WebhookVerifyResponse>> HandleAsync(VerifyWebhook command, CancellationToken cancellationToken)
    {
        var entity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var row = await db.WebhookSubscriptions.SingleOrDefaultAsync(s => s.LegalEntityId == entity && s.SubscriptionId == command.Request.SubscriptionId, cancellationToken).ConfigureAwait(false);
        if (row is null || !await access.MayUseAsync(row.ClientId, cancellationToken).ConfigureAwait(false))
        {
            return PartnerSupport.NotFound();
        }

        if (row.State == WebhookSubscriptionStates.Paused)
        {
            return PartnerSupport.WrongState("A paused subscription must be resumed first.");
        }

        var body = JsonSerializer.Serialize(new { type = "webhook.ping", subscriptionId = row.SubscriptionId });
        var result = await sender.SendAsync(row, Guid.CreateVersion7(), Guid.CreateVersion7(), "webhook.ping", body, cancellationToken).ConfigureAwait(false);
        if (!result.Success)
        {
            return DomainError.Of(ModuleCode.CHN, "VERIFY-FAILED", "The endpoint did not answer the verification ping with a 2xx status.");
        }

        row.State = WebhookSubscriptionStates.Active;
        row.VerifiedAt ??= clock.Now;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new WebhookVerifyResponse { Subscription = PartnerSupport.ToView(row) };
    }
}

internal sealed record PauseWebhook(WebhookPauseRequest Request) : ICommand<WebhookPauseResponse>;

/// <summary><c>chn.Webhook.pause</c>: ACTIVE becomes PAUSED (queued deliveries wait) and <c>paused: false</c> resumes. An unverified subscription cannot be resumed.</summary>
internal sealed class PauseWebhookHandler(ChannelsDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, PartnerAdminAccess access) : ICommandHandler<PauseWebhook, WebhookPauseResponse>
{
    public async Task<Result<WebhookPauseResponse>> HandleAsync(PauseWebhook command, CancellationToken cancellationToken)
    {
        var entity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var row = await db.WebhookSubscriptions.SingleOrDefaultAsync(s => s.LegalEntityId == entity && s.SubscriptionId == command.Request.SubscriptionId, cancellationToken).ConfigureAwait(false);
        if (row is null || !await access.MayUseAsync(row.ClientId, cancellationToken).ConfigureAwait(false))
        {
            return PartnerSupport.NotFound();
        }

        var pause = command.Request.Paused ?? true;
        var target = pause ? WebhookSubscriptionStates.Paused : WebhookSubscriptionStates.Active;
        if (row.State != target)
        {
            if (row.State == WebhookSubscriptionStates.PendingVerification || (!pause && row.VerifiedAt is null))
            {
                return PartnerSupport.WrongState("The subscription is not verified yet.");
            }

            row.State = target;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return new WebhookPauseResponse { Subscription = PartnerSupport.ToView(row) };
    }
}

internal sealed record ReplayWebhook(WebhookReplayRequest Request) : ICommand<WebhookReplayResponse>;

/// <summary>
/// <c>chn.Webhook.replay</c>: queues the delivery again, with the same delivery and event id so the receiver can deduplicate. Idempotent: a delivery
/// that is already waiting is returned unchanged.
/// </summary>
internal sealed class ReplayWebhookHandler(ChannelsDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock, PartnerAdminAccess access) : ICommandHandler<ReplayWebhook, WebhookReplayResponse>
{
    public async Task<Result<WebhookReplayResponse>> HandleAsync(ReplayWebhook command, CancellationToken cancellationToken)
    {
        var entity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var id = command.Request.DeliveryId.Value;
        var delivery = await db.WebhookDeliveries.SingleOrDefaultAsync(d => d.LegalEntityId == entity && d.DeliveryId == id, cancellationToken).ConfigureAwait(false);
        var subscription = delivery is null
            ? null
            : await db.WebhookSubscriptions.AsNoTracking().SingleOrDefaultAsync(s => s.SubscriptionId == delivery.SubscriptionId, cancellationToken).ConfigureAwait(false);
        if (delivery is null || subscription is null || !await access.MayUseAsync(subscription.ClientId, cancellationToken).ConfigureAwait(false))
        {
            return PartnerSupport.NotFound();
        }

        if (delivery.State is WebhookDeliveryStates.Delivered or WebhookDeliveryStates.Dead or WebhookDeliveryStates.Failed)
        {
            delivery.State = WebhookDeliveryStates.Pending;
            delivery.Attempts = 0;
            delivery.LastError = null;
            delivery.LastStatusCode = null;
            delivery.NextAttemptAt = clock.Now;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return new WebhookReplayResponse { Delivery = PartnerSupport.ToView(delivery) };
    }
}
