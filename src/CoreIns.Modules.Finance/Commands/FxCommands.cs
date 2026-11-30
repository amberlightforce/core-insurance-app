using CoreIns.Modules.Finance.Contracts.Api;
using CoreIns.Modules.Finance.Services;
using CoreIns.Platform.Commands;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Modules.Finance.Commands;

/// <summary>A command of the FX operations (BO-FIN-12); the object of the audit record is the period, or the rate pair.</summary>
internal interface IFxCommand<TResult> : ICommand<TResult>
{
    string ObjectKey { get; }

    Task<Result<TResult>> ExecuteAsync(FxService fx, FxRateSource rates, CancellationToken cancellationToken);
}

internal sealed record RevalueFx(FxRevalueRequest Request) : IFxCommand<FxRevalueResponse>
{
    public string ObjectKey => Request.PeriodEnd;

    public Task<Result<FxRevalueResponse>> ExecuteAsync(FxService fx, FxRateSource rates, CancellationToken cancellationToken) => fx.RevalueAsync(Request, cancellationToken);
}

internal sealed record TranslateFx(FxTranslateRequest Request) : IFxCommand<FxTranslateResponse>
{
    public string ObjectKey => Request.PeriodEnd;

    public Task<Result<FxTranslateResponse>> ExecuteAsync(FxService fx, FxRateSource rates, CancellationToken cancellationToken) => fx.TranslateAsync(Request, cancellationToken);
}

internal sealed record RecordFxRate(FxRecordRateRequest Request) : IFxCommand<FxRecordRateResponse>
{
    public string ObjectKey => $"{Request.BaseCurrency}/{Request.QuoteCurrency}@{Request.RateDate}";

    public Task<Result<FxRecordRateResponse>> ExecuteAsync(FxService fx, FxRateSource rates, CancellationToken cancellationToken) => rates.RecordAsync(Request, cancellationToken);
}

internal sealed class FxValidator<TCommand, TResult> : AbstractValidator<TCommand>
    where TCommand : IFxCommand<TResult>
{
    public FxValidator()
    {
        RuleFor(c => c.ObjectKey).MaximumLength(100);
    }
}

internal sealed class FxAuditor<TCommand, TResult> : ICommandAuditor<TCommand, TResult>
    where TCommand : IFxCommand<TResult>
{
    public CommandAuditFacts Describe(TCommand command, Result<TResult>? result) => new()
    {
        ObjectRef = new ObjectRef(ModuleCode.FIN, "FxRun", command.ObjectKey),
        BusinessKeys = BusinessKeys.Empty.With("key", command.ObjectKey),
    };
}

internal sealed class FxHandler<TCommand, TResult>(FxService fx, FxRateSource rates) : ICommandHandler<TCommand, TResult>
    where TCommand : IFxCommand<TResult>
{
    public Task<Result<TResult>> HandleAsync(TCommand command, CancellationToken cancellationToken) => command.ExecuteAsync(fx, rates, cancellationToken);
}

/// <summary>Registration of the FX commands (called once from <c>FinanceModule</c>).</summary>
internal static class FxRegistration
{
    public static IServiceCollection AddFx(this IServiceCollection services)
    {
        services.AddScoped<FxRateSource>();
        services.AddScoped<FxService>();
        Register<RevalueFx, FxRevalueResponse>(services, "fin.Fx.revalue", dryRun: true);
        Register<TranslateFx, FxTranslateResponse>(services, "fin.Fx.translate", dryRun: true);
        Register<RecordFxRate, FxRecordRateResponse>(services, "fin.Fx.recordRate");
        return services;
    }

    private static void Register<TCommand, TResult>(IServiceCollection services, string operation, bool dryRun = false)
        where TCommand : class, IFxCommand<TResult>
    {
        services.AddScoped<IValidator<TCommand>, FxValidator<TCommand, TResult>>();
        services.AddCommandAuditor<TCommand, TResult, FxAuditor<TCommand, TResult>>();
        services.AddCommand<TCommand, TResult, FxHandler<TCommand, TResult>>(CommandDescriptor.For(operation) with { SupportsDryRun = dryRun });
    }
}
