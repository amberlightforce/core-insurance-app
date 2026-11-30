using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CoreIns.Modules.Channels.Commands;
using CoreIns.Modules.Channels.Contracts.Api;
using CoreIns.Modules.Documents.Contracts;
using CoreIns.Modules.Documents.Contracts.Api;
using CoreIns.Modules.Policy.Contracts;
using CoreIns.Modules.Product.Contracts;
using CoreIns.Modules.Product.Contracts.Api;
using CoreIns.Modules.Underwriting.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Modules.Channels.Queries;

/// <summary>
/// Partner reads (BO-CHN-09): catalogue, quote versions and issues, policy, cover note and documents. Every read starts with the caller's partner
/// scope; a quote or policy outside the partner's producer codes answers null (404) exactly like an unknown one.
/// </summary>
internal sealed class PartnerResourceReader(PartnerServicing partner, IServiceProvider services)
{
    private const int DefaultLimit = 25;
    private const int MaxLimit = 100;
    private const string Offering = "STANDARD";

    public async Task<PartnerProductDescribeResponse?> DescribeProductAsync(string code, string? language, CancellationToken cancellationToken)
    {
        if (await DescribeAsync(code, language, cancellationToken).ConfigureAwait(false) is not { } d)
        {
            return null;
        }

        var english = IsEnglish(language);
        return new PartnerProductDescribeResponse
        {
            Product = d.Product, Version = d.Version.ToString(), Name = english ? d.Name.En : d.Name.El, ProductType = d.ProductType, CustomerType = d.CustomerType,
            Currency = d.ContractCurrency.Code, Languages = d.Languages, PaymentPlans = d.PaymentPlans,
            Coverages = [.. d.Coverages.Select(c => new PartnerProductCoverage { Code = c.Code, Name = english ? c.Name.En : c.Name.El })],
        };
    }

    public async Task<PartnerProductGetIpidResponse?> GetIpidAsync(string code, string? language, CancellationToken cancellationToken)
    {
        if (await DescribeAsync(code, language, cancellationToken).ConfigureAwait(false) is not { } d || services.GetService<IDocumentsIpidService>() is not { } ipids)
        {
            return null;
        }

        try
        {
            var lang = IsEnglish(language) ? "en" : "el";
            var ipid = await ipids.GetAsync(d.Version, d.Product, Offering, lang, cancellationToken).ConfigureAwait(false);
            return new PartnerProductGetIpidResponse { Product = d.Product, Version = d.Version.ToString(), Language = lang, DocumentId = ipid.DocumentId, Link = ipid.Link };
        }
        catch (DomainException)
        {
            return null;
        }
    }

    private async Task<ProductDescribeResponse?> DescribeAsync(string code, string? language, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length > 64 || services.GetService<IProductProductService>() is not { } products
            || await partner.CallerAsync(cancellationToken).ConfigureAwait(false) is null)
        {
            return null;
        }

        try
        {
            // TODO(hardening): narrow the catalogue to the products the producer may sell (PFC availability).
            return await products.DescribeAsync(new ProductDescribeRequest { Product = code, Language = IsEnglish(language) ? "en" : "el" }, null, cancellationToken).ConfigureAwait(false);
        }
        catch (DomainException)
        {
            return null;
        }
    }

    public async Task<PartnerQuoteCompareVersionsResponse?> CompareAsync(string id, CancellationToken cancellationToken)
    {
        if (await partner.CallerAsync(cancellationToken).ConfigureAwait(false) is not { } caller || await partner.FindQuoteAsync(caller, id, cancellationToken).ConfigureAwait(false) is not { } job)
        {
            return null;
        }

        var priced = job.Versions.Where(v => v.Total is not null).OrderBy(v => v.VersionNo).ToList();
        Money? change = null;
        if (priced.Count >= 2 && priced[^1].Total is { } last && priced[^2].Total is { } before && last.Currency.Code == before.Currency.Code)
        {
            change = Money.Of(last.Amount - before.Amount, last.Currency.Code);
        }

        return new PartnerQuoteCompareVersionsResponse
        {
            QuoteId = new QuoteId(job.JobId.Value),
            Versions = [.. job.Versions.OrderBy(v => v.VersionNo).Select(v => new PartnerQuoteVersion
            {
                VersionNo = v.VersionNo, State = v.State.ToString().ToUpperInvariant(), Premium = v.Premium, Taxes = v.Taxes, Total = v.Total, ValidUntil = v.ValidUntil,
            })],
            TotalChange = change,
        };
    }

    public async Task<PartnerQuoteListIssuesResponse?> IssuesAsync(string id, CancellationToken cancellationToken)
    {
        if (await partner.CallerAsync(cancellationToken).ConfigureAwait(false) is not { } caller || await partner.FindQuoteAsync(caller, id, cancellationToken).ConfigureAwait(false) is not { } job)
        {
            return null;
        }

        var items = new List<PartnerQuoteIssue>();
        if (services.GetService<IUnderwritingIssueService>() is { } issues)
        {
            try
            {
                var page = await issues.ListForChannelAsync(job.JobId, null, 100, cancellationToken).ConfigureAwait(false);
                items.AddRange(page.Items.Select(i => new PartnerQuoteIssue
                {
                    IssueId = i.IssueId, IssueType = i.IssueType, BlockingPoint = i.BlockingPoint.ToString(), ChannelStatus = i.ChannelStatus.ToString(), Message = i.Message, RaisedAt = i.RaisedAt,
                }));
            }
            catch (DomainException)
            {
                // No issues readable: an empty list, never another quote's.
            }
        }

        return new PartnerQuoteListIssuesResponse { QuoteId = new QuoteId(job.JobId.Value), Items = items };
    }

    public async Task<PartnerPolicyGetResponse?> GetPolicyAsync(string number, CancellationToken cancellationToken)
    {
        if (await FindAsync(number, cancellationToken).ConfigureAwait(false) is not { } policy)
        {
            return null;
        }

        try
        {
            var response = await partner.Portal.Service<IPolicyPolicyService>().GetAsync(policy.PolicyId.Value.ToString("D"), cancellationToken: cancellationToken).ConfigureAwait(false);
            var latest = response.Transactions.OrderByDescending(t => t.Sequence).FirstOrDefault();
            return new PartnerPolicyGetResponse
            {
                PolicyNumber = policy.PolicyNumber, ProductCode = response.Policy.ProductCode, Status = response.Policy.Status?.ToString().ToUpperInvariant(), ProducerCode = policy.ProducerCode,
                Currency = response.Term?.Currency.Code, TermNumber = response.Term?.TermNumber, TermStart = response.Term?.Period.Start, TermEnd = response.Term?.Period.End,
                PaymentPlan = response.Term?.PaymentPlanRef,
                LatestTransaction = latest is null ? null : new PartnerPolicyTransaction { Kind = latest.Kind, EffectiveAt = latest.EffectiveAt, Premium = latest.Premium, Taxes = latest.Taxes, Total = latest.Total },
            };
        }
        catch (DomainException)
        {
            return null;
        }
    }

    /// <summary>The proof of cover of the latest transaction; DOC issues it once per transaction (the key follows the transaction).</summary>
    public async Task<PartnerPolicyGetCoverNoteResponse?> CoverNoteAsync(string number, CancellationToken cancellationToken)
    {
        if (await FindAsync(number, cancellationToken).ConfigureAwait(false) is not { } policy || services.GetService<IDocumentsProofOfCoverService>() is not { } cover)
        {
            return null;
        }

        try
        {
            var response = await partner.Portal.Service<IPolicyPolicyService>().GetAsync(policy.PolicyId.Value.ToString("D"), cancellationToken: cancellationToken).ConfigureAwait(false);
            if (response.Transactions.OrderByDescending(t => t.Sequence).FirstOrDefault() is not { } latest)
            {
                return null;
            }

            var key = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes("chn-partner-covernote:" + latest.TransactionId.Value.ToString("N")))[..16]);
            var issued = await cover.IssueAsync(new ProofOfCoverIssueRequest { TransactionId = latest.TransactionId }, new CoreIns.Platform.Contracts.CommandOptions(IdempotencyKey.From(key)), cancellationToken).ConfigureAwait(false);
            return new PartnerPolicyGetCoverNoteResponse { PolicyNumber = policy.PolicyNumber, DocumentId = issued.DocumentId, DocumentNumber = issued.DocumentNumber.ToString() };
        }
        catch (DomainException)
        {
            return null;
        }
    }

    /// <summary>The customer-visible, rendered documents of a policy of the book. Only <c>policies</c> is served; any other object type is a 404.</summary>
    public async Task<PartnerDocumentListForObjectPage?> DocumentsAsync(string objectType, string id, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        if (!string.Equals(objectType, "policies", StringComparison.Ordinal) || await FindAsync(id, cancellationToken).ConfigureAwait(false) is not { } policy)
        {
            return null;
        }

        var size = Math.Clamp(limit ?? DefaultLimit, 1, MaxLimit);
        var offset = int.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var o) ? o : 0;
        var found = new List<DocumentSearchItem>();
        if (services.GetService<IDocumentsDocumentService>() is { } documents)
        {
            try
            {
                var page = await documents.ListForObjectAsync(limit: 200, objectRef: $"POL/Policy/{policy.PolicyId.Value:D}", cancellationToken: cancellationToken).ConfigureAwait(false);
                found.AddRange(page.Items.Where(d => string.Equals(d.Status, "Rendered", StringComparison.Ordinal) && d.CustomerVisible == true && d.Hidden != true));
            }
            catch (DomainException)
            {
                // Unreadable documents: an empty page.
            }
        }

        var ordered = found.OrderByDescending(d => d.CreatedAt, StringComparer.Ordinal).ThenBy(d => d.DocumentNumber, StringComparer.Ordinal).ToList();
        var items = ordered.Skip(offset).Take(size).Select(d => new PartnerDocumentListForObjectResponse
        {
            DocumentId = d.DocumentId, DocumentNumber = d.DocumentNumber, DocumentType = d.DocumentType, Language = d.Language,
            CreatedAt = Instant.FromDateTimeOffset(DateTimeOffset.Parse(d.CreatedAt, CultureInfo.InvariantCulture)),
        }).ToList();
        return new PartnerDocumentListForObjectPage { Items = items, NextCursor = offset + size < ordered.Count ? (offset + size).ToString(CultureInfo.InvariantCulture) : null, Limit = size };
    }

    private async Task<Services.PartnerPolicy?> FindAsync(string number, CancellationToken cancellationToken) =>
        PolicyNumber.TryParse(number, out var parsed) && await partner.CallerAsync(cancellationToken).ConfigureAwait(false) is { } caller
            ? await partner.Partners.FindPolicyAsync(caller, parsed, cancellationToken).ConfigureAwait(false)
            : null;

    private static bool IsEnglish(string? language) => language?.TrimStart().StartsWith("en", StringComparison.OrdinalIgnoreCase) == true;
}
