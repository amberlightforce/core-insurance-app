using CoreIns.Modules.Migration.Services.Coexistence;
using CoreIns.Platform.Commands;
using CoreIns.SharedKernel.Results;

namespace CoreIns.Modules.Migration.Commands;

/// <summary>mig.MisdirectedPayment.handoff: writes the legacy hand-off file for the held items (BO-MIG-13).</summary>
internal sealed record HandoffMisdirectedPayments(HandoffBody Body) : ICommand<HandoffView>;

/// <summary>mig.MisdirectedPayment.acknowledge: legacy confirms it took the payment.</summary>
internal sealed record AcknowledgeMisdirectedPayment(AcknowledgeBody Body) : ICommand<MisdirectedPaymentView>;

internal sealed class MisdirectedPaymentCommandHandler(PaymentRerouting service)
    : ICommandHandler<HandoffMisdirectedPayments, HandoffView>, ICommandHandler<AcknowledgeMisdirectedPayment, MisdirectedPaymentView>
{
    public Task<Result<HandoffView>> HandleAsync(HandoffMisdirectedPayments command, CancellationToken cancellationToken) => service.HandoffAsync(command.Body, cancellationToken);

    public Task<Result<MisdirectedPaymentView>> HandleAsync(AcknowledgeMisdirectedPayment command, CancellationToken cancellationToken) => service.AcknowledgeAsync(command.Body, cancellationToken);
}
