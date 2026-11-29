using System.Globalization;
using System.Text.Json;
using CoreIns.Modules.Finance.Contracts.Api;
using CoreIns.Modules.Finance.Domain;
using CoreIns.Modules.Finance.Persistence;
using CoreIns.Modules.Finance.Posting;
using CoreIns.Modules.Finance.Services;
using CoreIns.Modules.Migration.Contracts.Spi;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Time;
using CoreIns.Rules;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Json;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Finance.MigrationImport;

/// <summary><c>fin.Import.openingBalances</c> (BO-FIN-15): <c>{batchId, balances: [opening balance]}</c>, see <see cref="ImportOpeningBalancePayload"/>.</summary>
internal sealed record ImportOpeningBalances(JsonElement Request) : ICommand<ImportOpeningBalancesResponse>;

/// <summary><c>fin.Import.earningBaseline</c>: <c>{batchId, asOf, control?, terms: [...]}</c>, the premium the legacy system had earned per term.</summary>
internal sealed record ImportEarningBaseline(JsonElement Request) : ICommand<ImportEarningBaselineResponse>;

/// <summary><c>fin.Import.ifrs17Groups</c>: <c>{batchId, assignments: [...]}</c>, the legacy IFRS 17 group assignment per term.</summary>
internal sealed record ImportIfrs17Groups(JsonElement Request) : ICommand<ImportIfrs17GroupsResponse>;

/// <summary><c>fin.Import.lic</c>: not available until the IFRS 17 group tables exist (BO-FIN-14a).</summary>
internal sealed record ImportLic(JsonElement Request) : ICommand<ImportLicResponse>;

/// <summary><c>fin.Import.reverseBatch</c>: named reversal of the FIN imports of one migration batch.</summary>
internal sealed record ImportReverseBatch(Guid BatchId) : ICommand<ImportReverseBatchResponse>;

/// <summary><c>fin.Import.convertCurrency</c>: functional-currency changeover plan, previewed on the ledger balances.</summary>
internal sealed record ImportConvertCurrency(ImportConvertCurrencyRequest Request, JsonElement? Plan) : ICommand<ImportConvertCurrencyResponse>;

internal static class FinanceImportJson
{
    public static DomainError Invalid(string message) => DomainError.Of(ModuleCode.FIN, "IMPORT", message);

    public static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    public static JsonElement Of(object value) => JsonSerializer.SerializeToElement(value, SharedKernelJson.Options);

    public static string Money(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    public static Guid? BatchId(JsonElement request) =>
        request.ValueKind == JsonValueKind.Object && request.TryGetProperty("batchId", out var batch) && batch.ValueKind == JsonValueKind.String && batch.TryGetGuid(out var id) && id != Guid.Empty ? id : null;
}

internal sealed class ImportOpeningBalancesHandler(IEnumerable<IMigrationImporter> importers, FinanceDbContext db, RequestContext context, ILegalEntityDirectory legalEntities)
    : ICommandHandler<ImportOpeningBalances, ImportOpeningBalancesResponse>
{
    private sealed record Item(string LegacyId, JsonElement Payload, ImportOpeningBalancePayload Parsed);

    public async Task<Result<ImportOpeningBalancesResponse>> HandleAsync(ImportOpeningBalances command, CancellationToken cancellationToken)
    {
        if (FinanceImportJson.BatchId(command.Request) is not { } batchId
            || !command.Request.TryGetProperty("balances", out var balances) || balances.ValueKind != JsonValueKind.Array || balances.GetArrayLength() == 0)
        {
            return FinanceImportJson.Invalid("batchId and a non-empty balances array are required.");
        }

        var items = new List<Item>();
        var index = 0;
        foreach (var element in balances.EnumerateArray())
        {
            ImportOpeningBalancePayload? parsed = null;
            try
            {
                parsed = element.ValueKind == JsonValueKind.Object ? element.Deserialize<ImportOpeningBalancePayload>(SharedKernelJson.Options) : null;
            }
            catch (JsonException)
            {
                // reported below
            }

            if (parsed is null || string.IsNullOrWhiteSpace(parsed.LegacyId) || parsed.Lines is not { Count: > 0 } || parsed.TrialBalance is null)
            {
                return FinanceImportJson.Invalid($"balances[{index}] needs legacyId, accountingDate, lines and trialBalance.");
            }

            if (items.Any(i => i.LegacyId == parsed.LegacyId))
            {
                return FinanceImportJson.Invalid($"balances[{index}]: legacyId {parsed.LegacyId} appears twice in the request.");
            }

            items.Add(new Item(parsed.LegacyId, element, parsed));
            index++;
        }

        // The importer refuses a balance whose lines do not tie to its legacy totals; the file as a whole is reported per currency.
        var reconciliation = items.GroupBy(i => (i.Parsed.Currency ?? string.Empty).ToUpperInvariant()).Select(g => new
        {
            currency = g.Key.Length == 0 ? "FUNCTIONAL" : g.Key,
            debit = FinanceImportJson.Money(g.Sum(i => i.Parsed.Lines!.Sum(l => l.Debit))),
            credit = FinanceImportJson.Money(g.Sum(i => i.Parsed.Lines!.Sum(l => l.Credit))),
            legacyDebit = FinanceImportJson.Money(g.Sum(i => i.Parsed.TrialBalance!.Debit)),
            legacyCredit = FinanceImportJson.Money(g.Sum(i => i.Parsed.TrialBalance!.Credit)),
        }).ToList();

        var legalEntity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var legacyIds = items.Select(i => i.LegacyId).ToList();
        var existing = await db.MigrationImports.AsNoTracking().Where(m => m.LegalEntityId == legalEntity.Value && legacyIds.Contains(m.LegacyId))
            .ToDictionaryAsync(m => m.LegacyId, m => m.JournalId, StringComparer.Ordinal, cancellationToken).ConfigureAwait(false);
        var importer = importers.OfType<FinanceMigrationImporter>().Single();

        // Pass one validates everything without writing: one refused balance refuses the file whole.
        foreach (var item in items.Where(i => !existing.ContainsKey(i.LegacyId)))
        {
            var check = await importer.ImportAsync(new MigrationImportItem(FinanceImportTypes.OpeningBalance, item.LegacyId, item.Payload), new MigrationImportContext(batchId, true, null), cancellationToken).ConfigureAwait(false);
            if (check.Status == ImportStatus.Failed)
            {
                return FinanceImportJson.Invalid($"{item.LegacyId}: {check.ErrorCode}: {check.Message}");
            }
        }

        var outcomes = new List<object>();
        foreach (var item in items)
        {
            if (existing.TryGetValue(item.LegacyId, out var journalId))
            {
                outcomes.Add(new { legacyId = item.LegacyId, status = "ALREADY_IMPORTED", journalId });
                continue;
            }

            if (context.DryRun)
            {
                outcomes.Add(new { legacyId = item.LegacyId, status = "WOULD_IMPORT", journalId = (Guid?)null });
                continue;
            }

            var result = await importer.ImportAsync(new MigrationImportItem(FinanceImportTypes.OpeningBalance, item.LegacyId, item.Payload), new MigrationImportContext(batchId, false, null), cancellationToken).ConfigureAwait(false);
            if (result.Status == ImportStatus.Failed)
            {
                return FinanceImportJson.Invalid($"{item.LegacyId}: {result.ErrorCode}: {result.Message}");
            }

            outcomes.Add(new { legacyId = item.LegacyId, status = "IMPORTED", journalId = result.CoreId });
        }

        return new ImportOpeningBalancesResponse
        {
            Outcomes = FinanceImportJson.Of(outcomes),
            Reconciliation = FinanceImportJson.Of(new { batchId, dryRun = context.DryRun, balanced = true, byCurrency = reconciliation }),
        };
    }
}

/// <summary>
/// Seeds the earned-premium position of migrated terms: one earning run (marker <c>migration:{batchId}</c>) with an <c>earned_premium</c> row per
/// term whose delta is the legacy earned-to-date, so the first live run earns only the difference. No journal is posted (the legacy earned
/// position is part of the opening balances); the run is still refused in a closed period.
/// </summary>
internal sealed class ImportEarningBaselineHandler(FinanceDbContext db, ReferenceData reference, FinancePeriods periods, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock)
    : ICommandHandler<ImportEarningBaseline, ImportEarningBaselineResponse>
{
    public const string RunByPrefix = "migration:";

    public async Task<Result<ImportEarningBaselineResponse>> HandleAsync(ImportEarningBaseline command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (FinanceImportJson.BatchId(request) is not { } batchId
            || !DateOnly.TryParseExact(FinanceImportJson.Text(request, "asOf"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var asOfDate)
            || !request.TryGetProperty("terms", out var termsElement) || termsElement.ValueKind != JsonValueKind.Array || termsElement.GetArrayLength() == 0)
        {
            return FinanceImportJson.Invalid("batchId, asOf (yyyy-MM-dd) and a non-empty terms array are required.");
        }

        var legalEntity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var code = context.LegalEntity!.Value.Value;
        var profile = await reference.BookProfileAsync(code, cancellationToken).ConfigureAwait(false);
        if (profile is null)
        {
            return FinanceImportJson.Invalid($"Legal entity {code} has no book profile.");
        }

        var asOf = new BusinessDate(asOfDate);
        var period = FinancePeriods.CodeOf(asOf);
        var marker = RunByPrefix + batchId.ToString("D");
        var currency = profile.FunctionalCurrency;
        var rows = new List<EarnedPremiumRow>();
        var seen = new HashSet<(Guid, string)>();
        var index = 0;
        foreach (var term in termsElement.EnumerateArray())
        {
            var (row, error) = Parse(term, profile, currency, asOf, legalEntity.Value);
            if (error is not null)
            {
                return FinanceImportJson.Invalid($"terms[{index}]: {error}");
            }

            if (!seen.Add((row!.PolicyTermId, row.Book)))
            {
                return FinanceImportJson.Invalid($"terms[{index}]: the term appears twice for book {row.Book}.");
            }

            rows.Add(row);
            index++;
        }

        var total = rows.Sum(r => r.EarnedToDate);
        if (request.TryGetProperty("control", out var control) && control.ValueKind == JsonValueKind.Object
            && (!control.TryGetProperty("earnedToDate", out var expected) || !expected.TryGetDecimal(out var expectedTotal) || expectedTotal != total))
        {
            return FinanceImportJson.Invalid($"The terms do not reconcile to the legacy control total: terms sum to {FinanceImportJson.Money(total)}.");
        }

        object View(bool imported, bool dryRun) => new
        {
            batchId, asOf = asOfDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), terms = rows.Count, imported, dryRun, currency = currency.Code, earnedToDate = FinanceImportJson.Money(total),
        };

        var already = await db.EarningRuns.AsNoTracking().AnyAsync(r => r.LegalEntityId == legalEntity.Value && r.RunBy == marker, cancellationToken).ConfigureAwait(false);
        if (already)
        {
            return new ImportEarningBaselineResponse { Outcomes = FinanceImportJson.Of(View(false, false)), Reconciliation = FinanceImportJson.Of(new { status = "ALREADY_IMPORTED", balanced = true }) };
        }

        if (await periods.StateAsync(legalEntity.Value, period, cancellationToken).ConfigureAwait(false) != FinancePeriods.Open)
        {
            return DomainError.Of(ModuleCode.FIN, "PERIOD-LOCKED", $"Period {period} is not open; an earning baseline is recorded into an open period only.");
        }

        if (await db.EarningRuns.AsNoTracking().AnyAsync(r => r.LegalEntityId == legalEntity.Value, cancellationToken).ConfigureAwait(false))
        {
            return FinanceImportJson.Invalid("An earning run already exists; the baseline must be loaded before the first earning run.");
        }

        if (context.DryRun)
        {
            return new ImportEarningBaselineResponse { Outcomes = FinanceImportJson.Of(View(false, true)), Reconciliation = FinanceImportJson.Of(new { status = "WOULD_IMPORT", balanced = true }) };
        }

        await reference.LockAsync($"earning:{legalEntity.Value:N}", cancellationToken).ConfigureAwait(false);
        var runId = Guid.CreateVersion7();
        var now = clock.Now;
        db.EarningRuns.Add(new EarningRunRow
        {
            RunId = runId, LegalEntityId = legalEntity.Value, PeriodCode = period, AsOf = asOf, State = Earning.Done, StartedAt = now, FinishedAt = now, RunBy = marker,
            PoliciesProcessed = rows.Count, TermsSkipped = 0, Currency = currency.Code, EarnedToDate = total, PostedDelta = total, JournalIds = [],
        });
        foreach (var row in rows)
        {
            row.RunId = runId;
        }

        db.EarnedPremiums.AddRange(rows);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new ImportEarningBaselineResponse { Outcomes = FinanceImportJson.Of(View(true, false)), Reconciliation = FinanceImportJson.Of(new { status = "IMPORTED", balanced = true, runId }) };
    }

    private static (EarnedPremiumRow? Row, string? Error) Parse(JsonElement term, BookProfile profile, Currency functional, BusinessDate asOf, Guid legalEntity)
    {
        if (term.ValueKind != JsonValueKind.Object)
        {
            return (null, "must be an object.");
        }

        if (!Guid.TryParse(FinanceImportJson.Text(term, "policyTermId"), out var termId) || termId == Guid.Empty
            || !Guid.TryParse(FinanceImportJson.Text(term, "policyId"), out var policyId) || string.IsNullOrWhiteSpace(FinanceImportJson.Text(term, "policyNumber")))
        {
            return (null, "policyTermId, policyId and policyNumber are required.");
        }

        var book = FinanceImportJson.Text(term, "book") ?? profile.StatutoryBook;
        if (!profile.ActiveBooks.Contains(book, StringComparer.Ordinal))
        {
            return (null, $"book {book} is not an active book of the legal entity.");
        }

        // TODO(hardening): earned premium in another currency than the functional one (needs the migration rate and a per-currency earning run).
        if ((FinanceImportJson.Text(term, "currency") ?? functional.Code) != functional.Code)
        {
            return (null, $"only the functional currency {functional.Code} is imported.");
        }

        if (!DateOnly.TryParseExact(FinanceImportJson.Text(term, "termStart"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
            || !DateOnly.TryParseExact(FinanceImportJson.Text(term, "termEnd"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end) || end <= start)
        {
            return (null, "termStart and termEnd (yyyy-MM-dd, end after start) are required.");
        }

        if (!Number(term, "writtenGross", out var gross) || !Number(term, "earnedToDate", out var earned) || gross < 0m || earned < 0m)
        {
            return (null, "writtenGross and earnedToDate must be non-negative numbers.");
        }

        var net = gross;
        if (term.TryGetProperty("writtenNet", out _) && (!Number(term, "writtenNet", out net) || net < 0m || net > gross))
        {
            return (null, "writtenNet must be between 0 and writtenGross.");
        }

        if (earned > net || !new Money(earned, functional).IsRoundedToMinorUnits || !new Money(gross, functional).IsRoundedToMinorUnits || !new Money(net, functional).IsRoundedToMinorUnits)
        {
            return (null, "earnedToDate cannot exceed the written premium, and amounts may not have more decimals than the currency allows.");
        }

        return (new EarnedPremiumRow
        {
            LegalEntityId = legalEntity, PolicyTermId = termId, Book = book, Currency = functional.Code, PolicyId = policyId, PolicyNumber = FinanceImportJson.Text(term, "policyNumber")!,
            TermStart = new BusinessDate(start), TermEnd = new BusinessDate(end), WrittenGross = gross, WrittenNet = net, DaysEarned = Earning.DaysEarned(start, end, asOf.Value),
            TermDays = Earning.TermDays(start, end), EarnedToDate = earned, Delta = earned,
        }, null);
    }

    private static bool Number(JsonElement element, string name, out decimal value)
    {
        value = 0m;
        return element.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.Number && property.TryGetDecimal(out value);
    }
}

/// <summary>
/// Imports the legacy IFRS 17 group assignments of migrated terms (BO-FIN-14a): <c>{batchId, assignments: [{termId, portfolio, cohort?, profitabilityGroup?, model?,
/// recognitionDate}]}</c>. A term that already has an assignment is left alone (reported SKIPPED_EXISTING); the batch is idempotent and reversed by
/// <c>fin.Import.reverseBatch</c> (a REVERSAL version per imported assignment). Imported groups keep the Unverified legal status.
/// </summary>
internal sealed class ImportIfrs17GroupsHandler(Ifrs17Assigner assigner, FinanceDbContext db, ReferenceData reference, RequestContext context, ILegalEntityDirectory legalEntities)
    : ICommandHandler<ImportIfrs17Groups, ImportIfrs17GroupsResponse>
{
    public async Task<Result<ImportIfrs17GroupsResponse>> HandleAsync(ImportIfrs17Groups command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (FinanceImportJson.BatchId(request) is not { } batchId
            || request.ValueKind != JsonValueKind.Object || !request.TryGetProperty("assignments", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0)
        {
            return FinanceImportJson.Invalid("batchId and a non-empty assignments array are required.");
        }

        var legalEntity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var code = context.LegalEntity!.Value.Value;
        var profile = await reference.BookProfileAsync(code, cancellationToken).ConfigureAwait(false);
        if (profile is null || !profile.ActiveBooks.Contains(Ifrs17.Book, StringComparer.Ordinal))
        {
            return FinanceImportJson.Invalid($"Legal entity {code} has no active IFRS17 book.");
        }

        var parsed = new List<(Guid TermId, string Portfolio, string Cohort, string Profitability, string Model, DateOnly Recognition)>();
        var seen = new HashSet<Guid>();
        var index = 0;
        foreach (var item in list.EnumerateArray())
        {
            var prefix = $"assignments[{index++}]: ";
            var portfolio = FinanceImportJson.Text(item, "portfolio")?.Trim();
            if (!Guid.TryParse(FinanceImportJson.Text(item, "termId"), out var termId) || termId == Guid.Empty || string.IsNullOrEmpty(portfolio)
                || !DateOnly.TryParseExact(FinanceImportJson.Text(item, "recognitionDate"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var recognition))
            {
                return FinanceImportJson.Invalid(prefix + "termId, portfolio and recognitionDate (yyyy-MM-dd) are required.");
            }

            var profitability = (FinanceImportJson.Text(item, "profitabilityGroup") ?? Ifrs17.NoSignificantPossibility).ToUpperInvariant();
            var model = (FinanceImportJson.Text(item, "model") ?? Ifrs17.Paa).ToUpperInvariant();
            if (!Ifrs17.IsProfitabilityGroup(profitability) || model is not (Ifrs17.Paa or Ifrs17.GmmRequired))
            {
                return FinanceImportJson.Invalid(prefix + "profitabilityGroup must be ONEROUS, NO_SIGNIFICANT_POSSIBILITY or REMAINING and model PAA or GMM_REQUIRED.");
            }

            if (!seen.Add(termId))
            {
                return FinanceImportJson.Invalid(prefix + "the term appears twice.");
            }

            var cohort = FinanceImportJson.Text(item, "cohort")?.Trim();
            parsed.Add((termId, portfolio, string.IsNullOrEmpty(cohort) ? Ifrs17.Cohort(recognition) : cohort, profitability, model, recognition));
        }

        if (await db.Ifrs17Assignments.AsNoTracking().AnyAsync(a => a.LegalEntityId == legalEntity.Value && a.ImportBatchId == batchId, cancellationToken).ConfigureAwait(false))
        {
            return new ImportIfrs17GroupsResponse
            {
                Outcomes = FinanceImportJson.Of(new { batchId, imported = 0, dryRun = false }),
                Reconciliation = FinanceImportJson.Of(new { status = "ALREADY_IMPORTED", assignments = parsed.Count }),
            };
        }

        var termIds = parsed.Select(p => p.TermId).ToList();
        var existing = (await db.Ifrs17Assignments.AsNoTracking().Where(a => a.LegalEntityId == legalEntity.Value && a.SubjectKind == Ifrs17.SubjectTerm && termIds.Contains(a.SubjectId))
            .Select(a => a.SubjectId).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();
        var outcomes = new List<object>();
        var imported = 0;
        foreach (var p in parsed)
        {
            if (existing.Contains(p.TermId))
            {
                outcomes.Add(new { termId = p.TermId, status = "SKIPPED_EXISTING" });
                continue;
            }

            if (!context.DryRun)
            {
                var paa = p.Model == Ifrs17.Paa;
                var group = await assigner.GroupAsync(
                    legalEntity.Value, Ifrs17.Issued, p.Portfolio, p.Cohort, p.Profitability, p.Model, profile.FunctionalCurrency.Code, paa, p.Recognition, null, cancellationToken).ConfigureAwait(false);
                var row = assigner.NewRow(legalEntity.Value, Ifrs17.SubjectTerm, p.TermId, 1, Ifrs17.AssignmentEntry, group.GroupId, p.Recognition, Ifrs17.ImportRuleId, Ifrs17.DefaultDecisionTable);
                row.ImportBatchId = batchId;
                db.Ifrs17Assignments.Add(row);
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                assigner.Publish(row, group);
            }

            imported++;
            outcomes.Add(new { termId = p.TermId, status = context.DryRun ? "WOULD_IMPORT" : "IMPORTED" });
        }

        return new ImportIfrs17GroupsResponse
        {
            Outcomes = FinanceImportJson.Of(new { batchId, imported, dryRun = context.DryRun, items = outcomes }),
            Reconciliation = FinanceImportJson.Of(new { status = context.DryRun ? "WOULD_IMPORT" : "IMPORTED", assignments = parsed.Count, skipped = parsed.Count - imported }),
        };
    }
}

/// <summary>LIC needs the group tables of BO-FIN-14a (same as the groups).</summary>
internal sealed class ImportLicHandler : ICommandHandler<ImportLic, ImportLicResponse>
{
    // TODO(hardening): import the legacy liability for incurred claims per group once BO-FIN-14a lands.
    public Task<Result<ImportLicResponse>> HandleAsync(ImportLic command, CancellationToken cancellationToken) =>
        Task.FromResult<Result<ImportLicResponse>>(DomainError.Of(ModuleCode.FIN, "NOT-AVAILABLE", "LIC import needs the IFRS 17 group tables of BO-FIN-14a."));
}

internal sealed class ImportReverseBatchHandler(IEnumerable<IMigrationReverser> reversers, FinanceDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, Ifrs17Assigner assigner)
    : ICommandHandler<ImportReverseBatch, ImportReverseBatchResponse>
{
    public async Task<Result<ImportReverseBatchResponse>> HandleAsync(ImportReverseBatch command, CancellationToken cancellationToken)
    {
        if (command.BatchId == Guid.Empty)
        {
            return FinanceImportJson.Invalid("batchId is required.");
        }

        var legalEntity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var reverser = reversers.OfType<FinanceMigrationReverser>().Single();

        // Check first: a batch with one blocked opening balance is refused whole and nothing is posted (D-SL6-05).
        var check = await reverser.ReverseAsync(command.BatchId, true, cancellationToken).ConfigureAwait(false);
        var blocked = check.Where(o => !o.Reversed).ToList();
        if (blocked.Count > 0)
        {
            var detail = string.Join("; ", blocked.Select(o => $"{o.CoreId}: {o.Message}"));
            return blocked.Any(o => o.Message == FinanceMigrationReverser.PeriodClosed)
                ? DomainError.Of(ModuleCode.FIN, "PERIOD-LOCKED", $"Batch {command.BatchId} cannot be reversed: {detail}")
                : DomainError.Of(ModuleCode.FIN, "IMPORT-REVERSAL-BLOCKED", $"Batch {command.BatchId} cannot be reversed: {detail}");
        }

        if (!context.DryRun)
        {
            var outcomes = await reverser.ReverseAsync(command.BatchId, false, cancellationToken).ConfigureAwait(false);
            if (outcomes.Any(o => !o.Reversed))
            {
                return DomainError.Of(ModuleCode.FIN, "IMPORT-REVERSAL-BLOCKED", $"Batch {command.BatchId}: activity appeared during the reversal.");
            }
        }

        var imported = await db.MigrationImports.AsNoTracking().Where(m => m.BatchId == command.BatchId && m.LegalEntityId == legalEntity.Value).Select(m => m.JournalId).ToListAsync(cancellationToken).ConfigureAwait(false);
        var reversals = await db.Journals.AsNoTracking().Where(j => j.ReversesJournalId != null && imported.Contains(j.ReversesJournalId.Value))
            .Select(j => new { Original = j.ReversesJournalId!.Value, j.JournalId, j.JournalNumber, j.AccountingDate }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var reversalJournals = imported.Select(id =>
        {
            var reversal = reversals.FirstOrDefault(r => r.Original == id);
            return new
            {
                originalJournalId = id,
                reversalJournalId = reversal?.JournalId,
                reversalJournalNumber = reversal?.JournalNumber,
                accountingDate = reversal?.AccountingDate.ToString(),
                status = reversal is not null ? "REVERSED" : "WOULD_REVERSE",
            };
        }).ToList();

        // The IFRS 17 assignments the batch imported are superseded by a REVERSAL version (versions are never deleted); a repeat finds them already superseded.
        var batchAssignments = await db.Ifrs17Assignments.Where(a => a.LegalEntityId == legalEntity.Value && a.ImportBatchId == command.BatchId && a.EntryKind == Ifrs17.AssignmentEntry)
            .OrderBy(a => a.SubjectId).ToListAsync(cancellationToken).ConfigureAwait(false);
        var superseded = new List<object>();
        foreach (var batchRow in batchAssignments)
        {
            var latest = await db.Ifrs17Assignments.AsNoTracking().Where(a => a.LegalEntityId == legalEntity.Value && a.SubjectKind == batchRow.SubjectKind && a.SubjectId == batchRow.SubjectId)
                .OrderByDescending(a => a.Version).FirstAsync(cancellationToken).ConfigureAwait(false);
            var done = latest.EntryKind == Ifrs17.ReversalEntry;
            if (!done && !context.DryRun)
            {
                var reversal = assigner.NewRow(legalEntity.Value, batchRow.SubjectKind, batchRow.SubjectId, latest.Version + 1, Ifrs17.ReversalEntry, latest.GroupId, latest.RecognitionDate.Value, Ifrs17.ImportRuleId, Ifrs17.DefaultDecisionTable);
                reversal.CorrectionReason = $"Import batch {command.BatchId:D} reversed.";
                db.Ifrs17Assignments.Add(reversal);
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }

            superseded.Add(new { subjectId = batchRow.SubjectId, groupId = latest.GroupId, status = done || !context.DryRun ? "SUPERSEDED" : "WOULD_SUPERSEDE" });
        }

        return new ImportReverseBatchResponse
        {
            ReversalJournals = FinanceImportJson.Of(new { batchId = command.BatchId, dryRun = context.DryRun, journals = reversalJournals }),
            SupersededAssignments = FinanceImportJson.Of(superseded),
        };
    }
}

/// <summary>
/// Functional-currency changeover plan: previews the ledger balance of every account in the old currency converted at the plan's rate. Nothing is
/// posted. TODO(hardening): the apply step (paired conversion journals per account, closed-period guard) once a changeover market exists.
/// </summary>
internal sealed class ImportConvertCurrencyHandler(FinanceDbContext db, RequestContext context, ILegalEntityDirectory legalEntities)
    : ICommandHandler<ImportConvertCurrency, ImportConvertCurrencyResponse>
{
    public async Task<Result<ImportConvertCurrencyResponse>> HandleAsync(ImportConvertCurrency command, CancellationToken cancellationToken)
    {
        // The contract carries only a plan id; the plan itself (fromCurrency, toCurrency, rate) is the request's extension member "plan".
        if (command.Plan is not { ValueKind: JsonValueKind.Object } plan
            || !Currency.TryFromCode(FinanceImportJson.Text(plan, "fromCurrency"), out var from) || !Currency.TryFromCode(FinanceImportJson.Text(plan, "toCurrency"), out var to) || from == to
            || !plan.TryGetProperty("rate", out var rateElement) || !rateElement.TryGetDecimal(out var rate) || rate <= 0m)
        {
            return FinanceImportJson.Invalid("plan needs fromCurrency, a different toCurrency and a positive rate.");
        }

        var legalEntity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var rows = await db.JournalLines.AsNoTracking().Where(l => l.LegalEntityId == legalEntity.Value && l.Currency == from.Code)
            .GroupBy(l => new { l.Book, l.AccountCode })
            .Select(g => new { g.Key.Book, g.Key.AccountCode, Net = g.Sum(l => l.Side == Sides.Debit ? l.Amount : -l.Amount) })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var preview = rows.Where(l => l.Net != 0m).OrderBy(l => l.Book, StringComparer.Ordinal).ThenBy(l => l.AccountCode, StringComparer.Ordinal)
            .Select(l => new { book = l.Book, account = l.AccountCode, balanceBefore = l.Net, balanceAfter = DecimalRounding.RoundTo(l.Net * rate, to.MinorUnits, DecimalRounding.DefaultMoneyMode) }).ToList();
        return new ImportConvertCurrencyResponse
        {
            ConversionJournals = FinanceImportJson.Of(new { fromCurrency = from.Code, toCurrency = to.Code, rate, applied = false, accountCount = preview.Count, accounts = preview }),
            Reconciliation = FinanceImportJson.Of(new { totalBefore = preview.Sum(l => l.balanceBefore), totalAfter = preview.Sum(l => l.balanceAfter), note = "Preview only: nothing is posted." }),
        };
    }
}
