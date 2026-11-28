using System.Globalization;
using System.Text.Json;
using CoreIns.Modules.Rating.Authority;
using CoreIns.Modules.Rating.Contracts.Api;
using CoreIns.Modules.Rating.Domain;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Contracts.Api;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Persistence;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using Dapper;
using Microsoft.Extensions.Logging;

namespace CoreIns.Modules.Rating.Services;

/// <summary>The outcome of running the golden suites of a product against one artefact.</summary>
internal sealed record GoldenEvaluation(string ProductCode, IReadOnlyList<GoldenSuiteResult> Suites, IReadOnlyList<GoldenCaseResult> Cases)
{
    /// <summary>True when at least one case ran and every case passed. A product without golden cases has nothing to prove, so it does not pass (but does not block either: see <see cref="Blocks"/>).</summary>
    public bool Passed => Cases.Count > 0 && Cases.All(c => c.Passed);

    /// <summary>A failing case blocks submit (D-REG-03); a product with no golden cases is not guarded.</summary>
    public bool Blocks => Cases.Any(c => !c.Passed);
}

/// <summary>A proposal stored in <c>rat.golden_rebaseline.proposals</c>.</summary>
internal sealed record RebaselineProposal(string Suite, string CaseCode, string Expected, string Proposed);

/// <summary>
/// Golden test suites of the rating tariff (BO-RAT-07, REQ-RAT-185..196): fixed risks with expected premiums, run against any built artefact.
/// The engine is the production engine; the expected numbers are data. Expected values change only through an approved rebaseline.
/// </summary>
internal sealed partial class GoldenSuiteService(
    DbSession session, RatingStore store, RequestContext context, IClock clock, IPlatformApprovalService approvals, ILogger<GoldenSuiteService> logger)
{
    private sealed class CaseRecord
    {
        public Guid CaseId { get; set; }

        public string Suite { get; set; } = string.Empty;

        public string CaseCode { get; set; } = string.Empty;

        public string Description { get; set; } = string.Empty;

        public string RiskInput { get; set; } = "{}";

        public string Coverage { get; set; } = string.Empty;

        public DateTime BasisDate { get; set; }

        public decimal ExpectedPremium { get; set; }
    }

    private sealed class PendingRebaseline
    {
        public Guid RebaselineId { get; set; }

        public string Proposals { get; set; } = "[]";

        public Guid ApprovalRequestId { get; set; }

        public string PayloadHash { get; set; } = string.Empty;
    }

    public static ObjectRef Subject(Guid rebaselineId) => new(ModuleCode.RAT, RatingAuthorityTypes.GoldenRebaselineSubjectType, rebaselineId.ToString("D"));

    /// <summary>Runs the cases of the artefact's product (all suites, or the named ones) against the artefact; null when the artefact is unknown.</summary>
    public async Task<GoldenEvaluation?> EvaluateAsync(string artefactHash, IReadOnlyList<string>? suites, CancellationToken cancellationToken)
    {
        var artefact = await store.LoadAsync(artefactHash, cancellationToken).ConfigureAwait(false);
        if (artefact is null)
        {
            return null;
        }

        var product = artefact.Definition.ProductCode;
        await ApplyDecidedRebaselinesAsync(product, cancellationToken).ConfigureAwait(false);
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = (await connection.QueryAsync<CaseRecord>(new CommandDefinition(
            """
            SELECT case_id AS CaseId, suite AS Suite, case_code AS CaseCode, description AS Description, risk_input::text AS RiskInput, coverage AS Coverage,
                   basis_date AS BasisDate, expected_premium AS ExpectedPremium
              FROM rat.golden_case
             WHERE product_code = @product AND (cardinality(@suites) = 0 OR suite = ANY(@suites))
             ORDER BY suite, case_code
            """,
            new { product, suites = suites is { Count: > 0 } ? suites.ToArray() : [] }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        var cases = new List<GoldenCaseResult>();
        foreach (var row in rows)
        {
            decimal? actual = null;
            string? error = null;
            try
            {
                var risk = MotorRisk.Parse(JsonDocument.Parse(row.RiskInput).RootElement, "golden");
                actual = RatingEngine.RateCoverage(artefact, risk, row.Coverage, DateOnly.FromDateTime(row.BasisDate)).Premium;
            }
            catch (DomainException ex)
            {
                error = ex.Error.Detail ?? ex.Error.Code.Value;
            }

            cases.Add(new GoldenCaseResult
            {
                Suite = row.Suite, CaseCode = row.CaseCode, Description = row.Description, Coverage = row.Coverage, ExpectedPremium = row.ExpectedPremium,
                ActualPremium = actual, Passed = actual == row.ExpectedPremium, Error = error,
            });
        }

        var results = cases.GroupBy(c => c.Suite, StringComparer.Ordinal).Select(g => new GoldenSuiteResult
        {
            Suite = g.Key, Total = g.Count(), Passed = g.Count(c => c.Passed), FailedCases = [.. g.Where(c => !c.Passed).Select(c => c.CaseCode)],
        }).ToList();
        return new GoldenEvaluation(product, results, cases);
    }

    /// <summary>
    /// Applies the proposals whose PLT approval has been approved (expected value and baseline version change) and closes the rejected ones.
    /// Called before every run, so the first reader after the decision sees the new baseline.
    /// </summary>
    public async Task ApplyDecidedRebaselinesAsync(string productCode, CancellationToken cancellationToken)
    {
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var pending = (await connection.QueryAsync<PendingRebaseline>(new CommandDefinition(
            """
            SELECT rebaseline_id AS RebaselineId, proposals::text AS Proposals, approval_request_id AS ApprovalRequestId, payload_hash AS PayloadHash
              FROM rat.golden_rebaseline WHERE product_code = @productCode AND status = 'PENDING' ORDER BY requested_at FOR UPDATE
            """,
            new { productCode }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();
        foreach (var item in pending)
        {
            ApprovalVerifyForExecutionResponse verified;
            try
            {
                verified = await approvals.VerifyForExecutionAsync(
                    new ApprovalVerifyForExecutionRequest
                    {
                        RequestId = item.ApprovalRequestId, Hash = Sha256Hash.Parse(item.PayloadHash), Type = RatingAuthorityTypes.GoldenRebaselineApprovalType,
                        ObjectRef = Subject(item.RebaselineId),
                    },
                    cancellationToken).ConfigureAwait(false);
            }
            catch (DomainException ex)
            {
                LogNotVerified(logger, item.RebaselineId, ex.Error.Code.Value);
                continue;
            }

            var now = clock.Now.ToUtcDateTime();
            if (verified.Ok
                && verified.Authority.Type == RatingAuthorityTypes.Release.Value
                && verified.Authority.Codes?.GetValueOrDefault(RatingAuthorityTypes.ProductDimension) == productCode)
            {
                foreach (var p in JsonSerializer.Deserialize<List<RebaselineProposal>>(item.Proposals, ProposalJson) ?? [])
                {
                    await connection.ExecuteAsync(new CommandDefinition(
                        """
                        UPDATE rat.golden_case SET expected_premium = @proposed, baseline_version = baseline_version + 1, updated_at = @now, updated_by = @actor
                         WHERE product_code = @productCode AND suite = @suite AND case_code = @caseCode
                        """,
                        new
                        {
                            proposed = decimal.Parse(p.Proposed, CultureInfo.InvariantCulture), now, actor = context.Actor.ToString(), productCode, suite = p.Suite, caseCode = p.CaseCode,
                        }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
                }

                await CloseAsync(item.RebaselineId, "APPLIED", now, cancellationToken).ConfigureAwait(false);
            }
            else if (verified.Status == ApprovalStatus.Rejected)
            {
                await CloseAsync(item.RebaselineId, "REJECTED", now, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public static JsonSerializerOptions ProposalJson { get; } = new(JsonSerializerDefaults.Web);

    private async Task CloseAsync(Guid rebaselineId, string status, DateTime now, CancellationToken cancellationToken)
    {
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition(
            "UPDATE rat.golden_rebaseline SET status = @status, decided_at = @now WHERE rebaseline_id = @rebaselineId AND status = 'PENDING'",
            new { status, now, rebaselineId }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Golden rebaseline {RebaselineId} is not yet verifiable: {Reason}")]
    private static partial void LogNotVerified(ILogger logger, Guid rebaselineId, string reason);
}
