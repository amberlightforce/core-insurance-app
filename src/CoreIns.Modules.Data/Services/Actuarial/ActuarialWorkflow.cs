using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CoreIns.Modules.Data.Contracts.Api;
using CoreIns.Modules.Data.Persistence;
using CoreIns.Modules.Finance.Contracts;
using CoreIns.Modules.Finance.Contracts.Api;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Data.Services.Actuarial;

/// <summary>The run states (BO-DAT-09).</summary>
internal static class ActuarialRunStatus
{
    public const string Open = "OPEN";
    public const string ResultInvalid = "RESULT_INVALID";
    public const string ResultSubmitted = "RESULT_SUBMITTED";
    public const string Superseded = "SUPERSEDED";
}

/// <summary>
/// Actuarial supply to FIN (BO-DAT-09): input set (FIN extract reconciled to FIN's control totals), run (one open run per valuation date),
/// result set (passed to <c>fin.ActuarialResults.submit</c>, which validates and holds it for maker-checker approval) and supersede.
/// DAT posts no journals; the result-set lines are adjustments to post (positive increases the provision), never target balances.
/// </summary>
internal sealed class ActuarialWorkflow(
    DataDbContext db, RequestContext context, IClock clock, IFinanceActuarialInputsService finInputs, IFinanceActuarialResultsService finResults)
{
    private static DomainError Err(string code, string message) => DomainError.Of(ModuleCode.DAT, code, message);

    private static DomainError Invalid(string message) => DomainError.Of(ModuleCode.DAT, PlatformErrors.Validation, message);

    private string Actor => $"{context.Actor.KindCode}:{context.Actor.Id}";

    /// <summary>Splits "featureKey@version".</summary>
    public static bool TryModel(string? text, out string feature, out string version)
    {
        feature = version = string.Empty;
        var at = text?.LastIndexOf('@') ?? -1;
        if (text is null || at <= 0 || at == text.Length - 1)
        {
            return false;
        }

        feature = text[..at].Trim();
        version = text[(at + 1)..].Trim();
        return feature.Length > 0 && version.Length > 0;
    }

    /// <summary>Problems that stop an extract from reconciling with FIN's own control totals (DAT-ERR-050); empty when it reconciles.</summary>
    public static IReadOnlyList<string> Reconcile(ActuarialInputsExtractResponse extract)
    {
        var problems = new List<string>();
        Check("policy", extract.PolicyFile, extract.ExtractControlTotals.PolicyRowCount, problems);
        Check("claim", extract.ClaimFile, extract.ExtractControlTotals.ClaimRowCount, problems);
        return problems;
    }

    private static void Check(string name, ActuarialExtractFile file, int? declaredRows, List<string> problems)
    {
        if (!string.Equals(Sha256Hash.ComputeUtf8(file.Content).Value, file.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            problems.Add($"The {name} file does not match its hash.");
        }

        var rows = Math.Max(0, file.Content.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length - 1);
        if (rows != file.RowCount)
        {
            problems.Add($"The {name} file has {rows} rows but declares {file.RowCount}.");
        }

        if (declaredRows is { } declared && declared != file.RowCount)
        {
            problems.Add($"The {name} file has {file.RowCount} rows but FIN's control total is {declared}.");
        }
    }

    /// <summary>A key for a nested FIN call that differs from the caller's own, so FIN's idempotency record does not collide with DAT's.</summary>
    private CommandOptions FinOptions(string purpose)
    {
        if (context.IdempotencyKey is not { } key)
        {
            return CommandOptions.New();
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{key.Value:D}|DAT.Actuarial|{purpose}"));
        return new CommandOptions(IdempotencyKey.From(new Guid(hash.AsSpan(0, 16))));
    }

    private async Task<Result<ModelRow>> ActiveModelAsync(string modelVersion, CancellationToken ct)
    {
        if (!TryModel(modelVersion, out var feature, out var version))
        {
            return Invalid("modelVersion must be \"featureKey@version\".");
        }

        var model = await db.Models.AsNoTracking().FirstOrDefaultAsync(m => m.FeatureKey == feature && m.Version == version, ct).ConfigureAwait(false);
        return model is { Status: "ACTIVE" } ? model : Err("051", "The actuarial model is not approved and active in the model registry.");
    }

    private static ActuarialFinAck.ResultStatusValue Map(string status) =>
        Enum.Parse<ActuarialFinAck.ResultStatusValue>(status, ignoreCase: true);

    private static ActuarialFinAck Ack(ActuarialResultSetView set, IEnumerable<ActuarialFinding> findings) => new()
    {
        ExtractId = set.ExtractId,
        ResultSetId = set.ResultSetId,
        ResultStatus = Map(set.Status.ToString()),
        ValidationFindings = [.. findings.Select(f => new ActuarialFinAck.ValidationFindingItem { Code = f.Code, Severity = f.Severity.ToString().ToUpperInvariant(), Message = f.Message, LineNo = f.LineNo })],
    };

    // ---- input set ---------------------------------------------------------------------------------------------------------

    public async Task<Result<ActuarialInputSetResponse>> InputSetAsync(ActuarialInputSetRequest request, CancellationToken ct)
    {
        if (context.LegalEntity?.Value is not { } entity)
        {
            return DomainError.Of(ModuleCode.DAT, "NOT-FOUND", "No legal entity in scope.");
        }

        var attestation = request.Attestation?.Trim();
        if (string.IsNullOrEmpty(attestation) || attestation.Length > 1000)
        {
            return Invalid("attestation (up to 1000 characters) is required.");
        }

        var model = await ActiveModelAsync(request.ModelVersion, ct).ConfigureAwait(false);
        if (model.IsFailure)
        {
            return model.Error;
        }

        ActuarialInputsExtractResponse extract;
        try
        {
            extract = await finInputs.ExtractAsync(new ActuarialInputsExtractRequest { ValuationDate = request.ValuationDate }, ct).ConfigureAwait(false);
        }
        catch (DomainException ex)
        {
            return ex.Error;
        }

        var problems = Reconcile(extract);
        if (problems.Count > 0)
        {
            return Err("050", "The extract does not reconcile with FIN: " + string.Join(" ", problems));
        }

        var row = new ActuarialInputSetRow
        {
            InputSetId = Guid.CreateVersion7(), LegalEntity = entity, ValuationDate = request.ValuationDate.Value, ModelVersion = request.ModelVersion.Trim(), ModelId = model.Value.ModelId,
            ExtractId = extract.ExtractId, PolicyRowCount = extract.PolicyFile.RowCount, ClaimRowCount = extract.ClaimFile.RowCount, PolicySha256 = extract.PolicyFile.Sha256, ClaimSha256 = extract.ClaimFile.Sha256,
            LrcBalance = ParseMoney(extract.ExtractControlTotals.LrcBalance), LicBalance = ParseMoney(extract.ExtractControlTotals.LicBalance), Attestation = attestation, CreatedBy = Actor, CreatedAt = clock.Now,
        };
        db.ActuarialInputSets.Add(row);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return new ActuarialInputSetResponse
        {
            InputSetId = row.InputSetId,
            Status = ActuarialInputSetResponse.StatusValue.Ready,
            FinAck = new ActuarialFinAck
            {
                ExtractId = extract.ExtractId, PolicyRowCount = row.PolicyRowCount, ClaimRowCount = row.ClaimRowCount,
                LrcBalance = extract.ExtractControlTotals.LrcBalance, LicBalance = extract.ExtractControlTotals.LicBalance,
            },
        };
    }

    private static decimal ParseMoney(string text) => decimal.Parse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);

    // ---- run ---------------------------------------------------------------------------------------------------------------

    public async Task<Result<ActuarialRunResponse>> RunAsync(ActuarialRunRequest request, CancellationToken ct)
    {
        if (context.LegalEntity?.Value is not { } entity)
        {
            return DomainError.Of(ModuleCode.DAT, "NOT-FOUND", "No legal entity in scope.");
        }

        var attestation = request.Attestation?.Trim();
        if (string.IsNullOrEmpty(attestation) || attestation.Length > 1000)
        {
            return Invalid("attestation (up to 1000 characters) is required.");
        }

        var set = await db.ActuarialInputSets.AsNoTracking().FirstOrDefaultAsync(s => s.InputSetId == request.InputSetId && s.LegalEntity == entity, ct).ConfigureAwait(false);
        if (set is null)
        {
            return DomainError.Of(ModuleCode.DAT, "NOT-FOUND", "The input set does not exist.");
        }

        var model = await ActiveModelAsync(set.ModelVersion, ct).ConfigureAwait(false);
        if (model.IsFailure)
        {
            return model.Error;
        }

        ActuarialInputsExtractResponse extract;
        try
        {
            extract = await finInputs.ExtractAsync(new ActuarialInputsExtractRequest { ValuationDate = new BusinessDate(set.ValuationDate) }, ct).ConfigureAwait(false);
        }
        catch (DomainException ex)
        {
            return ex.Error;
        }

        if (extract.ExtractId != set.ExtractId)
        {
            return Err("050", "The ledger changed since the input set was extracted; extract a new input set.");
        }

        if (await db.ActuarialRuns.AnyAsync(r => r.LegalEntity == entity && r.ValuationDate == set.ValuationDate && r.Status != ActuarialRunStatus.Superseded, ct).ConfigureAwait(false))
        {
            return Err("STALE", "A run is already open for this valuation date; supersede it first.");
        }

        var now = clock.Now;
        var run = new ActuarialRunRow
        {
            RunId = Guid.CreateVersion7(), InputSetId = set.InputSetId, LegalEntity = entity, ValuationDate = set.ValuationDate, ModelVersion = set.ModelVersion, ExtractId = set.ExtractId,
            Status = ActuarialRunStatus.Open, RunAttestation = attestation, CreatedBy = Actor, CreatedAt = now, UpdatedAt = now,
        };
        db.ActuarialRuns.Add(run);
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            return Err("STALE", "A run is already open for this valuation date; supersede it first.");
        }

        return new ActuarialRunResponse
        {
            RunId = run.RunId, Status = ActuarialRunResponse.StatusValue.Open, ValuationDate = new BusinessDate(run.ValuationDate), ModelVersion = run.ModelVersion,
            FinAck = new ActuarialFinAck { ExtractId = extract.ExtractId, PolicyRowCount = set.PolicyRowCount, ClaimRowCount = set.ClaimRowCount, LrcBalance = set.LrcBalance.ToString("0.00", CultureInfo.InvariantCulture), LicBalance = set.LicBalance.ToString("0.00", CultureInfo.InvariantCulture) },
        };
    }

    // ---- result set --------------------------------------------------------------------------------------------------------

    public async Task<Result<ActuarialResultSetSubmitResponse>> SubmitResultSetAsync(ActuarialResultSetSubmitRequest request, CancellationToken ct)
    {
        if (context.LegalEntity?.Value is not { } entity)
        {
            return DomainError.Of(ModuleCode.DAT, "NOT-FOUND", "No legal entity in scope.");
        }

        var attestation = request.Attestation?.Trim();
        if (string.IsNullOrEmpty(attestation) || attestation.Length > 1000 || request.Lines is null)
        {
            return Invalid("attestation (up to 1000 characters) and lines are required.");
        }

        var run = await db.ActuarialRuns.FirstOrDefaultAsync(r => r.RunId == request.RunId && r.LegalEntity == entity, ct).ConfigureAwait(false);
        if (run is null)
        {
            return DomainError.Of(ModuleCode.DAT, "NOT-FOUND", "The run does not exist.");
        }

        if (run.Status == ActuarialRunStatus.Superseded)
        {
            return Err("STALE", "The run was superseded.");
        }

        if (run.FinResultSetId is { } existing)
        {
            // A result set FIN still holds (VALIDATED) or has posted blocks a resubmission; INVALID and REJECTED ones can be replaced.
            var current = await ReadFinAsync(existing, ct).ConfigureAwait(false);
            if (current.IsFailure)
            {
                return current.Error;
            }

            if (current.Value.Status is ActuarialResultsGetResponse.StatusValue.Validated or ActuarialResultsGetResponse.StatusValue.Posted)
            {
                return Err("STALE", "FIN already holds a result set for this run; decide it in FIN or supersede the run.");
            }
        }

        var input = new ActuarialResultSetInput
        {
            RunId = run.RunId,
            ValuationDate = new BusinessDate(run.ValuationDate),
            ExtractId = run.ExtractId,
            ControlTotals = new ActuarialControlTotals { LrcBalance = request.LrcBalance, LicBalance = request.LicBalance },
            IbnrTotal = request.IbnrTotal,
            LicAdjustmentTotal = request.LicAdjustmentTotal,
            Lines = [.. request.Lines.Select(l => new ActuarialResultLine
            {
                Measure = l.Measure == ActuarialResultSetLine.MeasureValue.Ibnr ? ActuarialResultLine.MeasureValue.Ibnr : ActuarialResultLine.MeasureValue.LicAdjustment,
                GroupCode = l.GroupCode,
                Amount = l.Amount,
            })],
        };
        ActuarialResultsSubmitResponse submitted;
        try
        {
            submitted = await finResults.SubmitAsync(new ActuarialResultsSubmitRequest { ResultSet = input }, FinOptions($"submit|{run.RunId:D}|{run.RecordVersion}"), ct).ConfigureAwait(false);
        }
        catch (DomainException ex)
        {
            return ex.Error;
        }

        var invalid = submitted.Status == ActuarialResultsSubmitResponse.StatusValue.Invalid;
        run.FinResultSetId = submitted.ResultSet.ResultSetId;
        run.ResultAttestation = attestation;
        run.Status = invalid ? ActuarialRunStatus.ResultInvalid : ActuarialRunStatus.ResultSubmitted;
        run.UpdatedAt = clock.Now;
        run.RecordVersion++;
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Err("STALE", "The run changed meanwhile.");
        }

        return new ActuarialResultSetSubmitResponse
        {
            RunId = run.RunId,
            Status = invalid ? ActuarialResultSetSubmitResponse.StatusValue.ResultInvalid : ActuarialResultSetSubmitResponse.StatusValue.ResultSubmitted,
            FinAck = Ack(submitted.ResultSet, submitted.ValidationFindings),
        };
    }

    private async Task<Result<ActuarialResultsGetResponse>> ReadFinAsync(Guid resultSetId, CancellationToken ct)
    {
        try
        {
            return await finResults.GetAsync(resultSetId.ToString("D"), ct).ConfigureAwait(false);
        }
        catch (DomainException ex)
        {
            return ex.Error;
        }
    }

    // ---- supersede ---------------------------------------------------------------------------------------------------------

    public async Task<Result<ActuarialSupersedeResponse>> SupersedeAsync(ActuarialSupersedeRequest request, CancellationToken ct)
    {
        if (context.LegalEntity?.Value is not { } entity)
        {
            return DomainError.Of(ModuleCode.DAT, "NOT-FOUND", "No legal entity in scope.");
        }

        var reason = request.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > 1000)
        {
            return Invalid("reason (up to 1000 characters) is required.");
        }

        var run = await db.ActuarialRuns.FirstOrDefaultAsync(r => r.RunId == request.RunId && r.LegalEntity == entity, ct).ConfigureAwait(false);
        if (run is null)
        {
            return DomainError.Of(ModuleCode.DAT, "NOT-FOUND", "The run does not exist.");
        }

        if (run.Status == ActuarialRunStatus.Superseded)
        {
            return Err("STALE", "The run is already superseded.");
        }

        var ack = new ActuarialFinAck { ExtractId = run.ExtractId };
        if (run.FinResultSetId is { } finId)
        {
            var current = await ReadFinAsync(finId, ct).ConfigureAwait(false);
            if (current.IsFailure)
            {
                return current.Error;
            }

            // TODO(hardening): a posted result set needs a reversing correction run, not a supersede; a VALIDATED one must be rejected in FIN first.
            if (current.Value.Status is ActuarialResultsGetResponse.StatusValue.Validated or ActuarialResultsGetResponse.StatusValue.Posted)
            {
                return Err("STALE", "FIN holds or has posted the result set of this run; reject it in FIN before superseding.");
            }

            ack = Ack(current.Value.ResultSet, current.Value.ValidationFindings);
        }

        run.Status = ActuarialRunStatus.Superseded;
        run.SupersedeReason = reason;
        run.UpdatedAt = clock.Now;
        run.RecordVersion++;
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Err("STALE", "The run changed meanwhile.");
        }

        return new ActuarialSupersedeResponse { RunId = run.RunId, Status = ActuarialSupersedeResponse.StatusValue.Superseded, FinAck = ack };
    }
}
