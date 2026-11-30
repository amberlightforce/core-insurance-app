using CoreIns.Modules.Finance.Contracts.Api;
using CoreIns.Modules.Finance.Domain;
using CoreIns.Modules.Finance.Services;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Modules.Finance.Commands;

/// <summary><c>fin.Close.evidencePack</c> (BO-FIN-05): seals the evidence of a soft-closed or locked period into the document archive.</summary>
internal sealed record SealEvidencePack(string Period, string? Reason) : ICommand<CloseEvidencePackResponse>;

internal sealed class SealEvidencePackValidator : AbstractValidator<SealEvidencePack>
{
    public SealEvidencePackValidator()
    {
        RuleFor(c => c.Period).Must(PeriodClose.IsPeriodCode).WithMessage("period must be yyyy-MM.");
        RuleFor(c => c.Reason).MaximumLength(1000);
    }
}

internal sealed class SealEvidencePackAuditor : ICommandAuditor<SealEvidencePack, CloseEvidencePackResponse>
{
    public CommandAuditFacts Describe(SealEvidencePack command, Result<CloseEvidencePackResponse>? result) => new()
    {
        ObjectRef = new ObjectRef(ModuleCode.FIN, "FinancialPeriod", command.Period),
        BusinessKeys = BusinessKeys.Empty.With("period", command.Period),
    };
}

internal sealed class SealEvidencePackHandler(EvidencePackService service, RequestContext context) : ICommandHandler<SealEvidencePack, CloseEvidencePackResponse>
{
    public Task<Result<CloseEvidencePackResponse>> HandleAsync(SealEvidencePack command, CancellationToken cancellationToken)
    {
        context.Reason = string.IsNullOrWhiteSpace(command.Reason) ? null : command.Reason.Trim();
        return service.SealAsync(command.Period, command.Reason, cancellationToken);
    }
}

internal static class EvidencePackRegistration
{
    public static IServiceCollection AddEvidencePacks(this IServiceCollection services)
    {
        services.AddScoped<EvidencePackService>();
        services.AddScoped<IValidator<SealEvidencePack>, SealEvidencePackValidator>();
        services.AddCommandAuditor<SealEvidencePack, CloseEvidencePackResponse, SealEvidencePackAuditor>();
        services.AddCommand<SealEvidencePack, CloseEvidencePackResponse, SealEvidencePackHandler>(CommandDescriptor.For("fin.Close.evidencePack"));
        return services;
    }
}
