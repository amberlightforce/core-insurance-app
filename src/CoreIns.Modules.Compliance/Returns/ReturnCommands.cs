using CoreIns.Modules.Compliance.Contracts.Api;
using CoreIns.Platform;
using CoreIns.Platform.Approvals;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Authority;
using CoreIns.Platform.Commands;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Modules.Compliance.Returns;

internal sealed record GenerateAnnualReturn(AnnualReturnGenerateRequest Request) : ICommand<AnnualReturnGenerateResponse>;

internal sealed record ValidateAnnualReturn(AnnualReturnValidateRequest Request) : ICommand<AnnualReturnValidateResponse>;

internal sealed record ApproveAnnualReturn(AnnualReturnApproveRequest Request) : ICommand<AnnualReturnApproveResponse>;

internal sealed record SubmitAnnualReturn(AnnualReturnSubmitRequest Request) : ICommand<AnnualReturnSubmitResponse>;

internal sealed record RecordAnnualReturnReceipt(AnnualReturnRecordReceiptRequest Request) : ICommand<AnnualReturnRecordReceiptResponse>;

internal sealed record AmendAnnualReturn(AnnualReturnAmendRequest Request) : ICommand<AnnualReturnAmendResponse>;

internal sealed record ImportEnfiaConfirmations(EnfiaConfirmationImportRequest Request) : ICommand<EnfiaConfirmationImportResponse>;

internal sealed record ProposeEnfiaConfirmations(EnfiaConfirmationProposeRequest Request) : ICommand<EnfiaConfirmationProposeResponse>;

internal sealed record DecideEnfiaConfirmations(EnfiaConfirmationDecideRequest Request) : ICommand<EnfiaConfirmationDecideResponse>;

internal sealed record TransmitEnfiaConfirmations(EnfiaConfirmationTransmitRequest Request) : ICommand<EnfiaConfirmationTransmitResponse>;

internal sealed class GenerateAnnualReturnHandler(AnnualReturnEngine engine) : ICommandHandler<GenerateAnnualReturn, AnnualReturnGenerateResponse>
{
    public async Task<Result<AnnualReturnGenerateResponse>> HandleAsync(GenerateAnnualReturn command, CancellationToken cancellationToken) =>
        (await engine.GenerateAsync(command.Request, cancellationToken).ConfigureAwait(false)).Map(v => new AnnualReturnGenerateResponse { AnnualReturn = v });
}

internal sealed class ValidateAnnualReturnHandler(AnnualReturnEngine engine) : ICommandHandler<ValidateAnnualReturn, AnnualReturnValidateResponse>
{
    public async Task<Result<AnnualReturnValidateResponse>> HandleAsync(ValidateAnnualReturn command, CancellationToken cancellationToken) =>
        (await engine.ValidateAsync(command.Request, cancellationToken).ConfigureAwait(false)).Map(v => new AnnualReturnValidateResponse { AnnualReturn = v });
}

internal sealed class ApproveAnnualReturnHandler(AnnualReturnEngine engine) : ICommandHandler<ApproveAnnualReturn, AnnualReturnApproveResponse>
{
    public async Task<Result<AnnualReturnApproveResponse>> HandleAsync(ApproveAnnualReturn command, CancellationToken cancellationToken) =>
        (await engine.ApproveAsync(command.Request, cancellationToken).ConfigureAwait(false)).Map(v => new AnnualReturnApproveResponse { AnnualReturn = v });
}

internal sealed class SubmitAnnualReturnHandler(AnnualReturnEngine engine) : ICommandHandler<SubmitAnnualReturn, AnnualReturnSubmitResponse>
{
    public async Task<Result<AnnualReturnSubmitResponse>> HandleAsync(SubmitAnnualReturn command, CancellationToken cancellationToken) =>
        (await engine.SubmitAsync(command.Request, cancellationToken).ConfigureAwait(false)).Map(v => new AnnualReturnSubmitResponse { AnnualReturn = v });
}

internal sealed class RecordAnnualReturnReceiptHandler(AnnualReturnEngine engine) : ICommandHandler<RecordAnnualReturnReceipt, AnnualReturnRecordReceiptResponse>
{
    public async Task<Result<AnnualReturnRecordReceiptResponse>> HandleAsync(RecordAnnualReturnReceipt command, CancellationToken cancellationToken) =>
        (await engine.RecordReceiptAsync(command.Request, cancellationToken).ConfigureAwait(false)).Map(v => new AnnualReturnRecordReceiptResponse { AnnualReturn = v });
}

internal sealed class AmendAnnualReturnHandler(AnnualReturnEngine engine) : ICommandHandler<AmendAnnualReturn, AnnualReturnAmendResponse>
{
    public async Task<Result<AnnualReturnAmendResponse>> HandleAsync(AmendAnnualReturn command, CancellationToken cancellationToken) =>
        (await engine.AmendAsync(command.Request, cancellationToken).ConfigureAwait(false)).Map(v => new AnnualReturnAmendResponse { AnnualReturn = v });
}

internal sealed class ImportEnfiaConfirmationsHandler(EnfiaEngine engine) : ICommandHandler<ImportEnfiaConfirmations, EnfiaConfirmationImportResponse>
{
    public Task<Result<EnfiaConfirmationImportResponse>> HandleAsync(ImportEnfiaConfirmations command, CancellationToken cancellationToken) => engine.ImportAsync(command.Request, cancellationToken);
}

internal sealed class ProposeEnfiaConfirmationsHandler(EnfiaEngine engine) : ICommandHandler<ProposeEnfiaConfirmations, EnfiaConfirmationProposeResponse>
{
    public Task<Result<EnfiaConfirmationProposeResponse>> HandleAsync(ProposeEnfiaConfirmations command, CancellationToken cancellationToken) => engine.ProposeAsync(command.Request, cancellationToken);
}

internal sealed class DecideEnfiaConfirmationsHandler(EnfiaEngine engine) : ICommandHandler<DecideEnfiaConfirmations, EnfiaConfirmationDecideResponse>
{
    public Task<Result<EnfiaConfirmationDecideResponse>> HandleAsync(DecideEnfiaConfirmations command, CancellationToken cancellationToken) => engine.DecideAsync(command.Request, cancellationToken);
}

internal sealed class TransmitEnfiaConfirmationsHandler(EnfiaEngine engine) : ICommandHandler<TransmitEnfiaConfirmations, EnfiaConfirmationTransmitResponse>
{
    public Task<Result<EnfiaConfirmationTransmitResponse>> HandleAsync(TransmitEnfiaConfirmations command, CancellationToken cancellationToken) => engine.TransmitAsync(command.Request, cancellationToken);
}

internal sealed class GenerateAnnualReturnValidator : AbstractValidator<GenerateAnnualReturn>
{
    public GenerateAnnualReturnValidator()
    {
        RuleFor(c => c.Request.ReferencePeriod).NotEmpty().MaximumLength(4);
        RuleFor(c => c.Request.Note).MaximumLength(1000);
    }
}

internal sealed class ApproveAnnualReturnValidator : AbstractValidator<ApproveAnnualReturn>
{
    public ApproveAnnualReturnValidator() => RuleFor(c => c.Request.Comment).MaximumLength(512);
}

internal sealed class SubmitAnnualReturnValidator : AbstractValidator<SubmitAnnualReturn>
{
    public SubmitAnnualReturnValidator()
    {
        RuleFor(c => c.Request.Channel).NotEmpty().MaximumLength(64);
        RuleFor(c => c.Request.FilingReference).NotEmpty().MaximumLength(128);
        RuleFor(c => c.Request.Filer).MaximumLength(128);
    }
}

internal sealed class RecordAnnualReturnReceiptValidator : AbstractValidator<RecordAnnualReturnReceipt>
{
    public RecordAnnualReturnReceiptValidator()
    {
        RuleFor(c => c.Request.Reference).NotEmpty().MaximumLength(128);
        RuleFor(c => c.Request.Note).MaximumLength(1000);
    }
}

internal sealed class AmendAnnualReturnValidator : AbstractValidator<AmendAnnualReturn>
{
    public AmendAnnualReturnValidator() => RuleFor(c => c.Request.Reason).NotEmpty().MaximumLength(500);
}

internal sealed class ImportEnfiaConfirmationsValidator : AbstractValidator<ImportEnfiaConfirmations>
{
    public ImportEnfiaConfirmationsValidator()
    {
        RuleFor(c => c.Request.Items).NotEmpty().Must(i => i.Count <= 2000);
        RuleForEach(c => c.Request.Items).ChildRules(item =>
        {
            item.RuleFor(i => i.TaxpayerAfm).NotEmpty().MaximumLength(16);
            item.RuleFor(i => i.PropertyId).NotEmpty().MaximumLength(32);
            item.RuleFor(i => i.DeclaredPolicyNumber).MaximumLength(64);
        });
    }
}

internal sealed class DecideEnfiaConfirmationsValidator : AbstractValidator<DecideEnfiaConfirmations>
{
    public DecideEnfiaConfirmationsValidator()
    {
        RuleFor(c => c.Request.Decisions).NotEmpty().Must(d => d.Count <= 500);
        RuleForEach(c => c.Request.Decisions).ChildRules(d =>
        {
            d.RuleFor(x => x.Reason).MaximumLength(500);
            d.RuleFor(x => x.PolicyNumber).MaximumLength(64);
        });
    }
}

internal sealed class TransmitEnfiaConfirmationsValidator : AbstractValidator<TransmitEnfiaConfirmations>
{
    public TransmitEnfiaConfirmationsValidator()
    {
        RuleFor(c => c.Request.Ids).NotEmpty().Must(i => i.Count <= 2000);
        RuleFor(c => c.Request.Channel).NotEmpty().MaximumLength(64);
        RuleFor(c => c.Request.AcknowledgementReference).MaximumLength(128);
    }
}

/// <summary>Audit facts of the return commands: the return, its number and the status change.</summary>
internal static class ReturnAudit
{
    public static CommandAuditFacts Facts(Guid id, AnnualReturnView? after, string action)
    {
        var subject = new ObjectRef(ModuleCode.CMP, "AnnualReturn", id.ToString("D"));
        var keys = BusinessKeys.Empty.With("returnId", id.ToString("D"));
        return after is null
            ? new CommandAuditFacts { ObjectRef = subject, BusinessKeys = keys }
            : new CommandAuditFacts
            {
                ObjectRef = subject,
                ObjectNumber = after.Number,
                BusinessKeys = keys.With("returnStatus", after.Status.ToString()),
                Changes = AuditDiff.Compute(new { action }, new { action, status = after.Status.ToString(), approval = after.ApprovalStatus.ToString(), version = after.Version }),
            };
    }

    public static CommandAuditFacts Enfia(IEnumerable<EnfiaConfirmationView>? after, string action)
    {
        var list = after?.ToList() ?? [];
        var subject = new ObjectRef(ModuleCode.CMP, "EnfiaConfirmation", list.Count == 1 ? list[0].ConfirmationId.ToString("D") : (list.FirstOrDefault()?.BatchId ?? Guid.Empty).ToString("D"));
        return new CommandAuditFacts
        {
            ObjectRef = subject,
            BusinessKeys = BusinessKeys.Empty.With("count", list.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            Changes = AuditDiff.Compute(new { action }, new { action, count = list.Count }),
        };
    }
}

internal sealed class GenerateAnnualReturnAuditor : ICommandAuditor<GenerateAnnualReturn, AnnualReturnGenerateResponse>
{
    public CommandAuditFacts Describe(GenerateAnnualReturn command, Result<AnnualReturnGenerateResponse>? result) =>
        result is { IsSuccess: true } ok ? ReturnAudit.Facts(ok.Value.AnnualReturn.ReturnId, ok.Value.AnnualReturn, "generate") : ReturnAudit.Facts(Guid.Empty, null, "generate");
}

internal sealed class ValidateAnnualReturnAuditor : ICommandAuditor<ValidateAnnualReturn, AnnualReturnValidateResponse>
{
    public CommandAuditFacts Describe(ValidateAnnualReturn command, Result<AnnualReturnValidateResponse>? result) =>
        ReturnAudit.Facts(command.Request.Id, result is { IsSuccess: true } ok ? ok.Value.AnnualReturn : null, "validate");
}

internal sealed class ApproveAnnualReturnAuditor : ICommandAuditor<ApproveAnnualReturn, AnnualReturnApproveResponse>
{
    public CommandAuditFacts Describe(ApproveAnnualReturn command, Result<AnnualReturnApproveResponse>? result) =>
        ReturnAudit.Facts(command.Request.Id, result is { IsSuccess: true } ok ? ok.Value.AnnualReturn : null, "approve:" + command.Request.Decision);
}

internal sealed class SubmitAnnualReturnAuditor : ICommandAuditor<SubmitAnnualReturn, AnnualReturnSubmitResponse>
{
    public CommandAuditFacts Describe(SubmitAnnualReturn command, Result<AnnualReturnSubmitResponse>? result) =>
        ReturnAudit.Facts(command.Request.Id, result is { IsSuccess: true } ok ? ok.Value.AnnualReturn : null, "submit");
}

internal sealed class RecordAnnualReturnReceiptAuditor : ICommandAuditor<RecordAnnualReturnReceipt, AnnualReturnRecordReceiptResponse>
{
    public CommandAuditFacts Describe(RecordAnnualReturnReceipt command, Result<AnnualReturnRecordReceiptResponse>? result) =>
        ReturnAudit.Facts(command.Request.Id, result is { IsSuccess: true } ok ? ok.Value.AnnualReturn : null, "recordReceipt");
}

internal sealed class AmendAnnualReturnAuditor : ICommandAuditor<AmendAnnualReturn, AnnualReturnAmendResponse>
{
    public CommandAuditFacts Describe(AmendAnnualReturn command, Result<AnnualReturnAmendResponse>? result) =>
        ReturnAudit.Facts(command.Request.Id, result is { IsSuccess: true } ok ? ok.Value.AnnualReturn : null, "amend");
}

internal sealed class ImportEnfiaConfirmationsAuditor : ICommandAuditor<ImportEnfiaConfirmations, EnfiaConfirmationImportResponse>
{
    public CommandAuditFacts Describe(ImportEnfiaConfirmations command, Result<EnfiaConfirmationImportResponse>? result) =>
        ReturnAudit.Enfia(result is { IsSuccess: true } ok ? ok.Value.Confirmations : null, "import");
}

internal sealed class ProposeEnfiaConfirmationsAuditor : ICommandAuditor<ProposeEnfiaConfirmations, EnfiaConfirmationProposeResponse>
{
    public CommandAuditFacts Describe(ProposeEnfiaConfirmations command, Result<EnfiaConfirmationProposeResponse>? result) =>
        ReturnAudit.Enfia(result is { IsSuccess: true } ok ? ok.Value.Confirmations : null, "propose");
}

internal sealed class DecideEnfiaConfirmationsAuditor : ICommandAuditor<DecideEnfiaConfirmations, EnfiaConfirmationDecideResponse>
{
    public CommandAuditFacts Describe(DecideEnfiaConfirmations command, Result<EnfiaConfirmationDecideResponse>? result) =>
        ReturnAudit.Enfia(result is { IsSuccess: true } ok ? ok.Value.Confirmations : null, "decide");
}

internal sealed class TransmitEnfiaConfirmationsAuditor : ICommandAuditor<TransmitEnfiaConfirmations, EnfiaConfirmationTransmitResponse>
{
    public CommandAuditFacts Describe(TransmitEnfiaConfirmations command, Result<EnfiaConfirmationTransmitResponse>? result) =>
        ReturnAudit.Enfia(result is { IsSuccess: true } ok ? ok.Value.Confirmations : null, "transmit");
}

/// <summary>Registration of annual returns and ENFIA confirmations (called once from <c>ComplianceModule</c>).</summary>
internal static class ReturnRegistration
{
    public static IServiceCollection AddReturns(this IServiceCollection services)
    {
        services.AddScoped<AnnualReturnEngine>();
        services.AddScoped<EnfiaEngine>();
        services.AddAuthorityType(ReturnApproval.Definition);
        services.AddOwnerDecidedApprovalType(ReturnApproval.Type);

        services.AddScoped<IValidator<GenerateAnnualReturn>, GenerateAnnualReturnValidator>();
        services.AddScoped<IValidator<ApproveAnnualReturn>, ApproveAnnualReturnValidator>();
        services.AddScoped<IValidator<SubmitAnnualReturn>, SubmitAnnualReturnValidator>();
        services.AddScoped<IValidator<RecordAnnualReturnReceipt>, RecordAnnualReturnReceiptValidator>();
        services.AddScoped<IValidator<AmendAnnualReturn>, AmendAnnualReturnValidator>();
        services.AddScoped<IValidator<ImportEnfiaConfirmations>, ImportEnfiaConfirmationsValidator>();
        services.AddScoped<IValidator<DecideEnfiaConfirmations>, DecideEnfiaConfirmationsValidator>();
        services.AddScoped<IValidator<TransmitEnfiaConfirmations>, TransmitEnfiaConfirmationsValidator>();

        services.AddCommandAuditor<GenerateAnnualReturn, AnnualReturnGenerateResponse, GenerateAnnualReturnAuditor>();
        services.AddCommandAuditor<ValidateAnnualReturn, AnnualReturnValidateResponse, ValidateAnnualReturnAuditor>();
        services.AddCommandAuditor<ApproveAnnualReturn, AnnualReturnApproveResponse, ApproveAnnualReturnAuditor>();
        services.AddCommandAuditor<SubmitAnnualReturn, AnnualReturnSubmitResponse, SubmitAnnualReturnAuditor>();
        services.AddCommandAuditor<RecordAnnualReturnReceipt, AnnualReturnRecordReceiptResponse, RecordAnnualReturnReceiptAuditor>();
        services.AddCommandAuditor<AmendAnnualReturn, AnnualReturnAmendResponse, AmendAnnualReturnAuditor>();
        services.AddCommandAuditor<ImportEnfiaConfirmations, EnfiaConfirmationImportResponse, ImportEnfiaConfirmationsAuditor>();
        services.AddCommandAuditor<ProposeEnfiaConfirmations, EnfiaConfirmationProposeResponse, ProposeEnfiaConfirmationsAuditor>();
        services.AddCommandAuditor<DecideEnfiaConfirmations, EnfiaConfirmationDecideResponse, DecideEnfiaConfirmationsAuditor>();
        services.AddCommandAuditor<TransmitEnfiaConfirmations, EnfiaConfirmationTransmitResponse, TransmitEnfiaConfirmationsAuditor>();

        services.AddCommand<GenerateAnnualReturn, AnnualReturnGenerateResponse, GenerateAnnualReturnHandler>(CommandDescriptor.For("cmp.AnnualReturn.generate"));
        services.AddCommand<ValidateAnnualReturn, AnnualReturnValidateResponse, ValidateAnnualReturnHandler>(CommandDescriptor.For("cmp.AnnualReturn.validate"));
        services.AddCommand<ApproveAnnualReturn, AnnualReturnApproveResponse, ApproveAnnualReturnHandler>(CommandDescriptor.For("cmp.AnnualReturn.approve"));
        services.AddCommand<SubmitAnnualReturn, AnnualReturnSubmitResponse, SubmitAnnualReturnHandler>(CommandDescriptor.For("cmp.AnnualReturn.submit"));
        services.AddCommand<RecordAnnualReturnReceipt, AnnualReturnRecordReceiptResponse, RecordAnnualReturnReceiptHandler>(CommandDescriptor.For("cmp.AnnualReturn.recordReceipt"));
        services.AddCommand<AmendAnnualReturn, AnnualReturnAmendResponse, AmendAnnualReturnHandler>(CommandDescriptor.For("cmp.AnnualReturn.amend"));
        services.AddCommand<ImportEnfiaConfirmations, EnfiaConfirmationImportResponse, ImportEnfiaConfirmationsHandler>(CommandDescriptor.For("cmp.EnfiaConfirmation.import"));
        services.AddCommand<ProposeEnfiaConfirmations, EnfiaConfirmationProposeResponse, ProposeEnfiaConfirmationsHandler>(CommandDescriptor.For("cmp.EnfiaConfirmation.propose"));
        services.AddCommand<DecideEnfiaConfirmations, EnfiaConfirmationDecideResponse, DecideEnfiaConfirmationsHandler>(CommandDescriptor.For("cmp.EnfiaConfirmation.decide"));
        services.AddCommand<TransmitEnfiaConfirmations, EnfiaConfirmationTransmitResponse, TransmitEnfiaConfirmationsHandler>(CommandDescriptor.For("cmp.EnfiaConfirmation.transmit"));
        return services;
    }
}
