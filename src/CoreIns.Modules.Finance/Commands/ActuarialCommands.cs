using System.Globalization;
using System.Text;
using CoreIns.Modules.Finance.Contracts.Api;
using CoreIns.Modules.Finance.Contracts.Events;
using CoreIns.Modules.Finance.Domain;
using CoreIns.Modules.Finance.Persistence;
using CoreIns.Modules.Finance.Posting;
using CoreIns.Modules.Finance.Services;
using CoreIns.Platform;
using CoreIns.Platform.Approvals;
using CoreIns.Platform.Authority;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Contracts.Api;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Events;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Modules.Finance.Commands;

internal interface IActuarialCommand
{
    string ObjectKey { get; }
}

internal sealed record SubmitActuarialResults(ActuarialResultsSubmitRequest Request) : ICommand<ActuarialResultsSubmitResponse>, IActuarialCommand
{
    public string ObjectKey => Request?.ResultSet?.RunId.ToString("D") ?? string.Empty;
}

internal sealed record ApproveActuarialResults(ActuarialResultsApproveRequest Request) : ICommand<ActuarialResultsApproveResponse>, IActuarialCommand
{
    public string ObjectKey => Request?.ResultSetId.ToString("D") ?? string.Empty;
}

internal sealed record RejectActuarialResults(ActuarialResultsRejectRequest Request) : ICommand<ActuarialResultsRejectResponse>, IActuarialCommand
{
    public string ObjectKey => Request?.ResultSetId.ToString("D") ?? string.Empty;
}

/// <summary>The maker-checker binding of an actuarial result set to <c>plt.Approval</c> (BO-FIN-14b): type <c>FIN.ACTUARIAL_RESULT</c>, limited by the size of the adjustments, bound to the content hash.</summary>
internal static class ActuarialApproval
{
    public const string Type = "FIN.ACTUARIAL_RESULT";

    public const string ReferralRole = "Staff.Finance";

    public static AuthorityTypeCode Authority { get; } = AuthorityTypeCode.Parse(Type);

    public static AuthorityTypeDefinition Definition { get; } = new(
        Authority, ModuleCode.FIN, new LocalizedText("Έγκριση αναλογιστικών αποτελεσμάτων", "Actuarial result approval"),
        [new AuthorityDimensionDefinition("amount", DimensionKind.Money)]);

    public static ObjectRef Subject(Guid id) => new(ModuleCode.FIN, "ActuarialResultSet", id.ToString("D"));

    /// <summary>The size for the authority check: what the adjustments post, in absolute terms.</summary>
    public static decimal Size(decimal ibnr, decimal lic) => Math.Abs(ibnr) + Math.Abs(lic);

    public static Sha256Hash Hash(Guid id, Guid runId, DateOnly date, string book, IEnumerable<ParsedActuarialLine> lines)
    {
        var text = new StringBuilder("FIN.ACTUARIAL_RESULT/v1|").Append(id.ToString("D")).Append('|').Append(runId.ToString("D")).Append('|')
            .Append(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append('|').Append(book);
        foreach (var line in lines.OrderBy(l => l.No))
        {
            text.Append('|').Append(line.Measure).Append(':').Append(line.GroupCode).Append(':').Append(ActuarialService.Money(line.Amount));
        }

        return Sha256Hash.ComputeUtf8(text.ToString());
    }
}

/// <summary>
/// <c>fin.ActuarialResults.submit</c> (REQ-FIN-009, -273..-278): stores the result set, checks it against the ledger and, when it has no errors, requests the maker-checker approval
/// (VALIDATED); a set with errors is stored as INVALID with its findings and cannot be approved. Nothing is posted.
/// </summary>
internal sealed class SubmitActuarialResultsHandler(
    FinanceDbContext db, ActuarialService service, RequestContext context, IClock clock, ILegalEntityDirectory legalEntities, ReferenceData reference, IPlatformApprovalService approvals)
    : ICommandHandler<SubmitActuarialResults, ActuarialResultsSubmitResponse>
{
    public async Task<Result<ActuarialResultsSubmitResponse>> HandleAsync(SubmitActuarialResults command, CancellationToken cancellationToken)
    {
        var input = command.Request?.ResultSet;
        if (input is null)
        {
            return DomainError.Of(ModuleCode.FIN, "RESULTSET-INCOMPLETE", "A result set is required.");
        }

        var result = await service.CheckAsync(input, null, cancellationToken).ConfigureAwait(false);
        if (result.IsFailure)
        {
            return result.Error;
        }

        var set = result.Value;
        var (entity, code) = ManualJournalScope.Of(context, legalEntities)!.Value;
        var profile = await reference.BookProfileAsync(code.Value, cancellationToken).ConfigureAwait(false);
        var id = Guid.CreateVersion7();
        var invalid = set.HasErrors;
        Guid? approvalRequestId = null;
        var hash = ActuarialApproval.Hash(id, input.RunId, set.Date, set.Book, set.Lines);
        if (!invalid)
        {
            try
            {
                var response = await approvals.RequestAsync(
                    new ApprovalRequestRequest
                    {
                        Type = ActuarialApproval.Type,
                        ObjectRef = ActuarialApproval.Subject(id),
                        PayloadHash = hash,
                        Authority = new ApprovalAuthority { Type = ActuarialApproval.Type, Amount = new Money(ActuarialApproval.Size(set.Ibnr, set.Lic), profile!.FunctionalCurrency) },
                        ReferralRole = ActuarialApproval.ReferralRole,
                        Reason = $"Actuarial result set of run {input.RunId:D} at {set.Date:yyyy-MM-dd}",
                    },
                    CommandOptions.New(),
                    cancellationToken).ConfigureAwait(false);
                approvalRequestId = response.Request.RequestId;
            }
            catch (DomainException ex)
            {
                return ex.Error;
            }
        }

        var row = new ActuarialResultSetRow
        {
            ResultSetId = id, LegalEntityId = entity.Value, RunId = input.RunId, ValuationDate = set.Date, PeriodCode = set.Period, Book = set.Book, ExtractId = input.ExtractId,
            Status = invalid ? ActuarialStatus.Invalid : ActuarialStatus.Validated, IbnrTotal = set.Ibnr, LicAdjustmentTotal = set.Lic, LrcBalance = set.DeclaredLrc, LicBalance = set.DeclaredLic,
            Findings = ActuarialService.FindingsJson(set.Findings), ContentHash = hash.Value, SubmittedBy = context.Actor.Id, SubmittedAt = clock.Now, ApprovalRequestId = approvalRequestId, RecordVersion = 1,
        };
        var lines = set.Lines.Select(l => new ActuarialResultLineRow { ResultSetId = id, LineNo = l.No, Measure = l.Measure, GroupCode = l.GroupCode, Amount = l.Amount }).ToList();
        if (invalid && lines.Count != input.Lines.Count)
        {
            // A line whose amount could not be read is not stored; the findings say which.
            lines = [.. lines];
        }

        db.ActuarialResultSets.Add(row);
        db.ActuarialResultLines.AddRange(lines);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new ActuarialResultsSubmitResponse
        {
            ResultSet = ActuarialService.ToView(row, lines),
            ValidationFindings = ActuarialService.FindingViews(row.Findings),
            Status = ActuarialService.Parse<ActuarialResultsSubmitResponse.StatusValue>(row.Status),
        };
    }
}

/// <summary>
/// <c>fin.ActuarialResults.approve</c>: a checker approves a VALIDATED result set. FIN re-checks it against the ledger and the open period, <c>plt.Approval.decide</c> checks the checker
/// (not the maker, with authority for the size), then the IBNR and LIC adjustments post as one sealed journal, exactly once per run (a repeated approval returns the current state).
/// </summary>
internal sealed class ApproveActuarialResultsHandler(
    FinanceDbContext db, ActuarialService service, RequestContext context, IClock clock, ILegalEntityDirectory legalEntities, FinancePeriods periods, ReferenceData reference,
    JournalWriter writer, IEventPublisher events, IPlatformApprovalService approvals)
    : ICommandHandler<ApproveActuarialResults, ActuarialResultsApproveResponse>
{
    public async Task<Result<ActuarialResultsApproveResponse>> HandleAsync(ApproveActuarialResults command, CancellationToken cancellationToken)
    {
        var id = command.Request.ResultSetId;
        if (ManualJournalScope.Of(context, legalEntities) is not var (entity, code))
        {
            return DomainError.Of(ModuleCode.FIN, "NOT-FOUND", "There is no such actuarial result set.");
        }

        await reference.LockAsync($"actuarial:{entity.Value:N}", cancellationToken).ConfigureAwait(false);
        var row = await db.ActuarialResultSets.SingleOrDefaultAsync(r => r.ResultSetId == id && r.LegalEntityId == entity.Value, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return DomainError.Of(ModuleCode.FIN, "NOT-FOUND", "There is no such actuarial result set.");
        }

        var lines = await db.ActuarialResultLines.AsNoTracking().Where(l => l.ResultSetId == id).OrderBy(l => l.LineNo).ToListAsync(cancellationToken).ConfigureAwait(false);
        ActuarialResultsApproveResponse Respond() => new()
        {
            ResultSet = ActuarialService.ToView(row, lines),
            ValidationFindings = ActuarialService.FindingViews(row.Findings),
            Status = ActuarialService.Parse<ActuarialResultsApproveResponse.StatusValue>(row.Status),
        };

        if (row.Status == ActuarialStatus.Posted)
        {
            return Respond();
        }

        if (row.Status != ActuarialStatus.Validated || row.ApprovalRequestId is not { } approvalRequestId)
        {
            return DomainError.Of(ModuleCode.FIN, "STATE", $"A {row.Status} result set cannot be approved.");
        }

        var periodState = await periods.StateAsync(entity.Value, row.PeriodCode, cancellationToken).ConfigureAwait(false);
        if (periodState != FinancePeriods.Open)
        {
            return DomainError.Of(ModuleCode.FIN, "PERIOD-LOCKED", $"The accounting period {row.PeriodCode} is not open; the adjustments cannot be posted.");
        }

        var jurisdiction = context.Jurisdiction ?? throw new InvalidOperationException("The request context has no jurisdiction.");
        var profile = await reference.BookProfileAsync(code.Value, cancellationToken).ConfigureAwait(false);
        var date = new BusinessDate(row.ValuationDate);
        var setup = profile is null ? null : await reference.BookSetupAsync(profile, row.Book, date, cancellationToken).ConfigureAwait(false);
        if (setup is null || new[] { ActuarialAccounts.Ibnr, ActuarialAccounts.LicAdjustment, ActuarialAccounts.Expense }.Any(a => !setup.Accounts.TryGetValue(a, out var c) || !c.Active))
        {
            return DomainError.Of(ModuleCode.FIN, "VALIDATION", $"Book {row.Book} has no rule set or no active actuarial adjustment accounts.");
        }

        // The ledger is checked again now: the actuary valued against the balances at the valuation date, and they must still be those.
        var input = new ActuarialResultSetInput
        {
            RunId = row.RunId, ValuationDate = date, Book = row.Book, ExtractId = row.ExtractId,
            ControlTotals = new ActuarialControlTotals { LrcBalance = ActuarialService.Money(row.LrcBalance), LicBalance = ActuarialService.Money(row.LicBalance) },
            IbnrTotal = ActuarialService.Money(row.IbnrTotal), LicAdjustmentTotal = ActuarialService.Money(row.LicAdjustmentTotal),
            Lines = [.. lines.Select(l => new ActuarialResultLine
            {
                Measure = l.Measure == "IBNR" ? ActuarialResultLine.MeasureValue.Ibnr : ActuarialResultLine.MeasureValue.LicAdjustment, GroupCode = l.GroupCode, Amount = ActuarialService.Money(l.Amount),
            })],
        };
        var again = await service.CheckAsync(input, id, cancellationToken).ConfigureAwait(false);
        if (again.IsFailure)
        {
            return again.Error;
        }

        if (again.Value.Findings.FirstOrDefault(f => f.Severity == "ERROR") is { } blocker)
        {
            return DomainError.Of(ModuleCode.FIN, "STATE", $"The result set no longer passes the ledger checks ({blocker.Code}): {blocker.Message} Submit it again.");
        }

        var hash = ActuarialApproval.Hash(id, row.RunId, row.ValuationDate, row.Book, again.Value.Lines);
        var money = new Money(ActuarialApproval.Size(row.IbnrTotal, row.LicAdjustmentTotal), profile!.FunctionalCurrency);
        var checker = context.Actor.Id;
        var comment = string.IsNullOrWhiteSpace(command.Request.Comment) ? null : command.Request.Comment.Trim();
        try
        {
            await approvals.DecideAsync(
                new ApprovalDecideRequest { RequestId = approvalRequestId, PayloadHash = hash, Decision = ApprovalDecideRequest.DecisionValue.Approve, Comment = comment },
                CommandOptions.New(), cancellationToken).ConfigureAwait(false);
            var verified = await approvals.VerifyForExecutionAsync(
                new ApprovalVerifyForExecutionRequest { RequestId = approvalRequestId, Hash = hash, Type = ActuarialApproval.Type, ObjectRef = ActuarialApproval.Subject(id) },
                cancellationToken).ConfigureAwait(false);
            if (!verified.Ok || verified.Authority.Type != ActuarialApproval.Type || verified.Authority.Amount != money)
            {
                return DomainError.Of(ModuleCode.FIN, "APPROVAL-REQUIRED", "The approval does not cover this result set's content and size; nothing is posted that was not approved.");
            }
        }
        catch (DomainException ex)
        {
            return ex.Error;
        }

        var functional = setup.FunctionalCurrency;
        var drafts = new List<JournalLineDraft>();
        foreach (var (net, account) in new[] { (row.IbnrTotal, ActuarialAccounts.Ibnr), (row.LicAdjustmentTotal, ActuarialAccounts.LicAdjustment) })
        {
            if (net == 0m)
            {
                continue;
            }

            var amount = Money.Of(Math.Abs(net), functional.Code);
            var liabilitySide = net > 0m ? Sides.Credit : Sides.Debit;
            drafts.Add(new JournalLineDraft(drafts.Count + 1, ActuarialAccounts.Expense, Sides.Opposite(liabilitySide), amount, amount, ActuarialAccounts.RuleCode, LineDimensions.None));
            drafts.Add(new JournalLineDraft(drafts.Count + 1, account, liabilitySide, amount, amount, ActuarialAccounts.RuleCode, LineDimensions.None));
        }

        var draft = new JournalDraft(row.Book, date, date, SourceTypes.Event, setup.RuleSet.RuleSetId, setup.RuleSet.Version, [ActuarialAccounts.RuleCode], drafts);
        var source = new JournalSource(entity, code.Value, jurisdiction.Value, "FIN", ActuarialAccounts.SourceEventType, [row.ResultSetId], $"actuarial:{row.RunId:N}:{row.ResultSetId:N}");
        try
        {
            var written = await writer.WriteAsync(draft, source, functional, null, null, cancellationToken).ConfigureAwait(false);
            row.Status = ActuarialStatus.Posted;
            row.DecidedBy = checker;
            row.DecidedAt = clock.Now;
            row.DecisionReason = comment;
            row.PostedJournalIds = [written.JournalId];
            row.RecordVersion++;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            events.Publish(written.Posted);
            events.Publish(ActuarialEvents.Posted(row, code.Value, ActuarialResultSetPostedV1.StatusValue.Posted));
        }
        catch (DbUpdateConcurrencyException)
        {
            return DomainError.Of(ModuleCode.FIN, "STATE", "The result set changed meanwhile; load it and try again.");
        }

        return Respond();
    }
}

/// <summary><c>fin.ActuarialResults.reject</c>: a checker rejects an INVALID or VALIDATED result set with a reason; nothing posts and the decision is final.</summary>
internal sealed class RejectActuarialResultsHandler(
    FinanceDbContext db, RequestContext context, IClock clock, ILegalEntityDirectory legalEntities, IEventPublisher events, IPlatformApprovalService approvals)
    : ICommandHandler<RejectActuarialResults, ActuarialResultsRejectResponse>
{
    public async Task<Result<ActuarialResultsRejectResponse>> HandleAsync(RejectActuarialResults command, CancellationToken cancellationToken)
    {
        var comment = command.Request.Comment?.Trim();
        if (string.IsNullOrEmpty(comment))
        {
            return DomainError.Of(ModuleCode.FIN, "VALIDATION", "A rejection needs a comment.");
        }

        if (ManualJournalScope.Of(context, legalEntities) is not var (entity, code))
        {
            return DomainError.Of(ModuleCode.FIN, "NOT-FOUND", "There is no such actuarial result set.");
        }

        var id = command.Request.ResultSetId;
        var row = await db.ActuarialResultSets.SingleOrDefaultAsync(r => r.ResultSetId == id && r.LegalEntityId == entity.Value, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return DomainError.Of(ModuleCode.FIN, "NOT-FOUND", "There is no such actuarial result set.");
        }

        var lines = await db.ActuarialResultLines.AsNoTracking().Where(l => l.ResultSetId == id).OrderBy(l => l.LineNo).ToListAsync(cancellationToken).ConfigureAwait(false);
        ActuarialResultsRejectResponse Respond() => new()
        {
            ResultSet = ActuarialService.ToView(row, lines),
            ValidationFindings = ActuarialService.FindingViews(row.Findings),
            Status = ActuarialService.Parse<ActuarialResultsRejectResponse.StatusValue>(row.Status),
        };

        if (row.Status == ActuarialStatus.Rejected)
        {
            return Respond();
        }

        if (row.Status is not (ActuarialStatus.Invalid or ActuarialStatus.Validated))
        {
            return DomainError.Of(ModuleCode.FIN, "STATE", $"A {row.Status} result set cannot be rejected.");
        }

        if (row.Status == ActuarialStatus.Validated && row.ApprovalRequestId is { } approvalRequestId)
        {
            try
            {
                var parsed = lines.Select(l => new ParsedActuarialLine(l.LineNo, l.Measure, l.GroupCode, l.Amount));
                await approvals.DecideAsync(
                    new ApprovalDecideRequest
                    {
                        RequestId = approvalRequestId, PayloadHash = ActuarialApproval.Hash(id, row.RunId, row.ValuationDate, row.Book, parsed),
                        Decision = ApprovalDecideRequest.DecisionValue.Reject, Comment = comment,
                    },
                    CommandOptions.New(), cancellationToken).ConfigureAwait(false);
            }
            catch (DomainException ex)
            {
                return ex.Error;
            }
        }

        row.Status = ActuarialStatus.Rejected;
        row.DecidedBy = context.Actor.Id;
        row.DecidedAt = clock.Now;
        row.DecisionReason = comment;
        row.RecordVersion++;
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            events.Publish(ActuarialEvents.Posted(row, code.Value, ActuarialResultSetPostedV1.StatusValue.Rejected));
        }
        catch (DbUpdateConcurrencyException)
        {
            return DomainError.Of(ModuleCode.FIN, "STATE", "The result set changed meanwhile; load it and try again.");
        }

        return Respond();
    }
}

internal static class ActuarialEvents
{
    public static OutgoingEvent Posted(ActuarialResultSetRow row, string legalEntityCode, ActuarialResultSetPostedV1.StatusValue status) => new(
        EventDescriptor.From(ActuarialResultSetPostedV1.Descriptor), "LegalEntity", legalEntityCode,
        new ActuarialResultSetPostedV1 { ResultSetId = row.ResultSetId, RunId = row.RunId, Status = status, FindingsCount = ActuarialService.StoredFindings(row.Findings).Count },
        BusinessKeys.Empty.With("resultSetId", row.ResultSetId.ToString("D")).With("runId", row.RunId.ToString("D")));
}

internal sealed class ActuarialAuditor<TCommand, TResult> : ICommandAuditor<TCommand, TResult>
    where TCommand : IActuarialCommand
{
    public CommandAuditFacts Describe(TCommand command, Result<TResult>? result) => new()
    {
        ObjectRef = new ObjectRef(ModuleCode.FIN, "ActuarialResultSet", command.ObjectKey),
        BusinessKeys = BusinessKeys.Empty.With("key", command.ObjectKey),
    };
}

/// <summary>Registration of the actuarial commands (called once from <c>FinanceModule</c>).</summary>
internal static class ActuarialRegistration
{
    public static IServiceCollection AddActuarial(this IServiceCollection services)
    {
        services.AddScoped<ActuarialService>();
        services.AddAuthorityType(ActuarialApproval.Definition);
        services.AddOwnerDecidedApprovalType(ActuarialApproval.Type);
        services.AddCommandAuditor<SubmitActuarialResults, ActuarialResultsSubmitResponse, ActuarialAuditor<SubmitActuarialResults, ActuarialResultsSubmitResponse>>();
        services.AddCommandAuditor<ApproveActuarialResults, ActuarialResultsApproveResponse, ActuarialAuditor<ApproveActuarialResults, ActuarialResultsApproveResponse>>();
        services.AddCommandAuditor<RejectActuarialResults, ActuarialResultsRejectResponse, ActuarialAuditor<RejectActuarialResults, ActuarialResultsRejectResponse>>();
        services.AddCommand<SubmitActuarialResults, ActuarialResultsSubmitResponse, SubmitActuarialResultsHandler>(CommandDescriptor.For("fin.ActuarialResults.submit"));
        services.AddCommand<ApproveActuarialResults, ActuarialResultsApproveResponse, ApproveActuarialResultsHandler>(CommandDescriptor.For("fin.ActuarialResults.approve"));
        services.AddCommand<RejectActuarialResults, ActuarialResultsRejectResponse, RejectActuarialResultsHandler>(CommandDescriptor.For("fin.ActuarialResults.reject"));
        return services;
    }
}
