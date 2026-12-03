using CoreIns.Modules.Channels.Domain;
using CoreIns.Modules.Channels.Persistence;
using CoreIns.Modules.Party.Contracts;
using CoreIns.Modules.Policy.Contracts;
using CoreIns.Modules.Policy.Contracts.Api;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Modules.Channels.Services;

/// <summary>A partner API client of an active partner and the producer codes it may act for.</summary>
/// <param name="ActorId">The token subject.</param>
/// <param name="ClientId">The approved client.</param>
/// <param name="PartnerId">The partner the client belongs to.</param>
/// <param name="ProducerCodes">The producer codes of the partner.</param>
internal sealed record PartnerCaller(string ActorId, Guid ClientId, Guid PartnerId, IReadOnlySet<string> ProducerCodes);

/// <summary>A policy of the partner book: the policy and the producer code that holds it.</summary>
internal sealed record PartnerPolicy(PolicyId PolicyId, PolicyNumber PolicyNumber, string ProducerCode);

/// <summary>
/// What a partner may see (BO-CHN-07, BO-CHN-08): the policies whose producer of record (PTY, <c>pty.ProducerOfRecord.get</c>) is one of the producer codes
/// of the partner that owns the caller's client. The client must be APPROVED (a suspended or revoked client reaches nothing), the partner ACTIVE and at
/// least one of the client's API products live (published or deprecated). Every resolved request also takes one token from the client's rate limit
/// (the strictest live product wins, NX-OT-05 hook <see cref="IPartnerRateLimiter"/>).
/// Fails closed: no partner role, a staff role or no approved client gives no scope, and the endpoints answer 404 without revealing anything.
/// TODO(hardening): agency grants of BO-PTY-12 narrow the producer codes per agent.
/// </summary>
internal sealed class PartnerScope(RequestContext context, ChannelsDbContext db, ILegalEntityDirectory legalEntities, IPartnerRateLimiter limiter, IClock clock, IServiceProvider services)
{
    /// <summary>Roles of partner-facing callers.</summary>
    public static readonly IReadOnlyList<string> Roles = ["Partner.Api", "Agency.Administrator", "Agency.OfficeManager", "Agency.Agent"];

    private PartnerCaller? _caller;
    private bool _resolved;

    /// <summary>The matrix channel of the caller: the API for partner systems, AGENCY for agency users.</summary>
    public string MatrixChannel => context.Roles.Contains("Partner.Api") ? "API" : "AGENCY";

    /// <summary>The caller's partner scope, or null when the caller is not a partner with an approved client. Throws CHN-ERR-RATE-LIMITED (429) beyond the product rate limit.</summary>
    public async Task<PartnerCaller?> ResolveAsync(CancellationToken cancellationToken)
    {
        if (_resolved)
        {
            return _caller;
        }

        _caller = await LoadAsync(cancellationToken).ConfigureAwait(false);
        _resolved = true;
        return _caller;
    }

    private async Task<PartnerCaller?> LoadAsync(CancellationToken cancellationToken)
    {
        if (PortalScope.IsStaff(context) || !context.Roles.Any(r => Roles.Contains(r, StringComparer.Ordinal)))
        {
            return null;
        }

        var entity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var actor = context.Actor.Id;
        var client = await db.Clients.AsNoTracking()
            .SingleOrDefaultAsync(c => c.LegalEntityId == entity && c.ActorSubject == actor && c.State == ClientStates.Approved, cancellationToken).ConfigureAwait(false);
        if (client is null)
        {
            return null;
        }

        var partner = await db.Partners.AsNoTracking()
            .SingleOrDefaultAsync(p => p.LegalEntityId == entity && p.PartnerId == client.PartnerId && p.State == PartnerStates.Active, cancellationToken).ConfigureAwait(false);
        if (partner is null || partner.ProducerCodes.Length == 0)
        {
            return null;
        }

        var ids = client.ProductIds;
        var limits = await db.ApiProducts.AsNoTracking()
            .Where(p => p.LegalEntityId == entity && ids.Contains(p.ProductId) && (p.State == ApiProductStates.Published || p.State == ApiProductStates.Deprecated))
            .Select(p => p.RateLimitPerMinute).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (limits.Count == 0)
        {
            return null;
        }

        if (!limiter.TryAcquire(client.ClientId, limits.Min(), clock.Now))
        {
            throw new DomainException(DomainError.Of(ModuleCode.CHN, "RATE-LIMITED", "The partner API rate limit of the client is exceeded."));
        }

        return new PartnerCaller(actor, client.ClientId, partner.PartnerId, new HashSet<string>(partner.ProducerCodes, StringComparer.Ordinal));
    }

    /// <summary>The policy with this number when it is in the partner book; null otherwise (an unknown number gives the same answer).</summary>
    public async Task<PartnerPolicy?> FindPolicyAsync(PartnerCaller caller, PolicyNumber number, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        if (services.GetService<IPolicyPolicyService>() is not { } policies)
        {
            return null;
        }

        PolicySearchPage page;
        try
        {
            page = await policies.SearchByCriteriaAsync(new PolicySearchCriteria { PolicyNumber = number }, null, null, 5, cancellationToken).ConfigureAwait(false);
        }
        catch (DomainException)
        {
            return null;
        }

        // Defence in depth: the search filter alone is never trusted.
        var found = page.Items.FirstOrDefault(i => i.PolicyNumber == number);
        return found is null ? null : await InBookAsync(caller, found.PolicyId, found.PolicyNumber, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The policy with this id when it is in the partner book (BO-CHN-10: book feed, billing, claims); null otherwise. The producer of record is checked
    /// first, and the policy number is read only for a policy that is in the book.
    /// </summary>
    public async Task<PartnerPolicy?> FindPolicyByIdAsync(PartnerCaller caller, PolicyId policyId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        if (services.GetService<IPartyProducerOfRecordService>() is not { } producers || services.GetService<IPolicyPolicyService>() is not { } policies)
        {
            return null;
        }

        try
        {
            var response = await producers.GetAsync(policyId.Value.ToString("D"), null, cancellationToken).ConfigureAwait(false);
            if (response.Current is not { } current || !caller.ProducerCodes.Contains(current.ProducerCode))
            {
                return null;
            }

            var policy = await policies.GetAsync(policyId.Value.ToString("D"), null, null, cancellationToken).ConfigureAwait(false);
            return policy.Policy.PolicyId == policyId ? new PartnerPolicy(policyId, policy.Policy.PolicyNumber, current.ProducerCode) : null;
        }
        catch (DomainException)
        {
            return null;
        }
    }

    private async Task<PartnerPolicy?> InBookAsync(PartnerCaller caller, PolicyId policyId, PolicyNumber number, CancellationToken cancellationToken)
    {
        if (services.GetService<IPartyProducerOfRecordService>() is not { } producers)
        {
            return null;
        }

        try
        {
            var response = await producers.GetAsync(policyId.Value.ToString("D"), null, cancellationToken).ConfigureAwait(false);
            return response.Current is { } current && caller.ProducerCodes.Contains(current.ProducerCode) ? new PartnerPolicy(policyId, number, current.ProducerCode) : null;
        }
        catch (DomainException)
        {
            return null;
        }
    }
}
