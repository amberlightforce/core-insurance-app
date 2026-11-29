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
            services.Add(new ServiceDescriptor(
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
                captured.Lifetime));
        }
    }
}
