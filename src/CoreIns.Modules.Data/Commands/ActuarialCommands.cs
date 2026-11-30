using CoreIns.Modules.Data.Contracts.Api;
using CoreIns.Modules.Data.Services.Actuarial;
using CoreIns.Platform.Commands;
using CoreIns.SharedKernel.Results;

namespace CoreIns.Modules.Data.Commands;

/// <summary><c>dat.Actuarial.inputSet</c> (BO-DAT-09).</summary>
internal sealed record CreateActuarialInputSet(ActuarialInputSetRequest Request) : ICommand<ActuarialInputSetResponse>;

internal sealed class CreateActuarialInputSetHandler(ActuarialWorkflow workflow) : ICommandHandler<CreateActuarialInputSet, ActuarialInputSetResponse>
{
    public Task<Result<ActuarialInputSetResponse>> HandleAsync(CreateActuarialInputSet command, CancellationToken cancellationToken) => workflow.InputSetAsync(command.Request, cancellationToken);
}

/// <summary><c>dat.Actuarial.run</c>.</summary>
internal sealed record RunActuarial(ActuarialRunRequest Request) : ICommand<ActuarialRunResponse>;

internal sealed class RunActuarialHandler(ActuarialWorkflow workflow) : ICommandHandler<RunActuarial, ActuarialRunResponse>
{
    public Task<Result<ActuarialRunResponse>> HandleAsync(RunActuarial command, CancellationToken cancellationToken) => workflow.RunAsync(command.Request, cancellationToken);
}

/// <summary><c>dat.ActuarialResultSet.submit</c>.</summary>
internal sealed record SubmitActuarialResultSet(ActuarialResultSetSubmitRequest Request) : ICommand<ActuarialResultSetSubmitResponse>;

internal sealed class SubmitActuarialResultSetHandler(ActuarialWorkflow workflow) : ICommandHandler<SubmitActuarialResultSet, ActuarialResultSetSubmitResponse>
{
    public Task<Result<ActuarialResultSetSubmitResponse>> HandleAsync(SubmitActuarialResultSet command, CancellationToken cancellationToken) => workflow.SubmitResultSetAsync(command.Request, cancellationToken);
}

/// <summary><c>dat.Actuarial.supersede</c>.</summary>
internal sealed record SupersedeActuarialRun(ActuarialSupersedeRequest Request) : ICommand<ActuarialSupersedeResponse>;

internal sealed class SupersedeActuarialRunHandler(ActuarialWorkflow workflow) : ICommandHandler<SupersedeActuarialRun, ActuarialSupersedeResponse>
{
    public Task<Result<ActuarialSupersedeResponse>> HandleAsync(SupersedeActuarialRun command, CancellationToken cancellationToken) => workflow.SupersedeAsync(command.Request, cancellationToken);
}

/// <summary><c>dat.ScrResults.submit</c>.</summary>
internal sealed record SubmitScrResults(ScrResultsSubmitRequest Request) : ICommand<ScrResultsSubmitResponse>;

internal sealed class SubmitScrResultsHandler(ScrResults scr) : ICommandHandler<SubmitScrResults, ScrResultsSubmitResponse>
{
    public Task<Result<ScrResultsSubmitResponse>> HandleAsync(SubmitScrResults command, CancellationToken cancellationToken) => scr.SubmitAsync(command.Request, cancellationToken);
}

/// <summary><c>dat.ScrResults.accept</c>.</summary>
internal sealed record AcceptScrResults(ScrResultsAcceptRequest Request) : ICommand<ScrResultsAcceptResponse>;

internal sealed class AcceptScrResultsHandler(ScrResults scr) : ICommandHandler<AcceptScrResults, ScrResultsAcceptResponse>
{
    public Task<Result<ScrResultsAcceptResponse>> HandleAsync(AcceptScrResults command, CancellationToken cancellationToken) => scr.AcceptAsync(command.Request, cancellationToken);
}
