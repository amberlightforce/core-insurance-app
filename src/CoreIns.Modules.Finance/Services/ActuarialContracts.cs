using CoreIns.Modules.Finance.Commands;
using CoreIns.Modules.Finance.Contracts;
using CoreIns.Modules.Finance.Contracts.Api;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel.Results;

namespace CoreIns.Modules.Finance.Services;

/// <summary>In-process <see cref="IFinanceActuarialInputsService"/> (BO-DAT-09): DAT pulls the policy and claim extract of the ledger.</summary>
internal sealed class FinanceActuarialInputsContract(ActuarialService service) : IFinanceActuarialInputsService
{
    public async Task<ActuarialInputsExtractResponse> ExtractAsync(ActuarialInputsExtractRequest request, CancellationToken cancellationToken = default)
    {
        var result = await service.ExtractAsync(request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? result.Value : throw new DomainException(result.Error!);
    }
}

/// <summary>In-process <see cref="IFinanceActuarialResultsService"/> (BO-DAT-09): DAT submits, validates and reads actuarial result sets; approval stays a FIN decision.</summary>
internal sealed class FinanceActuarialResultsContract(
    RequestContext context, ActuarialService service, ICommandHandler<SubmitActuarialResults, ActuarialResultsSubmitResponse> submit) : IFinanceActuarialResultsService
{
    public async Task<ActuarialResultsGetResponse> GetAsync(string id, CancellationToken cancellationToken = default)
    {
        var result = await service.GetAsync(id, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? result.Value : throw new DomainException(result.Error!);
    }

    public async Task<ActuarialResultsValidateResponse> ValidateAsync(ActuarialResultsValidateRequest request, CancellationToken cancellationToken = default)
    {
        var result = await service.ValidateAsync(request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? result.Value : throw new DomainException(result.Error!);
    }

    public async Task<ActuarialResultsSubmitResponse> SubmitAsync(ActuarialResultsSubmitRequest request, CommandOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        using (context.Use(options.IdempotencyKey, options.DryRun))
        {
            var result = await submit.HandleAsync(new SubmitActuarialResults(request), cancellationToken).ConfigureAwait(false);
            return result.IsSuccess ? result.Value : throw new DomainException(result.Error!);
        }
    }
}
