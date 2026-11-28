using CoreIns.Modules.Work.Contracts;
using CoreIns.Modules.Work.Contracts.Api;
using CoreIns.Modules.Work.Domain;
using CoreIns.Modules.Work.Search;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Search;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;

namespace CoreIns.Modules.Work.Services;

/// <summary>
/// The in-process contract <see cref="IWorkCommandRegistryService"/>: a module adds a palette entry after startup. Entries known at startup
/// are registered with <c>AddPaletteCommands</c> instead. TODO(hardening): the registry is per host, not stored.
/// </summary>
internal sealed class WorkCommandRegistryService(PaletteRegistry registry) : IWorkCommandRegistryService
{
    public Task<CommandRegistryRegisterResponse> RegisterAsync(CommandRegistryRegisterRequest request, CommandOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.CommandId) || string.IsNullOrWhiteSpace(request.Title) || request.Route is not { Length: > 1 } route || route[0] != '/'
            || !Enum.TryParse<ModuleCode>(request.Module, out var module) || !Enum.IsDefined(module))
        {
            throw new DomainException(WorkErrors.Invalid("commandId, module, title and a route starting with / are required."));
        }

        var section = string.Equals(request.Section, PaletteCommand.Command, StringComparison.OrdinalIgnoreCase) ? PaletteCommand.Command : PaletteCommand.Navigation;
        registry.Register(new PaletteCommand(request.CommandId, module, request.Title, route, string.IsNullOrWhiteSpace(request.Permission) ? null : request.Permission, section, request.Keywords));
        return Task.FromResult(new CommandRegistryRegisterResponse());
    }
}
