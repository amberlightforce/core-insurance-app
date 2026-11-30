using System.Globalization;
using CoreIns.Modules.Channels.Contracts.Api;
using CoreIns.Modules.Channels.Services;
using CoreIns.Modules.Claims.Contracts;
using CoreIns.Modules.Claims.Contracts.Api;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Modules.Channels.Queries;

/// <summary>
/// Cuts a CLM tracking view down to what a customer or partner may see (BO-CHN-07): claim and policy number, open or closed, a coarse milestone and the
/// dates. Reserves, payments, the handler, the large-loss flag, the CAT code, the unreviewed days and the internal sub-status and milestone never leave CHN.
/// </summary>
internal static class ClaimMinimiser
{
    public static PortalClaim ToPortal(ClaimTrackingView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        return new PortalClaim
        {
            ClaimNumber = view.ClaimNumber,
            PolicyNumber = view.PolicyNumber,
            Status = view.Status,
            Milestone = Milestone(view),
            LossDate = ToDate(view.LossDate),
            NoticeOn = ToDate(view.NoticeOn),
            ReportedAt = view.OpenedAt,
        };
    }

    public static PartnerClaimGetTrackingResponse ToPartner(ClaimTrackingView view)
    {
        var claim = ToPortal(view);
        return new PartnerClaimGetTrackingResponse
        {
            ClaimNumber = claim.ClaimNumber, PolicyNumber = claim.PolicyNumber, Status = claim.Status, Milestone = claim.Milestone,
            LossDate = claim.LossDate, NoticeOn = claim.NoticeOn, ReportedAt = claim.ReportedAt,
        };
    }

    /// <summary>RECEIVED, IN_PROGRESS, SETTLED or CLOSED: an investigation is never shown as such.</summary>
    private static string Milestone(ClaimTrackingView view)
    {
        if (string.Equals(view.Status, "CLOSED", StringComparison.OrdinalIgnoreCase))
        {
            return "CLOSED";
        }

        var sub = view.SubStatus?.Replace("_", string.Empty, StringComparison.Ordinal);
        return sub is null || string.Equals(sub, "NEW", StringComparison.OrdinalIgnoreCase) ? "RECEIVED"
            : string.Equals(sub, "SETTLED", StringComparison.OrdinalIgnoreCase) ? "SETTLED"
            : "IN_PROGRESS";
    }

    private static BusinessDate? ToDate(string? text) => DateOnly.TryParse(text, CultureInfo.InvariantCulture, out var date) ? new BusinessDate(date) : null;
}

/// <summary>
/// Customer claim reads (BO-CHN-07). Claims come from CLM's tracking read (<c>clm.ClaimTracking.*</c>, in-process) and are kept only when the insured
/// party is one of "my parties"; a claim of someone else answers like an unknown one. Nothing is copied into CHN.
/// </summary>
internal sealed class PortalClaimReader(PortalScope scope, IServiceProvider services)
{
    private const int DefaultLimit = 25;
    private const int MaxLimit = 100;
    private const int MaxClaims = 300;

    /// <summary>The customer's claims, newest first; null when the caller is not a portal customer with a live link.</summary>
    public async Task<PortalClaimListPage?> ListAsync(string? state, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        if (await scope.ResolveAsync(cancellationToken).ConfigureAwait(false) is not { } caller)
        {
            return null;
        }

        var statuses = state?.ToUpperInvariant() switch
        {
            "ALL" => new[] { "OPEN", "CLOSED" },
            "CLOSED" => ["CLOSED"],
            _ => ["OPEN"],
        };
        var views = new List<ClaimTrackingView>();
        if (services.GetService<IClaimsClaimTrackingService>() is { } tracking)
        {
            foreach (var party in caller.PartyIds)
            {
                foreach (var status in statuses)
                {
                    string? next = null;
                    do
                    {
                        ClaimTrackingListPage page;
                        try
                        {
                            page = await tracking.ListAsync(next, 100, party: party.Value.ToString("D"), status: status, cancellationToken: cancellationToken).ConfigureAwait(false);
                        }
                        catch (DomainException)
                        {
                            // TODO(hardening): surface an unreadable CLM as 503 instead of an empty list.
                            break;
                        }

                        // Defence in depth: never trust the filter alone.
                        views.AddRange(page.Items.Select(i => i.TrackingView).Where(v => v.InsuredPartyId is { } insured && caller.PartyIds.Contains(insured)));
                        next = page.NextCursor;
                    }
                    while (next is not null && views.Count < MaxClaims);
                }
            }
        }

        var size = Math.Clamp(limit ?? DefaultLimit, 1, MaxLimit);
        var offset = int.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var o) ? o : 0;
        var ordered = views.DistinctBy(v => v.ClaimId).OrderByDescending(v => v.OpenedAt).ThenBy(v => v.ClaimNumber.Value, StringComparer.Ordinal).ToList();
        return new PortalClaimListPage
        {
            Items = [.. ordered.Skip(offset).Take(size).Select(ClaimMinimiser.ToPortal)],
            NextCursor = offset + size < ordered.Count ? (offset + size).ToString(CultureInfo.InvariantCulture) : null,
            Limit = size,
        };
    }

    /// <summary>One claim of the customer's own parties, minimised; null for no link, an unknown claim and someone else's claim alike.</summary>
    public async Task<PortalClaim?> GetAsync(string number, CancellationToken cancellationToken) =>
        await FindOwnAsync(number, cancellationToken).ConfigureAwait(false) is { } view ? ClaimMinimiser.ToPortal(view) : null;

    /// <summary>The full CLM tracking view of one of the caller's own claims, for use inside CHN only (never returned as is).</summary>
    public async Task<ClaimTrackingView?> FindOwnAsync(string number, CancellationToken cancellationToken)
    {
        if (await scope.ResolveAsync(cancellationToken).ConfigureAwait(false) is not { } caller || services.GetService<IClaimsClaimTrackingService>() is not { } tracking
            || string.IsNullOrWhiteSpace(number) || number.Length > 64)
        {
            return null;
        }

        try
        {
            var view = (await tracking.GetAsync(number, cancellationToken: cancellationToken).ConfigureAwait(false)).TrackingView;
            // Only the claim number is a customer key: a claim id is never accepted here.
            return string.Equals(view.ClaimNumber.Value, number, StringComparison.Ordinal) && view.InsuredPartyId is { } insured && caller.PartyIds.Contains(insured)
                && view.Status is "OPEN" or "CLOSED"
                ? view
                : null;
        }
        catch (DomainException)
        {
            return null;
        }
    }
}

/// <summary>Partner claim reads (BO-CHN-07): a claim is visible when its policy is in the partner book.</summary>
internal sealed class PartnerClaimReader(PartnerScope partners, IServiceProvider services)
{
    /// <summary>The minimised tracking of a claim of the partner book; null for no partner scope, an unknown claim and a claim of another book alike.</summary>
    public async Task<PartnerClaimGetTrackingResponse?> GetAsync(string number, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(number) || number.Length > 64 || services.GetService<IClaimsClaimTrackingService>() is not { } tracking
            || await partners.ResolveAsync(cancellationToken).ConfigureAwait(false) is not { } caller)
        {
            return null;
        }

        try
        {
            var view = (await tracking.GetAsync(number, cancellationToken: cancellationToken).ConfigureAwait(false)).TrackingView;
            if (!string.Equals(view.ClaimNumber.Value, number, StringComparison.Ordinal) || view.PolicyNumber is not { } policyNumber || view.Status is not ("OPEN" or "CLOSED"))
            {
                return null;
            }

            return await partners.FindPolicyAsync(caller, policyNumber, cancellationToken).ConfigureAwait(false) is null ? null : ClaimMinimiser.ToPartner(view);
        }
        catch (DomainException)
        {
            return null;
        }
    }
}
