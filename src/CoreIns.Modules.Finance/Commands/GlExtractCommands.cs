using CoreIns.Modules.Finance.Contracts.Api;
using CoreIns.Modules.Finance.Services;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Modules.Finance.Commands;

/// <summary>A command of the GL extract and group pack operations (BO-FIN-13); the object of the audit record is the extract or the period.</summary>
internal interface IGlExtractCommand<TResult> : ICommand<TResult>
{
    string ObjectKey { get; }

    string? AuditReason { get; }

    Task<Result<TResult>> ExecuteAsync(GlExtractService extracts, GroupPackService packs, CancellationToken cancellationToken);
}

internal sealed record GenerateGlExtract(GLExtractGenerateRequest Request) : IGlExtractCommand<GLExtractGenerateResponse>
{
    public string ObjectKey => Request.Period;

    public string? AuditReason => null;

    public Task<Result<GLExtractGenerateResponse>> ExecuteAsync(GlExtractService extracts, GroupPackService packs, CancellationToken cancellationToken) =>
        extracts.GenerateAsync(Request.Period, TargetCode(Request.Target), Request.Book, cancellationToken);

    internal static string TargetCode(GLExtractGenerateRequest.TargetValue target) => target == GLExtractGenerateRequest.TargetValue.ErpJournalV1 ? GlTargets.ErpJournalV1 : GlTargets.SummaryCsv;
}

internal sealed record ReplayGlExtract(GLExtractReplayRequest Request) : IGlExtractCommand<GLExtractReplayResponse>
{
    public string ObjectKey => Request.ExtractId.ToString("D");

    public string? AuditReason => null;

    public Task<Result<GLExtractReplayResponse>> ExecuteAsync(GlExtractService extracts, GroupPackService packs, CancellationToken cancellationToken) =>
        extracts.ReplayAsync(Request.ExtractId, cancellationToken);
}

internal sealed record CorrectiveGlExtract(GLExtractCorrectiveRequest Request) : IGlExtractCommand<GLExtractCorrectiveResponse>
{
    public string ObjectKey => Request.Period;

    public string? AuditReason => Request.Reason;

    public Task<Result<GLExtractCorrectiveResponse>> ExecuteAsync(GlExtractService extracts, GroupPackService packs, CancellationToken cancellationToken) =>
        extracts.CorrectiveAsync(Request.Period, Request.Target == GLExtractCorrectiveRequest.TargetValue.ErpJournalV1 ? GlTargets.ErpJournalV1 : GlTargets.SummaryCsv, Request.Book, Request.Reason, cancellationToken);
}

internal sealed record AcknowledgeGlExtract(GLExtractAcknowledgeRequest Request) : IGlExtractCommand<GLExtractAcknowledgeResponse>
{
    public string ObjectKey => Request.ExtractId.ToString("D");

    public string? AuditReason => Request.Message;

    public Task<Result<GLExtractAcknowledgeResponse>> ExecuteAsync(GlExtractService extracts, GroupPackService packs, CancellationToken cancellationToken) =>
        extracts.AcknowledgeAsync(Request.ExtractId, Request.Outcome == GLExtractAcknowledgeRequest.OutcomeValue.Accepted, Request.Reference, Request.Message, cancellationToken);
}

internal sealed record ExportGroupPack(GroupPackExportRequest Request) : IGlExtractCommand<GroupPackExportResponse>
{
    public string ObjectKey => Request.Period;

    public string? AuditReason => null;

    public Task<Result<GroupPackExportResponse>> ExecuteAsync(GlExtractService extracts, GroupPackService packs, CancellationToken cancellationToken) =>
        packs.ExportAsync(Request, cancellationToken);
}

internal sealed class GlExtractValidator<TCommand, TResult> : AbstractValidator<TCommand>
    where TCommand : IGlExtractCommand<TResult>
{
    public GlExtractValidator()
    {
        RuleFor(c => c.AuditReason).MaximumLength(1000);
    }
}

internal sealed class GlExtractAuditor<TCommand, TResult> : ICommandAuditor<TCommand, TResult>
    where TCommand : IGlExtractCommand<TResult>
{
    public CommandAuditFacts Describe(TCommand command, Result<TResult>? result) => new()
    {
        ObjectRef = new ObjectRef(ModuleCode.FIN, "GlExtract", command.ObjectKey),
        BusinessKeys = BusinessKeys.Empty.With("key", command.ObjectKey),
    };
}

internal sealed class GlExtractHandler<TCommand, TResult>(GlExtractService extracts, GroupPackService packs, RequestContext context) : ICommandHandler<TCommand, TResult>
    where TCommand : IGlExtractCommand<TResult>
{
    public Task<Result<TResult>> HandleAsync(TCommand command, CancellationToken cancellationToken)
    {
        context.Reason = string.IsNullOrWhiteSpace(command.AuditReason) ? null : command.AuditReason.Trim();
        return command.ExecuteAsync(extracts, packs, cancellationToken);
    }
}

/// <summary>Registration of the GL extract and group pack commands (called once from <c>FinanceModule</c>).</summary>
internal static class GlExtractRegistration
{
    public static IServiceCollection AddGlExtracts(this IServiceCollection services)
    {
        services.AddScoped<GlExtractService>();
        services.AddScoped<GroupPackService>();
        Register<GenerateGlExtract, GLExtractGenerateResponse>(services, "fin.GLExtract.generate", dryRun: true);
        Register<ReplayGlExtract, GLExtractReplayResponse>(services, "fin.GLExtract.replay");
        Register<CorrectiveGlExtract, GLExtractCorrectiveResponse>(services, "fin.GLExtract.corrective");
        Register<AcknowledgeGlExtract, GLExtractAcknowledgeResponse>(services, "fin.GLExtract.acknowledge");
        Register<ExportGroupPack, GroupPackExportResponse>(services, "fin.GroupPack.export");
        return services;
    }

    private static void Register<TCommand, TResult>(IServiceCollection services, string operation, bool dryRun = false)
        where TCommand : class, IGlExtractCommand<TResult>
    {
        services.AddScoped<IValidator<TCommand>, GlExtractValidator<TCommand, TResult>>();
        services.AddCommandAuditor<TCommand, TResult, GlExtractAuditor<TCommand, TResult>>();
        services.AddCommand<TCommand, TResult, GlExtractHandler<TCommand, TResult>>(CommandDescriptor.For(operation) with { SupportsDryRun = dryRun });
    }
}
