using CoreIns.Modules.Billing.Contracts;
using CoreIns.Modules.Billing.Contracts.Api;
using CoreIns.Modules.Claims.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Modules.Channels.Services;

/// <summary>An invoice of the partner book with the number of the policy it bills.</summary>
internal sealed record PartnerInvoiceRef(InvoiceView Invoice, PolicyNumber PolicyNumber);

/// <summary>A billing account whose every term is a policy of the partner book.</summary>
internal sealed record PartnerAccountRef(BillingAccountGetResponse Account, IReadOnlyList<PolicyNumber> PolicyNumbers);

/// <summary>A claim whose policy is in the partner book.</summary>
internal sealed record PartnerClaimRef(ClaimId ClaimId, ClaimNumber ClaimNumber, PolicyNumber PolicyNumber);

/// <summary>
/// Ownership of finance and claims objects by number (BO-CHN-10). A billing account, invoice or claim belongs to the partner when the policy it is for is
/// in the partner book (producer of record in the producer codes of the partner); an account that also bills a policy of another book is not the partner's.
/// Every miss (unknown, another book, unreadable) is null, so the answer never tells the two apart.
/// </summary>
internal sealed class PartnerBookLookup(PartnerScope partners, IServiceProvider services)
{
    private const int MaxTerms = 50;
    private readonly Dictionary<string, bool> _inBook = new(StringComparer.Ordinal);

    /// <summary>True when the policy is in the partner book (cached per request).</summary>
    public async Task<bool> InBookAsync(PartnerCaller caller, PolicyNumber number, CancellationToken cancellationToken)
    {
        if (_inBook.TryGetValue(number.Value, out var known))
        {
            return known;
        }

        var found = await partners.FindPolicyAsync(caller, number, cancellationToken).ConfigureAwait(false) is not null;
        _inBook[number.Value] = found;
        return found;
    }

    /// <summary>The account by account number or id, or by the number of a policy of the book; null when it is not wholly in the book.</summary>
    public async Task<PartnerAccountRef?> FindAccountAsync(PartnerCaller caller, string number, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(number) || number.Length > 64 || services.GetService<IBillingBillingAccountService>() is not { } accounts)
        {
            return null;
        }

        try
        {
            return await ScopedAccountAsync(caller, await accounts.GetAsync(number, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        }
        catch (DomainException)
        {
            // Not an account number or id: try a policy number below.
        }

        if (!PolicyNumber.TryParse(number, out var policyNumber) || services.GetService<IBillingInvoiceService>() is not { } invoices
            || await partners.FindPolicyAsync(caller, policyNumber, cancellationToken).ConfigureAwait(false) is not { } policy)
        {
            return null;
        }

        try
        {
            var first = (await invoices.ListAsync(limit: 1, policyId: policy.PolicyId, cancellationToken: cancellationToken).ConfigureAwait(false)).Items
                .FirstOrDefault(i => i.Invoice.PolicyId == policy.PolicyId);
            return first is null
                ? null
                : await ScopedAccountAsync(caller, await accounts.GetAsync(first.Invoice.BillingAccountId.Value.ToString("D"), cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        }
        catch (DomainException)
        {
            return null;
        }
    }

    /// <summary>The invoice by invoice number or id; null when its policy is not in the book.</summary>
    public async Task<PartnerInvoiceRef?> FindInvoiceAsync(PartnerCaller caller, string number, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(number) || number.Length > 64
            || services.GetService<IBillingInvoiceService>() is not { } invoices || services.GetService<IBillingBillingAccountService>() is not { } accounts)
        {
            return null;
        }

        try
        {
            var invoice = (await invoices.GetAsync(number, cancellationToken).ConfigureAwait(false)).Invoice;
            var account = await accounts.GetAsync(invoice.BillingAccountId.Value.ToString("D"), cancellationToken).ConfigureAwait(false);
            var term = account.Account.Terms.FirstOrDefault(t => t.PolicyId == invoice.PolicyId);
            return term is not null && await InBookAsync(caller, term.PolicyNumber, cancellationToken).ConfigureAwait(false) ? new PartnerInvoiceRef(invoice, term.PolicyNumber) : null;
        }
        catch (DomainException)
        {
            return null;
        }
    }

    /// <summary>The claim by claim number; null when its policy is not in the book.</summary>
    public async Task<PartnerClaimRef?> FindClaimAsync(PartnerCaller caller, string number, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(number) || number.Length > 64 || services.GetService<IClaimsClaimTrackingService>() is not { } tracking)
        {
            return null;
        }

        try
        {
            var view = (await tracking.GetAsync(number, cancellationToken: cancellationToken).ConfigureAwait(false)).TrackingView;
            return string.Equals(view.ClaimNumber.Value, number, StringComparison.Ordinal) && view.PolicyNumber is { } policyNumber && view.Status is "OPEN" or "CLOSED"
                && await InBookAsync(caller, policyNumber, cancellationToken).ConfigureAwait(false)
                ? new PartnerClaimRef(view.ClaimId, view.ClaimNumber, policyNumber)
                : null;
        }
        catch (DomainException)
        {
            return null;
        }
    }

    private async Task<PartnerAccountRef?> ScopedAccountAsync(PartnerCaller caller, BillingAccountGetResponse account, CancellationToken cancellationToken)
    {
        var numbers = account.Account.Terms.Select(t => t.PolicyNumber).Distinct().ToList();
        if (numbers.Count == 0 || numbers.Count > MaxTerms)
        {
            return null;
        }

        foreach (var number in numbers)
        {
            if (!await InBookAsync(caller, number, cancellationToken).ConfigureAwait(false))
            {
                return null;
            }
        }

        return new PartnerAccountRef(account, numbers);
    }
}
