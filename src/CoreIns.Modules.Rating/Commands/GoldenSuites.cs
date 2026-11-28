using System.Text.Json;
using CoreIns.Modules.Rating.Authority;
using CoreIns.Modules.Rating.Contracts.Api;
using CoreIns.Modules.Rating.Services;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Contracts.Api;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Persistence;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Json;
using CoreIns.SharedKernel.Results;
using Dapper;
using FluentValidation;

namespace CoreIns.Modules.Rating.Commands;

/// <summary>Shared pieces of the golden-suite commands (BO-RAT-07).</summary>
internal static class GoldenSupport
{
    public static DomainError UnknownArtefact() => DomainError.Of(ModuleCode.RAT, "UNKNOWN-ARTEFACT", "The rating artefact does not exist.");

    public static GoldenSuiteRunResponse.OutcomeValue OutcomeOf(GoldenEvaluation evaluation) =>
        evaluation.Passed ? GoldenSuiteRunResponse.OutcomeValue.Passed : GoldenSuiteRunResponse.OutcomeValue.Failed;

    /// <summary>Stores the run record and returns its id.</summary>
    public static async Task<Guid> RecordRunAsync(
        DbSession session, RequestContext context, IClock clock, ILegalEntityDirectory legalEntities, string artefactHash, GoldenEvaluation evaluation, CancellationToken cancellationToken)
    {
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var runId = EntityIds.NewGuid();
        await connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO rat.golden_run (run_id, legal_entity_id, artefact_hash, product_code, outcome, results, run_at, run_by)
            VALUES (@runId, @legalEntity, @hash, @product, @outcome, @results::jsonb, @now, @actor)
            """,
            new
            {
                runId, legalEntity = LifecycleSupport.LegalEntityOf(context, legalEntities), hash = artefactHash, product = evaluation.ProductCode,
                outcome = evaluation.Passed ? "PASSED" : "FAILED", results = JsonSerializer.Serialize(evaluation.Suites, SharedKernelJson.Options),
                now = clock.Now.ToUtcDateTime(), actor = context.Actor.ToString(),
            }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return runId;
    }
}

// ---------------------------------------------------------------------------------------------------------------------------------
// rat.GoldenSuite.run

internal sealed record RunGoldenSuite(GoldenSuiteRunRequest Request) : ICommand<GoldenSuiteRunResponse>;

internal sealed class RunGoldenSuiteValidator : AbstractValidator<RunGoldenSuite>
{
    public RunGoldenSuiteValidator()
    {
        RuleFor(c => c.Request.Suites).Must(s => s is null || s.Count <= 20).WithMessage("At most 20 suites.");
    }
}

internal sealed class RunGoldenSuiteHandler(
    DbSession session, RequestContext context, IClock clock, ILegalEntityDirectory legalEntities, GoldenSuiteService golden) : ICommandHandler<RunGoldenSuite, GoldenSuiteRunResponse>
{
    public async Task<Result<GoldenSuiteRunResponse>> HandleAsync(RunGoldenSuite command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var evaluation = await golden.EvaluateAsync(request.ArtefactHash.Value, request.Suites, cancellationToken).ConfigureAwait(false);
        if (evaluation is null)
        {
            return GoldenSupport.UnknownArtefact();
        }

        var runId = await GoldenSupport.RecordRunAsync(session, context, clock, legalEntities, request.ArtefactHash.Value, evaluation, cancellationToken).ConfigureAwait(false);
        return new GoldenSuiteRunResponse
        {
            RunId = runId, ArtefactHash = request.ArtefactHash, Outcome = GoldenSupport.OutcomeOf(evaluation), Results = evaluation.Suites, Cases = evaluation.Cases,
        };
    }
}

internal sealed class RunGoldenSuiteAuditor : ICommandAuditor<RunGoldenSuite, GoldenSuiteRunResponse>
{
    public CommandAuditFacts Describe(RunGoldenSuite command, Result<GoldenSuiteRunResponse>? result) => new()
    {
        ObjectRef = new ObjectRef(ModuleCode.RAT, "RatingArtifact", command.Request.ArtefactHash.Value),
        BusinessKeys = BusinessKeys.Empty.With("artefactHash", command.Request.ArtefactHash.Value),
        Changes = result is { IsSuccess: true } ok ? AuditDiff.Compute(null, new { goldenRun = ok.Value.RunId, outcome = ok.Value.Outcome.ToString() }) : [],
    };
}

// ---------------------------------------------------------------------------------------------------------------------------------
// rat.GoldenSuite.requestRebaseline

internal sealed record RequestGoldenRebaseline(GoldenSuiteRequestRebaselineRequest Request) : ICommand<GoldenSuiteRequestRebaselineResponse>;

internal sealed class RequestGoldenRebaselineValidator : AbstractValidator<RequestGoldenRebaseline>
{
    public RequestGoldenRebaselineValidator()
    {
        RuleFor(c => c.Request.Reason).NotEmpty().MaximumLength(500);
        RuleFor(c => c.Request.Suites).Must(s => s is null || s.Count <= 20).WithMessage("At most 20 suites.");
    }
}

/// <summary>
/// Turns the failing cases of a run into a proposal (current expected value, proposed value = what the artefact rates) and opens a PLT approval
/// (type RAT.GoldenRebaseline, authority RAT.RELEASE for the product and jurisdiction). The proposal is bound by hash, so the approval
/// covers exactly these values; the expected values change when the approval is approved (<see cref="GoldenSuiteService.ApplyDecidedRebaselinesAsync"/>).
/// </summary>
internal sealed class RequestGoldenRebaselineHandler(
    DbSession session, RequestContext context, IClock clock, ILegalEntityDirectory legalEntities, GoldenSuiteService golden, IPlatformApprovalService approvals)
    : ICommandHandler<RequestGoldenRebaseline, GoldenSuiteRequestRebaselineResponse>
{
    public async Task<Result<GoldenSuiteRequestRebaselineResponse>> HandleAsync(RequestGoldenRebaseline command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var hash = request.ArtefactHash.Value;
        var evaluation = await golden.EvaluateAsync(hash, request.Suites, cancellationToken).ConfigureAwait(false);
        if (evaluation is null)
        {
            return GoldenSupport.UnknownArtefact();
        }

        var changed = evaluation.Cases.Where(c => !c.Passed).ToList();
        if (changed.Count == 0)
        {
            return DomainError.Of(ModuleCode.RAT, "GOLDEN-NOTHING-TO-REBASELINE", "Every golden case passes; there is nothing to rebaseline.");
        }

        if (changed.Any(c => c.ActualPremium is null))
        {
            return DomainError.Of(ModuleCode.RAT, "EVIDENCE-INCOMPLETE", "A golden case cannot be rated by this artefact; fix the artefact instead of rebaselining.");
        }

        var proposals = changed.Select(c => new RebaselineProposal(
            c.Suite, c.CaseCode, c.ExpectedPremium.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
            c.ActualPremium!.Value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture))).ToList();
        var runId = await GoldenSupport.RecordRunAsync(session, context, clock, legalEntities, hash, evaluation, cancellationToken).ConfigureAwait(false);
        var legalEntityId = LifecycleSupport.LegalEntityOf(context, legalEntities);
        var jurisdiction = context.Jurisdiction?.Value ?? "GR";
        var rebaselineId = EntityIds.NewGuid();
        var payloadHash = CanonicalJson.HashOf(
            new { type = RatingAuthorityTypes.GoldenRebaselineApprovalType, legalEntity = legalEntityId, product = evaluation.ProductCode, artefactHash = hash, proposals },
            SharedKernelJson.Options);
        var maker = LifecycleSupport.ActorKey(context.Actor);
        var editors = new List<string> { maker };
        if (context.OnBehalfOf is { } principal)
        {
            editors.Add(LifecycleSupport.ActorKey(principal));
        }

        ApprovalRequestResponse approval;
        try
        {
            approval = await approvals.RequestAsync(
                new ApprovalRequestRequest
                {
                    Type = RatingAuthorityTypes.GoldenRebaselineApprovalType,
                    ObjectRef = GoldenSuiteService.Subject(rebaselineId),
                    PayloadHash = payloadHash,
                    Diff = JsonSerializer.SerializeToElement(new { proposals }, SharedKernelJson.Options),
                    Editors = editors,
                    Authority = new ApprovalAuthority
                    {
                        Type = RatingAuthorityTypes.Release.Value,
                        Codes = new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            [RatingAuthorityTypes.ProductDimension] = evaluation.ProductCode,
                            [RatingAuthorityTypes.JurisdictionDimension] = jurisdiction,
                        },
                    },
                    ReferralRole = RatingAuthorityTypes.CheckerRole,
                    Reason = request.Reason,
                },
                CommandOptions.New(),
                cancellationToken).ConfigureAwait(false);
        }
        catch (DomainException ex)
        {
            return ex.Error;
        }

        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO rat.golden_rebaseline (rebaseline_id, legal_entity_id, run_id, artefact_hash, product_code, proposals, reason, payload_hash, approval_request_id,
                status, requested_at, requested_by)
            VALUES (@rebaselineId, @legalEntityId, @runId, @hash, @product, @proposals::jsonb, @reason, @payloadHash, @approval, 'PENDING', @now, @maker)
            """,
            new
            {
                rebaselineId, legalEntityId, runId, hash, product = evaluation.ProductCode, proposals = JsonSerializer.Serialize(proposals, GoldenSuiteService.ProposalJson),
                reason = request.Reason, payloadHash = payloadHash.Value, approval = approval.Request.RequestId, now = clock.Now.ToUtcDateTime(), maker,
            }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return new GoldenSuiteRequestRebaselineResponse
        {
            RunId = runId, RebaselineId = rebaselineId, ApprovalRequestId = approval.Request.RequestId.ToString("D"),
            Status = GoldenSuiteRequestRebaselineResponse.StatusValue.Pending, Results = changed,
        };
    }
}

internal sealed class RequestGoldenRebaselineAuditor : ICommandAuditor<RequestGoldenRebaseline, GoldenSuiteRequestRebaselineResponse>
{
    public CommandAuditFacts Describe(RequestGoldenRebaseline command, Result<GoldenSuiteRequestRebaselineResponse>? result) => new()
    {
        ObjectRef = new ObjectRef(ModuleCode.RAT, "RatingArtifact", command.Request.ArtefactHash.Value),
        BusinessKeys = BusinessKeys.Empty.With("artefactHash", command.Request.ArtefactHash.Value),
        Changes = result is { IsSuccess: true } ok ? AuditDiff.Compute(null, new { rebaseline = ok.Value.RebaselineId, status = "PENDING" }) : [],
    };
}
