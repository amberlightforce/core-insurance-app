using CoreIns.Platform.Retention;
using CoreIns.SharedKernel.Dsar;

namespace CoreIns.Host.Hosting;

/// <summary>Registers the DSAR registry and retention policy. Modules add their own <see cref="IDsarParticipant"/> in their module registration.</summary>
internal static class DsarHosting
{
    public static IServiceCollection AddCoreInsDsar(this IServiceCollection services)
    {
        services.AddSingleton<DsarRetentionPolicy>();
        services.AddSingleton<IDsarParticipant, CoreIns.Platform.Dsar.PlatformDsarParticipant>();
        services.AddSingleton<DsarParticipantRegistry>();
        services.AddLegalHoldGuard();
        return services;
    }

    /// <summary>
    /// Wraps every registered <see cref="IDsarParticipant"/> (registered before this call: modules first) in
    /// <see cref="HoldAwareDsarParticipant"/>, so each module's erasure checks <c>plt.LegalHold</c> first (BO-PLT-07).
    /// </summary>
    private static void AddLegalHoldGuard(this IServiceCollection services)
    {
        var inner = services.Where(d => d.ServiceType == typeof(IDsarParticipant)).ToList();
        foreach (var descriptor in inner)
        {
            services.Remove(descriptor);
            var captured = descriptor;
            var wrapper = new ServiceDescriptor(
                typeof(IDsarParticipant),
                sp =>
                {
                    IDsarParticipant participant = captured switch
                    {
                        { ImplementationInstance: IDsarParticipant instance } => instance,
                        { ImplementationFactory: { } factory } => (IDsarParticipant)factory(sp),
                        _ => (IDsarParticipant)ActivatorUtilities.CreateInstance(sp, captured.ImplementationType!),
                    };
                    return new HoldAwareDsarParticipant(participant, sp.GetRequiredService<HoldQueries>());
                },
                captured.Lifetime);
            DsarParticipantDescriptors.Remember(wrapper, captured.ImplementationType ?? captured.ImplementationInstance?.GetType());
            services.Add(wrapper);
        }
    }
}

/// <summary>
/// Remembers which participant type each hold-aware wrapper descriptor wraps. The wrapper is a factory, so
/// <see cref="ServiceDescriptor.ImplementationType"/> is null; tests that swap a module's participant for a stand-in use this to find it.
/// </summary>
public static class DsarParticipantDescriptors
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ServiceDescriptor, Type> Wrapped = new();

    internal static void Remember(ServiceDescriptor wrapper, Type? inner)
    {
        if (inner is not null)
        {
            Wrapped.AddOrUpdate(wrapper, inner);
        }
    }

    /// <summary>The participant type wrapped by <paramref name="descriptor"/>, or its own implementation type when it is not wrapped.</summary>
    public static Type? InnerType(ServiceDescriptor descriptor) =>
        Wrapped.TryGetValue(descriptor, out var inner) ? inner : descriptor.ImplementationType;
}
