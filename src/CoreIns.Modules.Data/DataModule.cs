using CoreIns.Modules.Data.Commands;
using CoreIns.Modules.Data.Contracts.Api;
using CoreIns.Modules.Data.Contracts;
using CoreIns.Modules.Data.Domain;
using CoreIns.Modules.Data.Persistence;
using CoreIns.Modules.Data.Services;
using CoreIns.Modules.Data.Services.Actuarial;
using CoreIns.Modules.Data.Services.Coverage;
using CoreIns.Modules.Data.Services.Lineage;
using CoreIns.Modules.Data.Services.Marts;
using CoreIns.Platform;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Events;
using CoreIns.Platform.Persistence;
using CoreIns.SharedKernel.Identifiers;
using FluentValidation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Modules.Data;

/// <summary>
/// Composition entry point of the Data module (PRD-15 Data and analytics).
/// The Host calls <see cref="AddDataModule"/>; the module registers its own services here.
/// SL6-DAT-CORE builds only subject export / erasure (crypto-shred) / restriction, the bias test that suspends a model,
/// and the minimal model registry. No lakehouse, marts, accumulation or analytics.
/// </summary>
public static class DataModule
{
    /// <summary>PostgreSQL schema owned by this module. No other module reads it.</summary>
    public const string Schema = "dat";

    /// <summary>Raw (bronze) reporting layer, loaded from outbox events and control-total feeds.</summary>
    public const string ReportingRawSchema = "rpt_raw";

    /// <summary>Conformed (silver) reporting layer.</summary>
    public const string ReportingConformedSchema = "rpt_conformed";

    /// <summary>Report marts (gold) used by dashboards and regulatory outputs.</summary>
    public const string ReportingMartSchema = "rpt_mart";

    /// <summary>All PostgreSQL schemas owned by this module, created by the migrate job.</summary>
    public static IReadOnlyList<string> Schemas { get; } = [Schema, ReportingRawSchema, ReportingConformedSchema, ReportingMartSchema];

    /// <summary>The module database for the migrate job: SELECT, INSERT, UPDATE for the app role (no DELETE).</summary>
    public static IReadOnlyList<ModuleDatabaseDefinition> Databases { get; } =
        [ModuleDbContextRegistration.Define<DataDbContext>(ModuleCode.DAT, Schema)];

    /// <summary>Registers the module's services.</summary>
    public static IServiceCollection AddDataModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddModuleDbContext<DataDbContext>(Schema);
        services.AddScoped<ModelReader>();
        services.AddScoped<SubjectFactStore>();
        services.AddScoped<SubjectKeyProtector>();

        services.AddScoped<IValidator<ExportSubject>, ExportSubjectValidator>();
        services.AddScoped<IValidator<ExecuteErasure>, ExecuteErasureValidator>();
        services.AddScoped<IValidator<ApplyRestriction>, ApplyRestrictionValidator>();
        services.AddScoped<IValidator<RegisterModel>, RegisterModelValidator>();
        services.AddScoped<IValidator<RunBiasTest>, RunBiasTestValidator>();
        services.AddScoped<IValidator<SubmitModelValidation>, SubmitModelValidationValidator>();
        services.AddScoped<IValidator<RecordModelValidation>, RecordModelValidationValidator>();
        services.AddScoped<IValidator<ApproveModel>, ApproveModelValidator>();
        services.AddScoped<IValidator<RetireModel>, RetireModelValidator>();
        services.AddScoped<IValidator<RecordModelMetrics>, RecordModelMetricsValidator>();

        services.AddCommand<ExportSubject, SubjectExportResponse, ExportSubjectHandler>(CommandDescriptor.For("dat.Subject.export") with { SupportsDryRun = true });
        services.AddCommand<ExecuteErasure, ErasureExecuteResponse, ExecuteErasureHandler>(CommandDescriptor.For("dat.Erasure.execute") with { SupportsDryRun = true });
        services.AddCommand<ApplyRestriction, RestrictionApplyResponse, ApplyRestrictionHandler>(CommandDescriptor.For("dat.Restriction.apply") with { SupportsDryRun = true });
        services.AddCommand<RegisterModel, ModelRegisterResponse, RegisterModelHandler>(CommandDescriptor.For("dat.Model.register") with { SupportsDryRun = true });
        services.AddCommand<RunBiasTest, BiasTestRunResponse, RunBiasTestHandler>(CommandDescriptor.For("dat.BiasTest.run") with { SupportsDryRun = true });
        services.AddCommand<SubmitModelValidation, ModelSubmitValidationResponse, SubmitModelValidationHandler>(CommandDescriptor.For("dat.Model.submitValidation") with { SupportsDryRun = true });
        services.AddCommand<RecordModelValidation, ModelRecordValidationResponse, RecordModelValidationHandler>(CommandDescriptor.For("dat.Model.recordValidation") with { SupportsDryRun = true });
        services.AddCommand<ApproveModel, ModelApproveResponse, ApproveModelHandler>(CommandDescriptor.For("dat.Model.approve") with { SupportsDryRun = true });
        services.AddCommand<RetireModel, ModelRetireResponse, RetireModelHandler>(CommandDescriptor.For("dat.Model.retire") with { SupportsDryRun = true });
        services.AddCommand<RecordModelMetrics, MonitorMetricsResponse, RecordModelMetricsHandler>(CommandDescriptor.For("dat.Monitor.metrics") with { SupportsDryRun = true });

        // BO-DAT-01: data-contract registry and raw-layer ingestion (rpt_raw.event_ledger / quarantine).
        services.AddScoped<ConformedProjector>();
        services.AddScoped<EventIngestion>();
        services.AddScoped<AnalyticsReader>();
        services.AddScoped<AccumulationReader>();
        services.AddScoped<IMartDefinition, PortfolioPremiumMart>();
        services.AddScoped<IMartDefinition, ClaimsExperienceMart>();
        services.AddScoped<IMartDefinition, RiCessionSummaryMart>();
        services.AddScoped<MartEngine>();
        services.AddScoped<MartGovernance>();
        services.AddScoped<LineageTracer>();
        services.AddScoped<PurposeGrants>();
        services.AddScoped<ConformedSubjectData>();
        services.AddCommand<RequestPurposeGrant, PurposeGrantRequestResponse, RequestPurposeGrantHandler>(CommandDescriptor.For("dat.PurposeGrant.request"));
        services.AddCommand<DecidePurposeGrant, PurposeGrantDecideResponse, DecidePurposeGrantHandler>(CommandDescriptor.For("dat.PurposeGrant.decide"));
        services.AddCommand<RevokePurposeGrant, PurposeGrantRevokeResponse, RevokePurposeGrantHandler>(CommandDescriptor.For("dat.PurposeGrant.revoke"));
        services.AddScoped<CoverageReader>();
        services.AddOptions<CoverageSweepOptions>().Bind(configuration.GetSection(CoverageSweepOptions.Section));
        services.AddSingleton<CoverageSweepRunner>();
        if (string.Equals(configuration["APP_ROLE"], "worker", StringComparison.OrdinalIgnoreCase))
        {
            services.AddHostedService<CoverageSweeper>();
        }

        services.AddCommand<AdjustMart, MartAdjustResponse, AdjustMartHandler>(CommandDescriptor.For("dat.Mart.adjust") with { SupportsDryRun = true });
        services.AddCommandAuditor<AdjustMart, MartAdjustResponse, AdjustMartAuditor>();
        services.AddCommand<SignOffMart, MartSignOffResponse, SignOffMartHandler>(CommandDescriptor.For("dat.Mart.signOff") with { SupportsDryRun = true });
        services.AddCommandAuditor<SignOffMart, MartSignOffResponse, SignOffMartAuditor>();
        services.AddCommand<ExportMart, MartExportResponse, ExportMartHandler>(CommandDescriptor.For("dat.Mart.export") with { SupportsDryRun = true });
        services.AddCommandAuditor<ExportMart, MartExportResponse, ExportMartAuditor>();
        services.AddCommand<RunMart, MartRunResponse, RunMartHandler>(CommandDescriptor.For("dat.Mart.run") with { SupportsDryRun = true });
        services.AddScoped<DataContractReader>();
        services.AddCommand<RegisterDataContract, DataContractRegisterResponse, RegisterDataContractHandler>(CommandDescriptor.For("dat.DataContract.register") with { SupportsDryRun = true });
        services.AddCommand<ReplayIngestion, IngestionReplayResponse, ReplayIngestionHandler>(CommandDescriptor.For("dat.Ingestion.replay") with { SupportsDryRun = true });
        services.AddCommand<ReleaseQuarantine, QuarantineReleaseResponse, ReleaseQuarantineHandler>(CommandDescriptor.For("dat.Quarantine.release") with { SupportsDryRun = true });
        foreach (var (producer, eventType) in EventIngestion.ReportRelevant)
        {
            services.AddEventHandler<System.Text.Json.Nodes.JsonObject, IngestEventsHandler>(
                new EventDescriptor(producer, EventTypeName.Parse(eventType), "1.0", [], DataClassification.P0),
                $"DAT.Ingest.{producer}.{eventType}", ModuleCode.DAT);
        }

        services.AddScoped<ActuarialWorkflow>();
        services.AddScoped<ScrResults>();
        services.AddCommand<CreateActuarialInputSet, ActuarialInputSetResponse, CreateActuarialInputSetHandler>(CommandDescriptor.For("dat.Actuarial.inputSet"));
        services.AddCommand<RunActuarial, ActuarialRunResponse, RunActuarialHandler>(CommandDescriptor.For("dat.Actuarial.run") with { SupportsDryRun = true });
        services.AddCommand<SubmitActuarialResultSet, ActuarialResultSetSubmitResponse, SubmitActuarialResultSetHandler>(CommandDescriptor.For("dat.ActuarialResultSet.submit"));
        services.AddCommand<SupersedeActuarialRun, ActuarialSupersedeResponse, SupersedeActuarialRunHandler>(CommandDescriptor.For("dat.Actuarial.supersede"));
        services.AddCommand<SubmitScrResults, ScrResultsSubmitResponse, SubmitScrResultsHandler>(CommandDescriptor.For("dat.ScrResults.submit") with { SupportsDryRun = true });
        services.AddCommand<AcceptScrResults, ScrResultsAcceptResponse, AcceptScrResultsHandler>(CommandDescriptor.For("dat.ScrResults.accept") with { SupportsDryRun = true });

        services.AddScoped<DataInProcessServices>();
        services.AddScoped<IDataSubjectService>(sp => sp.GetRequiredService<DataInProcessServices>());
        services.AddScoped<IDataErasureService>(sp => sp.GetRequiredService<DataInProcessServices>());
        services.AddScoped<IDataRestrictionService>(sp => sp.GetRequiredService<DataInProcessServices>());
        services.AddScoped<IDataBiasTestService>(sp => sp.GetRequiredService<DataInProcessServices>());
        services.AddScoped<IDataModelService>(sp => sp.GetRequiredService<DataInProcessServices>());
        services.AddScoped<IDataMonitorService>(sp => sp.GetRequiredService<DataInProcessServices>());

        services.AddErrorDefinitions(Errors);
        return services;
    }

    /// <summary>Status and bilingual text of the DAT-ERR codes DAT-CORE raises (RFC 9457, D-API-15).</summary>
    internal static ErrorDefinition[] Errors { get; } =
    [
        ErrorDefinition.For(ModuleCode.DAT, "NOT-FOUND", 404, "Δεν βρέθηκε", "Not found")
            .Describe("Η εγγραφή δεν υπάρχει.", "The record does not exist."),
        ErrorDefinition.For(ModuleCode.DAT, "060", 422, "Το υποκείμενο βρίσκεται υπό περιορισμό", "The subject is under restriction")
            .Describe("Η διαγραφή απορρίπτεται όσο ισχύει ο περιορισμός.", "Erasure is refused while the restriction stands."),
        ErrorDefinition.For(ModuleCode.DAT, "001", 422, "Αλλαγή που σπάει το συμβόλαιο δεδομένων", "Breaking data-contract change")
            .Describe("Η αλλαγή αφαιρεί ή αλλάζει πεδίο ή το καθιστά υποχρεωτικό χωρίς νέα κύρια έκδοση.", "The change removes or retypes a field, or makes one required, without a new major version."),
        ErrorDefinition.For(ModuleCode.DAT, "002", 422, "Η εμβέλεια επανάληψης είναι πολύ μεγάλη", "The replay scope is too broad")
            .Describe("Περιορίστε το χρονικό διάστημα.", "Narrow the time window."),
        ErrorDefinition.For(ModuleCode.DAT, "010", 422, "Η προβολή δεν επιτρέπεται", "View not permitted")
            .Describe("Επιλέξτε μία από τις προβολές fact_policy_term, fact_premium, fact_claim_movement.", "Choose one of fact_policy_term, fact_premium, fact_claim_movement."),
        ErrorDefinition.For(ModuleCode.DAT, "023", 422, "Ο υπογράφων ετοίμασε την εκτέλεση", "The signer prepared the run")
            .Describe("Την έγκριση πρέπει να δώσει άλλο πρόσωπο από αυτό που εκτέλεσε ή προσάρμοσε.", "A second person must sign off: not the one who ran or adjusted it."),
        ErrorDefinition.For(ModuleCode.DAT, "024", 422, "Η εκτέλεση δεν έχει εγκριθεί", "The run is not signed off")
            .Describe("Εξάγονται μόνο εγκεκριμένες εκτελέσεις· μια νεότερη προσαρμογή ακυρώνει την έγκριση.", "Only signed-off runs are exported; a later adjustment invalidates the sign-off."),
        ErrorDefinition.For(ModuleCode.DAT, "030", 422, "Απαιτείται δεύτερο πρόσωπο", "A second person is required")
            .Describe("Την επικύρωση και την έγκριση πρέπει να δώσει άλλο πρόσωπο από τον δημιουργό, τον υποβάλλοντα και τον επικυρωτή.", "Validation and approval need a person other than the developer, submitter and validator."),
        ErrorDefinition.For(ModuleCode.DAT, "031", 422, "Ελλιπής κάρτα μοντέλου", "Model card incomplete")
            .Describe("Η κάρτα πρέπει να δηλώνει σκοπό, δεδομένα εκπαίδευσης και περιορισμούς.", "The card must state the purpose, training data and limitations."),
        ErrorDefinition.For(ModuleCode.DAT, "032", 422, "Άγνωστο χαρακτηριστικό ή έκδοση", "Unknown feature or version")
            .Describe("Δεν υπάρχει καταχωρισμένο μοντέλο για αυτό το χαρακτηριστικό και την έκδοση.", "No model is registered for this feature and version."),
        ErrorDefinition.For(ModuleCode.DAT, "033", 422, "Μη επιτρεπτή μετάβαση κατάστασης", "Status does not allow this transition")
            .Describe("Η τρέχουσα κατάσταση του μοντέλου δεν επιτρέπει την ενέργεια.", "The model's current status does not allow the action."),
        ErrorDefinition.For(ModuleCode.DAT, "061", 422, "Ο σκοπός δεν επιτρέπεται για τις στήλες", "Purpose not allowed for the columns")
            .Describe("Ο σκοπός δεν επιτρέπεται για μία ή περισσότερες στήλες ή το σύνολο δεδομένων δεν υπάρχει στον κατάλογο.", "The purpose is not allowed for one or more columns, or the data set is not in the catalogue."),
        ErrorDefinition.For(ModuleCode.DAT, "062", 403, "Απαιτείται ενεργή άδεια σκοπού", "An active purpose grant is required")
            .Describe("Δεν υπάρχει ενεργή, μη ληγμένη άδεια για τον σκοπό που να καλύπτει τα δεδομένα· ζητήστε άδεια και εγκρίνεται από δεύτερο πρόσωπο.", "No active, unexpired grant for this purpose covers the data; request a grant and have a second person approve it."),
        ErrorDefinition.For(ModuleCode.DAT, "063", 422, "Απαιτείται δεύτερο πρόσωπο για την άδεια", "A second person must decide the grant")
            .Describe("Την άδεια δεν μπορεί να την εγκρίνει ο αιτών ή ο δικαιούχος.", "The requester and the grantee cannot decide the grant."),
        ErrorDefinition.For(ModuleCode.DAT, "LAYOUT-UNVERIFIED", 422, "Μη επαληθευμένη ρυθμιστική διάταξη", "Regulatory layout unverified")
            .Describe("Η ρυθμιστική διάταξη δεν έχει επαληθευτεί και δεν εγκρίνεται ούτε εξάγεται στην παραγωγή.", "The regulatory layout is Unverified and is not signed off or exported in Production."),
        ErrorDefinition.For(ModuleCode.DAT, "025", 422, "Λείπει στοιχείο SCR", "SCR data point missing")
            .Describe("Το σύνολο αποτελεσμάτων είναι ελλιπές ή έχει μη έγκυρη τιμή και δεν γίνεται αποδεκτό.", "The result set is incomplete or has an invalid value and cannot be accepted."),
        ErrorDefinition.For(ModuleCode.DAT, "026", 422, "Ο αποδέκτης ετοίμασε το σύνολο", "The acceptor prepared the result set")
            .Describe("Την αποδοχή πρέπει να δώσει άλλο πρόσωπο από τον υποβάλλοντα.", "A second person must accept: not the preparer."),
        ErrorDefinition.For(ModuleCode.DAT, "050", 422, "Τα δεδομένα εισόδου δεν συμφωνούν", "Inputs unreconciled")
            .Describe("Τα αρχεία εξαγωγής δεν συμφωνούν με τα control totals της Χρηματοοικονομικής ή το καθολικό άλλαξε.", "The extract files do not reconcile with FIN's control totals, or the ledger changed since the extract."),
        ErrorDefinition.For(ModuleCode.DAT, "051", 422, "Το μοντέλο δεν είναι εγκεκριμένο", "Model not approved")
            .Describe("Το αναλογιστικό μοντέλο πρέπει να είναι ενεργό στο μητρώο μοντέλων.", "The actuarial model must be ACTIVE in the model registry."),
        ErrorDefinition.For(ModuleCode.DAT, "STALE", 409, "Η εγγραφή άλλαξε στο μεταξύ", "The record changed meanwhile")
            .Describe("Η κατάσταση δεν επιτρέπει την ενέργεια ή άλλαξε πριν ολοκληρωθεί· ανανεώστε και δοκιμάστε ξανά.", "The state does not allow the action or changed first; refresh and retry."),
        ErrorDefinition.For(ModuleCode.DAT, "IDEMPOTENCY-MISMATCH", 409, "Το αναγνωριστικό αιτήματος χρησιμοποιήθηκε ήδη", "The request id was already used")
            .Describe("Το αναγνωριστικό αιτήματος αφορά άλλο υποκείμενο.", "The request id belongs to another subject."),
    ];
}
