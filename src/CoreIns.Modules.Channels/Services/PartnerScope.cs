using CoreIns.Modules.Party.Contracts;
using CoreIns.Modules.Policy.Contracts;
using CoreIns.Modules.Policy.Contracts.Api;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace CoreIns.Modules.Channels.Services;

/// <summary>A partner (broker, agent or API client) and the producer codes it may act for.</summary>
internal sealed record PartnerCaller(string ActorId, IReadOnlySet<string> ProducerCodes);

/// <summary>A policy of the partner book: the policy and the producer code that holds it.</summary>
internal sealed record PartnerPolicy(PolicyId PolicyId, PolicyNumber PolicyNumber, string ProducerCode);

/// <summary>
/// What a partner may see (BO-CHN-07): the policies whose producer of record (PTY, <c>pty.ProducerOfRecord.get</c>) is one of the partner's codes.
/// Fails closed: no partner role, a staff role or no configured code gives no scope, and the endpoints answer 404 without revealing anything.
/// TODO(hardening): the actor-to-producer-code map is configuration for now; BO-CHN-08 (client to partner) and BO-PTY-12 (agency grants) replace it.
/// </summary>
internal sealed class PartnerScope(RequestContext context, IOptions<ChannelsOptions> options, IServiceProvider services)
{
    /// <summary>Roles of partner-facing callers.</summary>
    public static readonly IReadOnlyList<string> Roles = ["Partner.Api", "Agency.Administrator", "Agency.OfficeManager", "Agency.Agent"];

    /// <summary>The caller's partner scope, or null when the caller is not a partner with at least one producer code.</summary>
    public PartnerCaller? Resolve()
    {
        if (PortalScope.IsStaff(context) || !context.Roles.Any(r => Roles.Contains(r, StringComparer.Ordinal)))
        {
            return null;
        }

        var actor = context.Actor.Id;
        return options.Value.PartnerProducerCodes.TryGetValue(actor, out var codes) && codes.Length > 0
            ? new PartnerCaller(actor, new HashSet<string>(codes, StringComparer.Ordinal))
            : null;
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
