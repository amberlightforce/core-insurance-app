using CoreIns.Modules.Market.Contracts;
using CoreIns.Modules.Market.Contracts.Api;
using CoreIns.Modules.Market.Commands;
using CoreIns.Modules.Market.Contracts.Spi;
using CoreIns.Modules.Market.Domain;
using CoreIns.Modules.Market.Persistence;
using CoreIns.Modules.Market.Queries;
using CoreIns.Modules.Market.Services;
using CoreIns.Platform;
using CoreIns.Platform.Approvals;
using CoreIns.Platform.Authority;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Configuration;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Persistence;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace CoreIns.Modules.Market;

/// <summary>
/// Composition entry point of the Market module (PRD-17 Multi-market). The Host calls <see cref="AddMarketModule"/>;
/// the migrate job applies <see cref="Databases"/>. Scope so far: the legal-entity registry, the configuration resolver over core defaults
/// and country-pack data, rounding, the Production gate for non-Settled values, tax treatment and calculation, and (SL5-MKT-STATE) the persisted
/// append-only configuration states with the pack-version registry and resolution by any recorded hash.
/// </summary>
public static class MarketModule
{
    /// <summary>PostgreSQL schema owned by this module. No other module reads it.</summary>
    public const string Schema = "mkt";

    /// <summary>All PostgreSQL schemas owned by this module, created by the migrate job.</summary>
    public static IReadOnlyList<string> Schemas { get; } = [Schema];

    /// <summary>
    /// The module database for the migrate job: EF Core migrations of <c>mkt</c>, then least-privilege grants for the app role. The legal-entity
    /// registry and the pack activations move (SELECT, INSERT, UPDATE); the pack versions and the configuration states are append-only
    /// (SELECT, INSERT: a state or a version can never be rewritten, and triggers refuse UPDATE and DELETE for every role). Nothing gets DELETE.
    /// </summary>
    public static IReadOnlyList<ModuleDatabaseDefinition> Databases { get; } =
    [
        new(
            ModuleCode.MKT,
            Schema,
            connectionString => ModuleDbContextRegistration.CreateForMigration<MarketDbContext>(connectionString, Schema),
            appRole =>
            [
                $"REVOKE ALL ON ALL TABLES IN SCHEMA {Schema} FROM {appRole}",
                $"GRANT SELECT, INSERT, UPDATE ON {Schema}.legal_entity, {Schema}.pack_activation, {Schema}.config_change_request, {Schema}.spi_change, {Schema}.terminology_entry TO {appRole}",
                $"GRANT SELECT, INSERT, UPDATE, DELETE ON {Schema}.config_change_item TO {appRole}",
                $"GRANT SELECT, INSERT ON {Schema}.pack_version, {Schema}.pack_version_event, {Schema}.config_state TO {appRole}",
                $"GRANT UPDATE ON {Schema}.config_state_writer_lock TO {appRole}",
                $"GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA {Schema} TO {appRole}",
            ]),
    ];

    /// <summary>Registers the module's services: DbContext, registry, resolver, in-process contracts, error definitions.</summary>
    public static IServiceCollection AddMarketModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddModuleDbContext<MarketDbContext>(Schema);

        // The registry replaces the platform's stamp-based directory (D-CON-33).
        services.TryAddSingleton<LegalEntityRegistry>();
        services.RemoveAll<ILegalEntityDirectory>();
        services.AddSingleton<ILegalEntityDirectory, MarketLegalEntityDirectory>();

        // Configuration states (SL5-MKT-STATE, D-SL5-06): persisted, append-only, built from the pack versions registered from the data this
        // release ships (bound by the Host). Genesis is written under an advisory lock when the host starts, or on first read.
        services.TryAddSingleton(sp => new PersistedConfigurationStates(
            sp.GetRequiredService<NpgsqlDataSource>(), sp.GetServices<IPackConfigurationSource>(), sp.GetRequiredService<IClock>(),
            sp.GetRequiredService<ILogger<PersistedConfigurationStates>>()));
        services.TryAddSingleton<IConfigurationStates>(sp => sp.GetRequiredService<PersistedConfigurationStates>());
        services.TryAddSingleton(sp => new ConfigurationEngine(
            sp.GetRequiredService<IConfigurationStates>(), sp.GetRequiredService<LegalEntityRegistry>(), sp.GetRequiredService<IHostEnvironment>(),
            sp.GetRequiredService<IClock>()));
        services.AddHostedService<ConfigurationStatesStartup>();
        services.AddScoped<PackRegistryService>();
        services.AddScoped<PackActivationEngine>();
        services.AddScoped<PackLifecycleEngine>();
        services.AddAuthorityType(new AuthorityTypeDefinition(AuthorityTypeCode.Parse(ActivationSupport.Authority), ModuleCode.MKT,
            new LocalizedText("Ενεργοποίηση πακέτου", "Pack activation"),
            [new AuthorityDimensionDefinition("pack", DimensionKind.Code), new AuthorityDimensionDefinition("legalEntity", DimensionKind.Code)]));
        services.AddOwnerDecidedApprovalType(ActivationSupport.ApprovalType);

        // Configuration change requests (BO-MKT-01): the owner requests approvals in process and decides them through its own operations.
        services.AddScoped<ConfigChangeEngine>();
        services.AddAuthorityType(new AuthorityTypeDefinition(AuthorityTypeCode.Parse(ConfigChangeSupport.Authority), ModuleCode.MKT,
            new LocalizedText("Αλλαγή ρυθμίσεων", "Configuration change"),
            [new AuthorityDimensionDefinition("legalEntity", DimensionKind.Code)]));
        services.AddOwnerDecidedApprovalType(ConfigChangeSupport.ApprovalType);
        services.AddCommandAuditor<CreateConfigChange, ConfigChangeRequestCreateResponse, CreateConfigChangeAuditor>();
        services.AddCommand<CreateConfigChange, ConfigChangeRequestCreateResponse, CreateConfigChangeHandler>(CommandDescriptor.For("mkt.ConfigChangeRequest.create") with { SupportsDryRun = true });
        services.AddCommandAuditor<UpdateConfigChange, ConfigChangeRequestUpdateResponse, UpdateConfigChangeAuditor>();
        services.AddCommand<UpdateConfigChange, ConfigChangeRequestUpdateResponse, UpdateConfigChangeHandler>(CommandDescriptor.For("mkt.ConfigChangeRequest.update"));
        services.AddCommandAuditor<SubmitConfigChange, ConfigChangeRequestSubmitResponse, SubmitConfigChangeAuditor>();
        services.AddCommand<SubmitConfigChange, ConfigChangeRequestSubmitResponse, SubmitConfigChangeHandler>(CommandDescriptor.For("mkt.ConfigChangeRequest.submit"));
        services.AddCommandAuditor<ApproveConfigChange, ConfigChangeRequestApproveResponse, ApproveConfigChangeAuditor>();
        services.AddCommand<ApproveConfigChange, ConfigChangeRequestApproveResponse, ApproveConfigChangeHandler>(CommandDescriptor.For("mkt.ConfigChangeRequest.approve"));
        services.AddCommandAuditor<RejectConfigChange, ConfigChangeRequestRejectResponse, RejectConfigChangeAuditor>();
        services.AddCommand<RejectConfigChange, ConfigChangeRequestRejectResponse, RejectConfigChangeHandler>(CommandDescriptor.For("mkt.ConfigChangeRequest.reject"));
        services.AddCommandAuditor<WithdrawConfigChange, ConfigChangeRequestWithdrawResponse, WithdrawConfigChangeAuditor>();
        services.AddCommand<WithdrawConfigChange, ConfigChangeRequestWithdrawResponse, WithdrawConfigChangeHandler>(CommandDescriptor.For("mkt.ConfigChangeRequest.withdraw"));
        services.AddCommandAuditor<ScheduleConfigChange, ConfigChangeRequestScheduleResponse, ScheduleConfigChangeAuditor>();
        services.AddCommand<ScheduleConfigChange, ConfigChangeRequestScheduleResponse, ScheduleConfigChangeHandler>(CommandDescriptor.For("mkt.ConfigChangeRequest.schedule"));
        services.AddCommandAuditor<RebaseConfigChange, ConfigChangeRequestRebaseResponse, RebaseConfigChangeAuditor>();
        services.AddCommand<RebaseConfigChange, ConfigChangeRequestRebaseResponse, RebaseConfigChangeHandler>(CommandDescriptor.For("mkt.ConfigChangeRequest.rebase"));
        services.AddCommandAuditor<PreviewConfigChange, ConfigChangeRequestPreviewResponse, PreviewConfigChangeAuditor>();
        services.AddCommand<PreviewConfigChange, ConfigChangeRequestPreviewResponse, PreviewConfigChangeHandler>(CommandDescriptor.For("mkt.ConfigChangeRequest.preview"));
        services.AddCommandAuditor<ImportConfigChange, ConfigChangeRequestImportResponse, ImportConfigChangeAuditor>();
        services.AddCommand<ImportConfigChange, ConfigChangeRequestImportResponse, ImportConfigChangeHandler>(CommandDescriptor.For("mkt.ConfigChangeRequest.import"));
        services.AddCommandAuditor<ApplyDueConfigChange, string, ApplyDueConfigChangeAuditor>();
        services.AddCommand<ApplyDueConfigChange, string, ApplyDueConfigChangeHandler>(CommandDescriptor.For("mkt.ConfigChangeRequest.applyDue") with { RequiresIdempotencyKey = false, Idempotent = false });
        services.AddSingleton<ConfigChangeSweepRunner>();
        if (string.Equals(configuration["APP_ROLE"], "worker", StringComparison.OrdinalIgnoreCase))
        {
            services.AddHostedService<ConfigChangeSweeper>();
        }

        services.AddCommandAuditor<RequestPackRollback, PackRollbackResponse, RequestPackRollbackAuditor>();
        services.AddCommand<RequestPackRollback, PackRollbackResponse, RequestPackRollbackHandler>(CommandDescriptor.For("mkt.Pack.rollback") with { SupportsDryRun = true });
        services.AddCommandAuditor<RequestPackActivation, PackScheduleActivationResponse, RequestPackActivationAuditor>();
        services.AddCommand<RequestPackActivation, PackScheduleActivationResponse, RequestPackActivationHandler>(CommandDescriptor.For("mkt.Pack.scheduleActivation") with { SupportsDryRun = true });
        services.AddCommandAuditor<CertifyPack, PackCertifyResponse, CertifyPackAuditor>();
        services.AddCommand<CertifyPack, PackCertifyResponse, CertifyPackHandler>(CommandDescriptor.For("mkt.Pack.certify"));
        services.AddCommandAuditor<PublishPack, PackPublishResponse, PublishPackAuditor>();
        services.AddCommand<PublishPack, PackPublishResponse, PublishPackHandler>(CommandDescriptor.For("mkt.Pack.publish"));
        services.AddCommandAuditor<DeprecatePack, PackDeprecateResponse, DeprecatePackAuditor>();
        services.AddCommand<DeprecatePack, PackDeprecateResponse, DeprecatePackHandler>(CommandDescriptor.For("mkt.Pack.deprecate"));
        // SPI catalogue, bind and suspend (BO-MKT-09): maker-checker changes the guard reads, so a suspended SPI fails closed for its callers.
        services.AddScoped<SpiChangeEngine>();
        services.AddScoped<SpiSuspensionGuard>();
        services.AddScoped<MarketSpiService>();
        services.AddScoped<IMarketSpiService>(sp => sp.GetRequiredService<MarketSpiService>());
        services.AddCommandAuditor<BindSpi, SpiBindResponse, BindSpiAuditor>();
        services.AddCommand<BindSpi, SpiBindResponse, BindSpiHandler>(CommandDescriptor.For("mkt.Spi.bind"));
        services.AddCommandAuditor<SuspendSpi, SpiSuspendResponse, SuspendSpiAuditor>();
        services.AddCommand<SuspendSpi, SpiSuspendResponse, SuspendSpiHandler>(CommandDescriptor.For("mkt.Spi.suspend") with { SupportsDryRun = true });
        // Localisation and terminology (BO-MKT-07): the web i18n JSON as the el/en bundle, language rules from the bound pack, maker-checker terminology.
        services.TryAddSingleton(_ => UiBundles.FromAssembly());
        services.AddScoped<MarketL10nService>();
        services.AddScoped<IMarketL10nService>(sp => sp.GetRequiredService<MarketL10nService>());
        services.AddScoped<TerminologyEngine>();
        services.AddCommandAuditor<ProposeTerm, TerminologyProposeResponse, ProposeTermAuditor>();
        services.AddCommand<ProposeTerm, TerminologyProposeResponse, ProposeTermHandler>(CommandDescriptor.For("mkt.Terminology.propose") with { SupportsDryRun = true });
        services.AddCommandAuditor<ApproveTerm, TerminologyApproveResponse, ApproveTermAuditor>();
        services.AddCommand<ApproveTerm, TerminologyApproveResponse, ApproveTermHandler>(CommandDescriptor.For("mkt.Terminology.approve"));
        services.AddCommandAuditor<DecidePackActivation, PackActivationDecideResponse, DecidePackActivationAuditor>();
        services.AddCommand<DecidePackActivation, PackActivationDecideResponse, DecidePackActivationHandler>(CommandDescriptor.For("mkt.PackActivation.decide"));

        // MKT is the configuration authority (D-SLC-15): the platform's resolver, and so the hash pinned per request, is MKT's.
        services.RemoveAll<IConfigurationResolver>();
        services.AddSingleton<IConfigurationResolver, MarketConfigurationResolver>();

        // In-process contracts other modules call (D-ARC-16).
        services.AddScoped<MarketConfigurationService>();
        services.AddScoped<ConfigurationLineageService>();
        services.AddScoped<IMarketConfigurationService>(sp => sp.GetRequiredService<MarketConfigurationService>());
        services.AddScoped<MarketRoundingService>();
        services.AddScoped<IMarketRoundingService>(sp => sp.GetRequiredService<MarketRoundingService>());
        services.AddScoped<IMarketCapabilityService, MarketCapabilityService>();
        services.AddSingleton<StatutoryClockAndCodeService>();
        services.AddScoped<MarketCurrencyService>();
        services.AddScoped<IMarketCurrencyService>(sp => sp.GetRequiredService<MarketCurrencyService>());
        services.AddSingleton<MarketRiskLocationService>();
        services.AddSingleton<IMarketRiskLocationService>(sp => sp.GetRequiredService<MarketRiskLocationService>());
        services.TryAddSingleton<CrossBorderRegister>();
        services.AddSingleton<MarketCrossBorderService>();
        services.AddSingleton<IMarketCrossBorderService>(sp => sp.GetRequiredService<MarketCrossBorderService>());

        // SPI 4 treatment (SL3-MKT-TREATMENT): rows are pack data in the state, the calculator holds no default. Scoped: it prices under the
        // configuration hash pinned for the unit of work (REQ-MKT-051).
        services.TryAddScoped<MarketTaxCalculator>();
        services.TryAddScoped<ITaxCalculator>(sp => sp.GetRequiredService<MarketTaxCalculator>());

        services.AddErrorDefinitions(Errors);
        return services;
    }

    /// <summary>Status, bilingual title and description of every MKT-ERR code the slice raises (RFC 9457, D-API-15).</summary>
    internal static ErrorDefinition[] Errors { get; } =
    [
        ErrorDefinition.For(ModuleCode.MKT, "PACK-VALIDATION", 422, "Μη έγκυρη ενεργοποίηση", "Invalid pack activation"),
        ErrorDefinition.For(ModuleCode.MKT, "STALE", 409, "Το πακέτο άλλαξε", "The pack state changed"),
        ErrorDefinition.For(ModuleCode.MKT, "SOD-VIOLATION", 403, "Παραβίαση διαχωρισμού καθηκόντων", "Separation of duties violation"),
        ErrorDefinition.For(ModuleCode.MKT, "CFG-VALIDATION", 422, "Μη έγκυρο αίτημα ρυθμίσεων", "The configuration request is invalid")
            .Describe("Ελέγξτε τα πεδία του αιτήματος.", "Check the request fields."),
        ErrorDefinition.For(ModuleCode.MKT, "CFG-UNKNOWN-KEY", 422, "Άγνωστο κλειδί ρυθμίσεων", "Unknown configuration key")
            .Describe("Το κλειδί δεν είναι καταχωρισμένο στο μητρώο κλειδιών.", "The key is not registered in the key registry."),
        ErrorDefinition.For(ModuleCode.MKT, "CFG-LEGAL-ENTITY-UNKNOWN", 404, "Άγνωστη νομική οντότητα", "Unknown legal entity")
            .Describe("Η νομική οντότητα δεν υπάρχει στο μητρώο.", "The legal entity is not in the registry."),
        ErrorDefinition.For(ModuleCode.MKT, "CFG-TIMEBASIS-MISSING", 422, "Λείπει η ημερομηνία βάσης χρόνου", "The time-basis date is missing")
            .Describe("Το κλειδί επιλύεται με ημερομηνία φορολογικού γεγονότος· δώστε την στο timeBasisDates.", "The key resolves on the tax-point date; give it in timeBasisDates."),
        ErrorDefinition.For(ModuleCode.MKT, "CFG-NOT-SETTLED", 422, "Η τιμή δεν είναι οριστικοποιημένη", "The value is not Settled")
            .Describe("Στην παραγωγή δεν επιτρέπονται τιμές που δεν έχουν νομική οριστικοποίηση.", "Production refuses values whose legal status is not Settled."),
        ErrorDefinition.For(ModuleCode.MKT, "CFG-HASH-UNKNOWN", 404, "Άγνωστη κατάσταση ρυθμίσεων", "Unknown configuration state")
            .Describe("Το hash ρυθμίσεων δεν είναι γνωστό σε αυτό το stamp.", "The configuration hash is not known to this stamp."),
        ErrorDefinition.For(ModuleCode.MKT, "CFG-RULE-MISSING", 422, "Λείπει κανόνας", "A rule is missing")
            .Describe("Δεν υπάρχει κανόνας· η λειτουργία αποτυγχάνει κλειστά.", "No rule exists; the operation fails closed."),
        ErrorDefinition.For(ModuleCode.MKT, "L10N-VALIDATION", 422, "Μη έγκυρο αίτημα εντοπισμού", "The localisation request is invalid")
            .Describe("Ελέγξτε τις παραμέτρους του αιτήματος.", "Check the request parameters."),
        ErrorDefinition.For(ModuleCode.MKT, "L10N-UNSUPPORTED-LANGUAGE", 422, "Μη υποστηριζόμενη γλώσσα", "Unsupported language")
            .Describe("Δεν υπάρχει πακέτο μηνυμάτων ή κανόνες για τη γλώσσα.", "No message bundle or language rules are held for the language."),
        ErrorDefinition.For(ModuleCode.MKT, "TERM-VALIDATION", 422, "Μη έγκυρος όρος", "The term is invalid")
            .Describe("Απαιτούνται όρος και απόδοση στα ελληνικά και στα αγγλικά.", "A term and a wording in Greek and English are required."),
        ErrorDefinition.For(ModuleCode.MKT, "TERM-NOT-FOUND", 404, "Άγνωστη πρόταση όρου", "Unknown term proposal")
            .Describe("Δεν υπάρχει τέτοια πρόταση.", "No such proposal exists."),
        ErrorDefinition.For(ModuleCode.MKT, "SPI-VALIDATION", 422, "Μη έγκυρο αίτημα SPI", "The SPI request is invalid")
            .Describe("Ελέγξτε τον τύπο συναλλαγής και την πηγή ακύρωσης.", "Check the transaction kind and the cancellation source."),
        ErrorDefinition.For(ModuleCode.MKT, "SPI-RULE-MISSING", 422, "Λείπει κανόνας SPI", "An SPI rule is missing")
            .Describe("Δεν υπάρχει κανόνας μεταχείρισης φόρου· η λειτουργία αποτυγχάνει κλειστά.", "No tax treatment rule exists; the operation fails closed."),
        ErrorDefinition.For(ModuleCode.MKT, "SPI-UNKNOWN", 422, "Άγνωστο SPI", "Unknown SPI")
            .Describe("Το SPI δεν διαχειρίζεται το MKT.", "MKT does not govern this SPI."),
        ErrorDefinition.For(ModuleCode.MKT, "SPI-NOT-IN-PACK-SET", 422, "Η υλοποίηση δεν ανήκει στο σύνολο πακέτων", "The implementation is not in the pack set")
            .Describe("Μόνο υλοποίηση που παρέχει το εγκατεστημένο σύνολο πακέτων μπορεί να δεσμευτεί.", "Only an implementation the deployed pack set provides can be bound."),
        ErrorDefinition.For(ModuleCode.MKT, "SPI-PRODUCTION-BOUND", 422, "Η δέσμευση SPI δεν αλλάζει στην παραγωγή", "SPI binding does not change in Production")
            .Describe("Στην παραγωγή ισχύει η δέσμευση της ρύθμισης του host.", "In Production the host configuration binding is authoritative."),
        ErrorDefinition.For(ModuleCode.MKT, "SPI-CHANGE-NOT-FOUND", 404, "Άγνωστη αλλαγή SPI", "Unknown SPI change")
            .Describe("Δεν υπάρχει εκκρεμής αλλαγή με αυτό το αναγνωριστικό.", "No pending change has this id."),
        ErrorDefinition.For(ModuleCode.MKT, "CFG-REQUEST-NOT-FOUND", 404, "Άγνωστο αίτημα αλλαγής ρυθμίσεων", "Unknown configuration change request")
            .Describe("Το αίτημα δεν υπάρχει για αυτή τη νομική οντότητα.", "The request does not exist for this legal entity."),
        ErrorDefinition.For(ModuleCode.MKT, "PACK-NOT-FOUND", 404, "Άγνωστο πακέτο χώρας", "Unknown pack")
            .Describe("Δεν υπάρχει καταχωρισμένο πακέτο με αυτό το αναγνωριστικό.", "No pack with this id is registered."),
        ErrorDefinition.For(ModuleCode.MKT, "PACK-VERSION-UNKNOWN", 422, "Άγνωστη έκδοση πακέτου", "Unknown pack version")
            .Describe("Η έκδοση δεν υπάρχει στο μητρώο εκδόσεων.", "The version is not in the pack-version registry."),
        ErrorDefinition.For(ModuleCode.MKT, "PACK-LIFECYCLE", 409, "Μη επιτρεπτό βήμα κύκλου ζωής", "The pack version is not in the state this step needs")
            .Describe("Σειρά: Built ή Signed, Certified, Published, Deprecated.", "Order: Built or Signed, Certified, Published, Deprecated."),
        ErrorDefinition.For(ModuleCode.MKT, "PACK-NOT-SETTLED", 422, "Το πακέτο έχει μη οριστικοποιημένες τιμές", "The pack holds values that are not Settled")
            .Describe("Η παραγωγή απαιτεί τιμές Settled ή NotRegulatory.", "Production requires values that are Settled or NotRegulatory."),
        ErrorDefinition.For(ModuleCode.MKT, "PACK-SYNTHETIC", 422, "Συνθετικό πακέτο", "The pack is synthetic")
            .Describe("Το συνθετικό πακέτο δεν πάει ποτέ στην παραγωγή.", "A synthetic pack never goes to Production."),
        ErrorDefinition.For(ModuleCode.MKT, "PACK-IN-USE", 409, "Η έκδοση χρησιμοποιείται", "The pack version is in use")
            .Describe("Υπάρχει ενεργή ή εκκρεμής ενεργοποίηση της έκδοσης.", "A live or pending activation of the version exists."),
        ErrorDefinition.For(ModuleCode.MKT, "NOT-AVAILABLE", 501, "Η λειτουργία δεν είναι ακόμη διαθέσιμη", "The operation is not available yet")
            .Describe("Η λειτουργία ανήκει σε επόμενο πακέτο εργασιών.", "The operation belongs to a later work package."),
    ];
}
