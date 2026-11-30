using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;

namespace CoreIns.Modules.Channels.Domain;

/// <summary>States of an API product (REQ-CHN-215).</summary>
internal static class ApiProductStates
{
    public const string Draft = "DRAFT";
    public const string Published = "PUBLISHED";
    public const string Deprecated = "DEPRECATED";
    public const string Retired = "RETIRED";

    public static readonly string[] All = [Draft, Published, Deprecated, Retired];
}

/// <summary>States of a partner.</summary>
internal static class PartnerStates
{
    public const string Active = "ACTIVE";
    public const string Suspended = "SUSPENDED";

    public static readonly string[] All = [Active, Suspended];
}

/// <summary>States of an API client.</summary>
internal static class ClientStates
{
    public const string Requested = "REQUESTED";
    public const string Approved = "APPROVED";
    public const string Suspended = "SUSPENDED";
    public const string Revoked = "REVOKED";

    public static readonly string[] All = [Requested, Approved, Suspended, Revoked];
}

/// <summary>States of a webhook subscription.</summary>
internal static class WebhookSubscriptionStates
{
    public const string PendingVerification = "PENDING_VERIFICATION";
    public const string Active = "ACTIVE";
    public const string Paused = "PAUSED";

    public static readonly string[] All = [PendingVerification, Active, Paused];
}

/// <summary>States of a webhook delivery.</summary>
internal static class WebhookDeliveryStates
{
    public const string Pending = "PENDING";
    public const string Delivered = "DELIVERED";
    public const string Failed = "FAILED";
    public const string Dead = "DEAD";

    public static readonly string[] All = [Pending, Delivered, Failed, Dead];
}

/// <summary>A partner API product: scopes and a rate limit, published to clients.</summary>
internal sealed class ApiProductRow
{
    public Guid ProductId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public string Code { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string? Description { get; set; }

    public string Version { get; set; } = "v1";

    public string[] Scopes { get; set; } = [];

    public int RateLimitPerMinute { get; set; }

    public string State { get; set; } = ApiProductStates.Draft;

    public string CreatedBy { get; set; } = string.Empty;

    public Instant CreatedAt { get; set; }

    public Instant UpdatedAt { get; set; }
}

/// <summary>A partner organisation and the producer codes it may act for (replaces the interim configuration map of BO-CHN-07).</summary>
internal sealed class PartnerRow
{
    public Guid PartnerId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public string PartnerCode { get; set; } = string.Empty;

    public string LegalName { get; set; } = string.Empty;

    public string CountryCode { get; set; } = string.Empty;

    public string[] ProducerCodes { get; set; } = [];

    public string? ContactEmail { get; set; }

    public string State { get; set; } = PartnerStates.Active;

    public string CreatedBy { get; set; } = string.Empty;

    public Instant CreatedAt { get; set; }
}

/// <summary>
/// An API client of a partner. The platform (PLT) issues and validates the tokens (D-ARC-03: no own token service); CHN records the
/// identity subject the token carries and the certificate thumbprint the client is bound to.
/// </summary>
internal sealed class ClientRow
{
    public Guid ClientId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public Guid PartnerId { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>The actor id the client's token carries (<c>RequestContext.Actor.Id</c>).</summary>
    public string ActorSubject { get; set; } = string.Empty;

    /// <summary>Lower-case hex SHA-256 of the client certificate the token is bound to.</summary>
    public string CertificateThumbprint { get; set; } = string.Empty;

    public Guid[] ProductIds { get; set; } = [];

    public string State { get; set; } = ClientStates.Requested;

    public string? StateReason { get; set; }

    public string RequestedBy { get; set; } = string.Empty;

    public string? DecidedBy { get; set; }

    public Instant CreatedAt { get; set; }

    public Instant UpdatedAt { get; set; }
}

/// <summary>A webhook endpoint of a client.</summary>
internal sealed class WebhookSubscriptionRow
{
    public Guid SubscriptionId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public Guid ClientId { get; set; }

    public string Endpoint { get; set; } = string.Empty;

    public string[] EventTypes { get; set; } = [];

    /// <summary>HMAC key as an <c>enc1:</c> field-encryption envelope (BO-CHN-11); a value without the prefix is a legacy plain-text secret.</summary>
    public string Secret { get; set; } = string.Empty;

    public string State { get; set; } = WebhookSubscriptionStates.PendingVerification;

    public Instant? VerifiedAt { get; set; }

    public Instant CreatedAt { get; set; }
}

/// <summary>One event queued for one subscription. A replay re-queues the same row (same event id).</summary>
internal sealed class WebhookDeliveryRow
{
    public Guid DeliveryId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public Guid SubscriptionId { get; set; }

    public Guid EventId { get; set; }

    public string EventType { get; set; } = string.Empty;

    /// <summary>The JSON body that is signed and sent.</summary>
    public string Payload { get; set; } = "{}";

    public string State { get; set; } = WebhookDeliveryStates.Pending;

    public int Attempts { get; set; }

    public int? LastStatusCode { get; set; }

    public string? LastError { get; set; }

    public Instant NextAttemptAt { get; set; }

    public Instant? DeliveredAt { get; set; }

    public Instant CreatedAt { get; set; }
}
