using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Platform.Search;

/// <summary>
/// One hit of the global search (BO-WRK-14). It carries a display title and business numbers only: never an identifier, a birth date or free
/// text (P2), because the hit is shown to every holder of the source's read permission.
/// </summary>
/// <param name="Id">Id of the object (a string: some objects have business keys).</param>
/// <param name="Title">Display name or business number.</param>
/// <param name="Subtitle">A second line (a business number, a state); never personal data beyond the display name.</param>
/// <param name="Status">Optional status code.</param>
/// <param name="Target">The object reference the UI turns into a route.</param>
public sealed record GlobalSearchHit(string Id, string Title, string? Subtitle, string? Status, ObjectRef Target);

/// <summary>
/// A module's read port for the global search. The Work module asks every registered source whose <see cref="ReadPermission"/> the caller holds,
/// one at a time, with a cap; a source scopes itself to the request's legal entity and applies its own masking.
/// </summary>
public interface IGlobalSearchSource
{
    /// <summary>Result group: PARTY, POLICY, CLAIM, QUOTE, DOCUMENT, NOTE, ACTIVITY.</summary>
    string Kind { get; }

    /// <summary>Owning module.</summary>
    ModuleCode Owner { get; }

    /// <summary>The permission (an operation's <c>x-permission</c>) the caller needs to read this kind of object.</summary>
    string ReadPermission { get; }

    /// <summary>At most <paramref name="limit"/> hits for <paramref name="query"/> (already trimmed, at least 2 characters).</summary>
    Task<IReadOnlyList<GlobalSearchHit>> SearchAsync(string query, int limit, CancellationToken cancellationToken);
}

/// <summary>An entry of the command palette that a module registers at startup (<c>wrk.CommandRegistry.register</c>).</summary>
/// <param name="Id">Stable id, e.g. <c>pol.policies</c>.</param>
/// <param name="Module">Owning module.</param>
/// <param name="Title">Palette title (UI translates by id when it has a key; this is the fallback).</param>
/// <param name="Route">UI route the entry opens.</param>
/// <param name="Permission">Permission the caller must hold to see the entry; null = every authenticated staff user.</param>
/// <param name="Section">NAVIGATION or COMMAND.</param>
/// <param name="Keywords">Extra search words.</param>
public sealed record PaletteCommand(string Id, ModuleCode Module, string Title, string Route, string? Permission, string Section = PaletteCommand.Navigation, IReadOnlyList<string>? Keywords = null)
{
    /// <summary>Opens a page.</summary>
    public const string Navigation = "NAVIGATION";

    /// <summary>Starts an action.</summary>
    public const string Command = "COMMAND";
}

/// <summary>Registration helpers for the global search and the palette.</summary>
public static class GlobalSearchRegistration
{
    /// <summary>Registers a module's search source (scoped: sources read through the request's database session).</summary>
    public static IServiceCollection AddGlobalSearchSource<TSource>(this IServiceCollection services)
        where TSource : class, IGlobalSearchSource
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddScoped<IGlobalSearchSource, TSource>();
        return services;
    }

    /// <summary>Registers palette entries at startup.</summary>
    public static IServiceCollection AddPaletteCommands(this IServiceCollection services, params PaletteCommand[] commands)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(commands);
        foreach (var command in commands)
        {
            services.AddSingleton(command);
        }

        return services;
    }
}
