using CoreIns.Modules.Migration.Services.Archive;
using CoreIns.Modules.Migration.Services.Decommission;
using CoreIns.Platform.Commands;
using CoreIns.SharedKernel.Results;

namespace CoreIns.Modules.Migration.Commands;

/// <summary>mig.Archive.load: seals legacy objects that were not converted into the read-only archive (BO-MIG-15).</summary>
internal sealed record LoadArchive(ArchiveLoadBody Body) : ICommand<ArchiveLoadView>;

/// <summary>mig.Archive.verify: re-reads sealed copies and checks their hash.</summary>
internal sealed record VerifyArchive(ArchiveVerifyBody Body) : ICommand<ArchiveVerifyView>;

internal sealed class ArchiveLoadHandler(ArchiveLoader loader) : ICommandHandler<LoadArchive, ArchiveLoadView>, ICommandHandler<VerifyArchive, ArchiveVerifyView>
{
    public Task<Result<ArchiveLoadView>> HandleAsync(LoadArchive command, CancellationToken cancellationToken) => loader.LoadAsync(command.Body, cancellationToken);

    public Task<Result<ArchiveVerifyView>> HandleAsync(VerifyArchive command, CancellationToken cancellationToken) => loader.VerifyAsync(command.Body, cancellationToken);
}

/// <summary>mig.Decommission.attest: records the evidence of a step the system cannot see.</summary>
internal sealed record AttestDecommission(DecommissionAttestBody Body) : ICommand<DecommissionChecklistView>;

/// <summary>mig.Decommission.confirm: the second-person decision to decommission legacy, refused while any prerequisite is open.</summary>
internal sealed record ConfirmDecommission(DecommissionConfirmBody Body) : ICommand<DecommissionChecklistView>;

internal sealed class DecommissionCommandHandler(DecommissionService service)
    : ICommandHandler<AttestDecommission, DecommissionChecklistView>, ICommandHandler<ConfirmDecommission, DecommissionChecklistView>
{
    public Task<Result<DecommissionChecklistView>> HandleAsync(AttestDecommission command, CancellationToken cancellationToken) => service.AttestAsync(command.Body, cancellationToken);

    public Task<Result<DecommissionChecklistView>> HandleAsync(ConfirmDecommission command, CancellationToken cancellationToken) => service.ConfirmAsync(command.Body, cancellationToken);
}
