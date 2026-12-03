using System.Reflection;
using System.Text.Json.Serialization;
using CoreIns.Modules.Billing.Contracts;
using CoreIns.Modules.Billing.Contracts.Api;
using CoreIns.Modules.Channels.Commands;
using CoreIns.Modules.Channels.Contracts.Api;
using CoreIns.Modules.Channels.Services;
using CoreIns.Modules.Policy.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace CoreIns.Modules.Channels.Queries;

/// <summary>The wire name of a generated enum value (its <c>JsonStringEnumMemberName</c>, else the upper-cased name).</summary>
internal static class EnumWire
{
    public static string Of<T>(T value)
        where T : struct, Enum =>
        typeof(T).GetField(value.ToString(), BindingFlags.Public | BindingFlags.Static)?.GetCustomAttribute<JsonStringEnumMemberNameAttribute>()?.Name ?? value.ToString().ToUpperInvariant();
}

/// <summary>
/// Partner finance and book reads (BO-CHN-10): the billing account of the book, the account-current and commission statements of the partner's own
/// producer codes, and the cursor feed of changed policies. Every read starts with the caller's partner scope and cuts by the partner's producer codes;
/// another partner's object is a 404 like an unknown one.
/// TODO(hardening): agency grants of BO-PTY-12 narrow the producer codes per agent.
/// </summary>
internal sealed class PartnerFinanceReader(PartnerServicing partner, PartnerBookLookup book, IServiceProvider services, IOptions<ChannelsOptions> options)
{
    private const int DefaultLimit = 25;
    private const int MaxLimit = 100;
    private const int MaxInvoices = 50;
    private const int FeedScanPages = 10;

    public async Task<Result<PartnerBillingAccountGetResponse>> GetBillingAccountAsync(string number, CancellationToken cancellationToken)
    {
        if (await partner.CallerAsync(cancellationToken).ConfigureAwait(false) is not { } caller
            || await book.FindAccountAsync(caller, number, cancellationToken).ConfigureAwait(false) is not { } found
            || services.GetService<IBillingInvoiceService>() is not { } invoices)
        {
            return PortalServicing.NotFound();
        }

        var account = found.Account.Account;
        var byPolicy = account.Terms.GroupBy(t => t.PolicyId).ToDictionary(g => g.Key, g => g.First().PolicyNumber);
        var rows = new List<PartnerInvoice>();
        try
        {
            var page = await invoices.ListAsync(limit: MaxLimit, billingAccountId: account.BillingAccountId, cancellationToken: cancellationToken).ConfigureAwait(false);
            rows.AddRange(page.Items.Where(i => byPolicy.ContainsKey(i.Invoice.PolicyId)).Select(i => new PartnerInvoice
            {
                InvoiceId = i.Invoice.InvoiceId, InvoiceNumber = i.Invoice.InvoiceNumber.Value, PolicyNumber = byPolicy[i.Invoice.PolicyId], IssueDate = i.Invoice.IssueDate,
                DueDate = i.Invoice.DueDate, State = i.Invoice.State.ToString(), Total = i.Invoice.Total, Paid = i.Invoice.Paid, Open = i.Invoice.Open,
            }));
        }
        catch (DomainException)
        {
            // Unreadable invoices: the account is still shown.
        }

        var balances = found.Account.BalancesByState;
        return new PartnerBillingAccountGetResponse
        {
            AccountId = new AccountId(account.BillingAccountId.Value), AccountNumber = account.AccountNumber.Value, Currency = account.Currency, Status = account.Status.ToString(),
            PolicyNumbers = found.PolicyNumbers,
            Balances = new PartnerBillingAccountGetResponse.BalancesDetail
            {
                WrittenUnbilled = balances.WrittenUnbilled, Billed = balances.Billed, Overdue = balances.Overdue, Collected = balances.Collected, Unapplied = balances.Unapplied, Credit = balances.Credit,
            },
            Invoices = [.. rows.OrderByDescending(r => r.IssueDate).ThenBy(r => r.InvoiceNumber, StringComparer.Ordinal).Take(MaxInvoices)],
        };
    }

    /// <summary>The producer code to read: the requested one when it is the partner's, the only one when none is asked for; anything else is a refusal.</summary>
    public static Result<string> ProducerCode(PartnerCaller caller, string? requested)
    {
        if (string.IsNullOrWhiteSpace(requested))
        {
            return caller.ProducerCodes.Count == 1
                ? caller.ProducerCodes.First()
                : DomainError.Of(ModuleCode.CHN, PlatformErrors.Validation, "Name the producer code (producerCode): the partner holds more than one.");
        }

        return caller.ProducerCodes.Contains(requested) ? requested : PortalServicing.NotFound();
    }

    public async Task<Result<PartnerAccountCurrentGetResponse>> GetAccountCurrentAsync(string? producerCode, string? period, string? currency, CancellationToken cancellationToken)
    {
        if (await partner.CallerAsync(cancellationToken).ConfigureAwait(false) is not { } caller)
        {
            return PortalServicing.NotFound();
        }

        var code = ProducerCode(caller, producerCode);
        if (code.IsFailure)
        {
            return code.Error!;
        }

        var month = period ?? partner.Now.ToBusinessDate(options.Value.Zone).ToString()[..7];
        var cur = (currency ?? "EUR").ToUpperInvariant();
        if (!IsPeriod(month) || cur.Length != 3 || !cur.All(char.IsAsciiLetterUpper))
        {
            return DomainError.Of(ModuleCode.CHN, PlatformErrors.Validation, "The period must be yyyy-MM and the currency a three-letter code.");
        }

        if (services.GetService<IBillingAccountCurrentService>() is not { } statements)
        {
            return PortalServicing.NotFound();
        }

        try
        {
            // The statement is addressed by the partner's own producer code, never by an id the caller supplies.
            var got = await statements.GetAsync($"{code.Value}~{month}~{cur}", cancellationToken).ConfigureAwait(false);
            if (!string.Equals(got.Statement.ProducerCode, code.Value, StringComparison.Ordinal))
            {
                return PortalServicing.NotFound();
            }

            var s = got.Statement;
            return new PartnerAccountCurrentGetResponse
            {
                StatementId = s.StatementId, ProducerCode = s.ProducerCode, Period = s.Period, Currency = Currency.FromCode(s.Currency), State = EnumWire.Of(s.State),
                PremiumBilled = s.PremiumBilled, Commission = s.Commission, Collected = s.Collected, Balance = s.Balance, ItemCount = s.ItemCount,
                Items = [.. got.Items.Select(i => new PartnerAccountCurrentItem
                {
                    ItemId = i.ItemId, Kind = EnumWire.Of(i.Kind), InvoiceNumber = i.InvoiceNumber, CollectedOn = i.CollectedOn, Billed = i.Billed, Collected = i.Collected,
                    Status = EnumWire.Of(i.Status), Disputed = i.Disputed,
                })],
            };
        }
        catch (DomainException)
        {
            return PortalServicing.NotFound();
        }
    }

    public async Task<Result<PartnerCommissionStatementListPage>> ListCommissionStatementsAsync(string? producerCode, string? period, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        if (await partner.CallerAsync(cancellationToken).ConfigureAwait(false) is not { } caller)
        {
            return PortalServicing.NotFound();
        }

        var code = ProducerCode(caller, producerCode);
        if (code.IsFailure)
        {
            return code.Error!;
        }

        if (period is not null && !IsPeriod(period))
        {
            return DomainError.Of(ModuleCode.CHN, PlatformErrors.Validation, "The period must be yyyy-MM.");
        }

        if (services.GetService<IBillingCommissionService>() is not { } commission)
        {
            return PortalServicing.NotFound();
        }

        var size = Math.Clamp(limit ?? DefaultLimit, 1, MaxLimit);
        try
        {
            var page = await commission.StatementsAsync(cursor, size, code.Value, period, cancellationToken).ConfigureAwait(false);
            // Defence in depth: the owner filter alone is never trusted; only the partner's own code leaves.
            var items = page.Items.Where(i => string.Equals(i.Statement.ProducerCode, code.Value, StringComparison.Ordinal)).Select(i => new PartnerCommissionStatementListResponse
            {
                StatementId = i.Statement.StatementId, ProducerCode = i.Statement.ProducerCode, Period = i.Statement.Period, Currency = Currency.FromCode(i.Statement.Currency),
                Commission = i.Statement.Commission, Earned = i.Statement.Earned, ClawedBack = i.Statement.ClawedBack, Paid = i.Statement.Paid, LineCount = i.Statement.LineCount,
                State = EnumWire.Of(i.Statement.State),
                Lines = [.. i.Lines.Where(l => string.Equals(l.ProducerCode, code.Value, StringComparison.Ordinal)).Select(l => new PartnerCommissionLine
                {
                    LineId = l.LineId, Kind = EnumWire.Of(l.Kind), InvoiceNumber = l.InvoiceNumber, Base = l.Base, RatePct = l.RatePct, Commission = l.Commission, Disputed = l.Disputed,
                })],
            }).ToList();
            return new PartnerCommissionStatementListPage { Items = items, NextCursor = page.NextCursor, Limit = size };
        }
        catch (DomainException ex)
        {
            return ex.Error;
        }
    }

    /// <summary>
    /// The cursor feed of changed policy versions of the partner book, in the order of POL's segment feed (the instant a version last changed). The POL
    /// cursor is the partner cursor; versions of policies outside the book are dropped from every page, so a forged cursor reveals nothing. A page
    /// that holds nothing of the book is skipped (up to ten pages per call); when the budget is spent the page is empty and the cursor goes on.
    /// </summary>
    public async Task<Result<PartnerBookChangesPage>> BookChangesAsync(string? cursor, int? limit, Instant? since, CancellationToken cancellationToken)
    {
        if (await partner.CallerAsync(cancellationToken).ConfigureAwait(false) is not { } caller || services.GetService<IPolicySegmentService>() is not { } segments)
        {
            return PortalServicing.NotFound();
        }

        var size = Math.Clamp(limit ?? DefaultLimit, 1, MaxLimit);
        var inBook = new Dictionary<PolicyId, PartnerPolicy?>();
        var next = cursor;
        try
        {
            for (var scanned = 0; scanned < FeedScanPages; scanned++)
            {
                var page = await segments.ChangesAsync(next, size, next is null ? since : null, null, cancellationToken).ConfigureAwait(false);
                var items = new List<PartnerBookChangesResponse>();
                foreach (var item in page.Items)
                {
                    if (!inBook.TryGetValue(item.PolicyId, out var policy))
                    {
                        policy = await partner.Partners.FindPolicyByIdAsync(caller, item.PolicyId, cancellationToken).ConfigureAwait(false);
                        inBook[item.PolicyId] = policy;
                    }

                    if (policy is not null)
                    {
                        items.Add(new PartnerBookChangesResponse
                        {
                            PolicyNumber = policy.PolicyNumber, ProducerCode = policy.ProducerCode, SegmentId = item.SegmentId, TransactionId = item.TransactionId,
                            ValidFrom = item.ValidFrom, ValidTo = item.ValidTo, RecordedFrom = item.RecordedFrom, RecordedTo = item.RecordedTo, ChangedAt = item.ChangedAt,
                        });
                    }
                }

                next = page.NextCursor;
                if (items.Count > 0 || next is null || scanned == FeedScanPages - 1)
                {
                    return new PartnerBookChangesPage { Items = items, NextCursor = next, Limit = size };
                }
            }

            return new PartnerBookChangesPage { Items = [], NextCursor = next, Limit = size };
        }
        catch (DomainException ex)
        {
            return ex.Error;
        }
    }

    private static bool IsPeriod(string value) =>
        value.Length == 7 && value[4] == '-' && int.TryParse(value.AsSpan(0, 4), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var y) && y >= 2000
        && int.TryParse(value.AsSpan(5, 2), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var m) && m is >= 1 and <= 12;
}
