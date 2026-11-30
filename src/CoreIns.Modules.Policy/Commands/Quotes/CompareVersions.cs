using CoreIns.Modules.Policy.Contracts.Api;
using CoreIns.Modules.Policy.Domain;
using CoreIns.Modules.Policy.Persistence;
using CoreIns.Platform.Context;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Policy.Commands.Quotes;

/// <summary>
/// <c>pol.Job.compareVersions</c> (REQ-POL-151): the field-level difference of two quote versions of a job, read-only. The risk trees are
/// compared element by element and field by field (<see cref="RiskTreeJson.Diff"/>), the rated charge lines by element, coverage and
/// charge type, and the premium, taxes and total of both are returned with their difference (exact decimal subtraction, no rounding).
/// Swapping source and target mirrors the result.
/// </summary>
internal sealed class VersionComparer(PolicyDbContext db, RequestContext context, ILegalEntityDirectory legalEntities)
{
    public async Task<Result<JobCompareVersionsResponse>> CompareAsync(JobCompareVersionsRequest request, CancellationToken cancellationToken)
    {
        if (request.SourceVersion is < 1 or > QuoteVersioning.MaxVersions || request.TargetVersion is < 1 or > QuoteVersioning.MaxVersions)
        {
            return DomainError.Of(ModuleCode.POL, "VALIDATION", $"Version numbers run from 1 to {QuoteVersioning.MaxVersions}.");
        }

        var legalEntity = JobSupport.LegalEntity(context, legalEntities);
        var job = await db.Jobs.AsNoTracking().SingleOrDefaultAsync(j => j.JobId == request.JobId && j.LegalEntityId == legalEntity, cancellationToken).ConfigureAwait(false);
        if (job is null)
        {
            return JobSupport.NotFound("job");
        }

        var versions = await db.QuoteVersions.AsNoTracking()
            .Where(v => v.JobId == job.JobId && (v.VersionNo == request.SourceVersion || v.VersionNo == request.TargetVersion)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var source = versions.FirstOrDefault(v => v.VersionNo == request.SourceVersion);
        var target = versions.FirstOrDefault(v => v.VersionNo == request.TargetVersion);
        if (source is null || target is null)
        {
            return JobSupport.NotFound("quote version");
        }

        var risk = RiskTreeJson.Diff(RiskTreeJson.Parse(source.RiskTree), RiskTreeJson.Parse(target.RiskTree));
        var charges = ChargeDiff(source, target);
        var currency = Currency.FromCode(job.Currency);
        var left = Totals(source, currency);
        var right = Totals(target, currency);
        var difference = new JobVersionTotals
        {
            Premium = Minus(left.Premium, right.Premium),
            Taxes = Minus(left.Taxes, right.Taxes),
            Total = Minus(left.Total, right.Total),
        };

        return new JobCompareVersionsResponse
        {
            JobId = job.JobId,
            SourceVersion = source.VersionNo,
            TargetVersion = target.VersionNo,
            Identical = risk.Count == 0 && charges.Count == 0,
            RiskChanges = [.. risk.Select(Map)],
            ChargeChanges = charges,
            Source = left,
            Target = right,
            Difference = difference.Premium is null && difference.Taxes is null && difference.Total is null ? null : difference,
        };
    }

    private static JobFieldChange Map(TreeChange c) => new()
    {
        Path = c.Path,
        Section = c.Section switch
        {
            "vehicles" => JobFieldChange.SectionValue.Vehicles,
            "drivers" => JobFieldChange.SectionValue.Drivers,
            "coverages" => JobFieldChange.SectionValue.Coverages,
            _ => JobFieldChange.SectionValue.QuestionSets,
        },
        ElementKey = c.ElementKey,
        Field = c.Field,
        Change = c.Change switch
        {
            "ADDED" => JobFieldChange.ChangeValue.Added,
            "REMOVED" => JobFieldChange.ChangeValue.Removed,
            _ => JobFieldChange.ChangeValue.Changed,
        },
        Before = c.Before,
        After = c.After,
    };

    private static JobVersionTotals Totals(QuoteVersionRow v, Currency currency) => new()
    {
        Premium = v.Premium is { } p ? new Money(JobSupport.Exact(p), currency) : null,
        Taxes = v.Taxes is { } t ? new Money(JobSupport.Exact(t), currency) : null,
        Total = v.Total is { } total ? new Money(JobSupport.Exact(total), currency) : null,
    };

    private static Money? Minus(Money? before, Money? after) => before is { } a && after is { } b ? b - a : null;

    private static List<JobChargeChange> ChargeDiff(QuoteVersionRow source, QuoteVersionRow target)
    {
        static Dictionary<(string, string, string), ChargeLine> Lines(QuoteVersionRow v) =>
            v.Charges is null
                ? []
                : JobSupport.FromJson<List<ChargeLine>>(v.Charges).GroupBy(l => (l.ElementLocator, l.CoverageCode, l.ChargeType)).ToDictionary(g => g.Key, g => g.Last());

        var a = Lines(source);
        var b = Lines(target);
        var result = new List<JobChargeChange>();
        foreach (var key in a.Keys.Union(b.Keys).Order())
        {
            var hasA = a.TryGetValue(key, out var left);
            var hasB = b.TryGetValue(key, out var right);
            if (hasA && hasB && left!.Amount == right!.Amount && left.AnnualRate == right.AnnualRate)
            {
                continue;
            }

            result.Add(new JobChargeChange
            {
                ElementLocator = key.Item1,
                CoverageCode = key.Item2,
                ChargeType = key.Item3,
                Change = hasA && hasB ? JobChargeChange.ChangeValue.Changed : hasA ? JobChargeChange.ChangeValue.Removed : JobChargeChange.ChangeValue.Added,
                BeforeAmount = hasA ? left!.Amount : null,
                AfterAmount = hasB ? right!.Amount : null,
                BeforeAnnualRate = hasA ? left!.AnnualRate : null,
                AfterAnnualRate = hasB ? right!.AnnualRate : null,
            });
        }

        return result;
    }
}
