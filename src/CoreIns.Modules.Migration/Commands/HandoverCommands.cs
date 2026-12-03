using CoreIns.Modules.Migration.Services.Handover;
using CoreIns.Platform.Commands;
using CoreIns.SharedKernel.Results;

namespace CoreIns.Modules.Migration.Commands;

/// <summary>mig.Handover.register: records one bureau vehicle or fiscal document as a PENDING unit of a wave (BO-MIG-14).</summary>
internal sealed record RegisterHandoverUnit(HandoverRegisterBody Body) : ICommand<HandoverUnitView>;

/// <summary>mig.Handover.handoff: writes the hand-over file for the PENDING units.</summary>
internal sealed record HandoffHandoverUnits(HandoverHandoffBody Body) : ICommand<HandoverFileView>;

/// <summary>mig.Handover.confirm: records the evidence that the bureau or tax authority took the unit.</summary>
internal sealed record ConfirmHandoverUnit(HandoverConfirmBody Body) : ICommand<HandoverUnitView>;

internal sealed class HandoverCommandHandler(HandoverService service)
    : ICommandHandler<RegisterHandoverUnit, HandoverUnitView>, ICommandHandler<HandoffHandoverUnits, HandoverFileView>, ICommandHandler<ConfirmHandoverUnit, HandoverUnitView>
{
    public Task<Result<HandoverUnitView>> HandleAsync(RegisterHandoverUnit command, CancellationToken cancellationToken) => service.RegisterAsync(command.Body, cancellationToken);

    public Task<Result<HandoverFileView>> HandleAsync(HandoffHandoverUnits command, CancellationToken cancellationToken) => service.HandoffAsync(command.Body, cancellationToken);

    public Task<Result<HandoverUnitView>> HandleAsync(ConfirmHandoverUnit command, CancellationToken cancellationToken) => service.ConfirmAsync(command.Body, cancellationToken);
}
