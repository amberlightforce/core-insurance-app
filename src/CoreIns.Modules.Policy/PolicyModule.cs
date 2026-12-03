using CoreIns.Platform.Search;
using CoreIns.Modules.Policy.Api;
using CoreIns.Modules.Policy.Commands;
using CoreIns.Modules.Policy.Commands.Cancellation;
using CoreIns.Modules.Policy.Commands.Reinstatement;
using CoreIns.Modules.Policy.Commands.PolicyMove;
using CoreIns.Modules.Policy.Commands.Suspension;
using CoreIns.Modules.Policy.Commands.Cancellation.NonPayment;
using CoreIns.Modules.Policy.Commands.Withdrawal;
using CoreIns.Modules.Policy.Commands.Renewal;
using CoreIns.Modules.Policy.Commands.Change;
using CoreIns.Modules.Policy.Commands.Quotes;
using CoreIns.Modules.Policy.Commands.Change.Oos;
using CoreIns.Modules.Migration.Contracts.Spi;
using CoreIns.Modules.Policy.Contracts;
using CoreIns.Modules.Policy.Contracts.Api;
using CoreIns.Modules.Policy.Domain;
using CoreIns.Modules.Policy.Domain.Servicing;
using CoreIns.Modules.Policy.Events;
using CoreIns.Modules.Policy.Persistence;
using CoreIns.Modules.Policy.Queries;
using CoreIns.Modules.Policy.Services;
using CoreIns.Modules.Underwriting.Contracts.Events;
using CoreIns.Platform;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Events;
using CoreIns.Platform.Persistence;
using CoreIns.SharedKernel.Identifiers;
using FluentValidation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CoreIns.Modules.Policy;

/// <summary>
/// Composition entry point of the Policy module (PRD-05 Policy administration). The Host calls <see cref="AddPolicyModule"/>;
/// the migrate job applies <see cref="Databases"/>. SL-POL builds the quote → bind → policy slice: submission, draft risk
/// data, quote (RAT + UW), bind (policy, term, issuance transaction, segment, charge deltas) and the as-of reads.
/// PFC, RAT, UW, MKT rounding and PTY are called only through their generated in-process contracts (D-ARC-16).
/// </summary>
public static class PolicyModule
{
    /// <summary>PostgreSQL schema owned by this module. No other module reads it.</summary>
    public const string Schema = "pol";

    /// <summary>All PostgreSQL schemas owned by this module, created by the migrate job.</summary>
    public static IReadOnlyList<string> Schemas { get; } = [Schema];

    /// <summary>
    /// The module database for the migrate job. Least privilege per table: working rows (job, quote version) and the
    /// policy rows that are end-dated (term, segment: only their record period closes, enforced by trigger) get SELECT, INSERT,
    /// UPDATE; the policy row, the append-only transaction log and charge deltas get SELECT, INSERT only (REQ-POL-075); the account move history is append-only too (BO-POL-15). Nothing gets DELETE.
    /// </summary>
    public static IReadOnlyList<ModuleDatabaseDefinition> Databases { get; } =
    [
        new(
            ModuleCode.POL,
            Schema,
            connectionString => ModuleDbContextRegistration.CreateForMigration<PolicyDbContext>(connectionString, Schema),
            appRole =>
            [
                $"REVOKE ALL ON ALL TABLES IN SCHEMA {Schema} FROM {appRole}",
                $"GRANT SELECT, INSERT, UPDATE ON {Schema}.job, {Schema}.quote_version, {Schema}.policy_term, {Schema}.segment, {Schema}.pack_rollback_exception, {Schema}.dsar_restriction, {Schema}.nonpay_cancellation, {Schema}.scheduled_cancellation, {Schema}.psr_exception, {Schema}.non_renewal, {Schema}.renewal_run, {Schema}.renewal_run_item, {Schema}.job_lease, {Schema}.job_conflict TO {appRole}",
                $"GRANT SELECT, INSERT ON {Schema}.policy, {Schema}.policy_transaction, {Schema}.charge_line, {Schema}.oos_correction, {Schema}.withdrawal, {Schema}.migration_import, {Schema}.policy_account_move TO {appRole}",
                // The policy row is frozen (trigger); the one thing a command changes is the record-time watermark (D-SL3-03).
                $"GRANT UPDATE (last_recorded_at, record_version) ON {Schema}.policy TO {appRole}",
                $"GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA {Schema} TO {appRole}",
            ]),
    ];

    /// <summary>Registers the module's services: DbContext, commands, queries, in-process contracts, event handlers, error definitions.</summary>
    public static IServiceCollection AddPolicyModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<PolicyOptions>().Bind(configuration.GetSection(PolicyOptions.Section)).ValidateDataAnnotations().ValidateOnStart();
        services.AddModuleDbContext<PolicyDbContext>(Schema);

        services.AddScoped(typeof(Dependency<>));
        services.AddScoped<PartyDisplayName>();
        services.AddScoped<PsrWorkTasks>();
        services.AddScoped<RiskTrees>();
        services.AddScoped<RatingInput>();
        services.AddScoped<JobReader>();
        services.AddScoped<PolicyReader>();
        services.AddScoped<PolicySnapshots>();
        services.AddScoped<PolicySearch>();
        services.AddGlobalSearchSource<PolicyGlobalSearchSource>(); // BO-WRK-14
        services.AddGlobalSearchSource<QuoteGlobalSearchSource>();
        services.AddScoped<PolicyReads>();
        services.AddScoped<IPolicyInForceQuery, PolicyInForceQuery>();
        services.AddScoped<IPolicyCoverReader, PolicyCoverReader>(); // BO-DOC-08
        services.AddScoped<IPolicyProductVersionQuery, PolicyProductVersionQuery>(); // BO-PFC-08

        services.AddScoped<IValidator<CreateSubmission>, CreateSubmissionValidator>();
        services.AddCommandAuditor<CreateSubmission, SubmissionCreateResponse, CreateSubmissionAuditor>();
        services.AddCommand<CreateSubmission, SubmissionCreateResponse, CreateSubmissionHandler>(
            CommandDescriptor.For("pol.Submission.create") with { SupportsDryRun = true });

        services.AddScoped<IValidator<UpdateDraft>, UpdateDraftValidator>();
        services.AddCommandAuditor<UpdateDraft, JobUpdateDraftResponse, UpdateDraftAuditor>();
        services.AddCommand<UpdateDraft, JobUpdateDraftResponse, UpdateDraftHandler>(CommandDescriptor.For("pol.Job.updateDraft") with { SupportsDryRun = true });

        services.AddScoped<IValidator<QuoteJob>, QuoteJobValidator>();
        services.AddCommandAuditor<QuoteJob, JobQuoteResponse, QuoteJobAuditor>();
        services.AddCommand<QuoteJob, JobQuoteResponse, QuoteJobHandler>(CommandDescriptor.For("pol.Job.quote") with { SupportsDryRun = true });

        services.AddScoped<IValidator<BindJob>, BindJobValidator>();
        services.AddCommandAuditor<BindJob, JobBindResponse, BindJobAuditor>();
        services.AddCommand<BindJob, JobBindResponse, BindJobHandler>(CommandDescriptor.For("pol.Job.bind") with { SupportsDryRun = true });

        // SL3-POL-CHANGE: in-sequence mid-term change (quote and bind of a change job are routed from pol.Job.quote / pol.Job.bind).
        services.AddOptions<ChangeOptions>().Bind(configuration.GetSection(ChangeOptions.Section));
        services.TryAddSingleton<IProration, UnavailableProration>();
        // The production tax port: RAT servicing tax (MKT treatment), bound per term like the proration (SL3-E2E integration fix).
        services.AddScoped<RatingServicingTaxAdapter>();
        services.Replace(ServiceDescriptor.Scoped<IServicingTax>(sp => sp.GetRequiredService<RatingServicingTaxAdapter>()));
        services.AddScoped<ChangeHistory>();
        services.AddScoped<ChangeEngineFactory>();
        services.AddScoped<ChangeContextLoader>();
        services.AddScoped<ChangePricer>();
        // SL6-POL-OOS: out-of-sequence reverse-and-reapply. the finance-period port reads FIN's period service (FIN-OOS-GUARD).
        services.AddScoped<OosPlanner>();
        services.AddScoped<OosApplier>();
        services.AddScoped<IOosFinancePeriods, FinancePeriodsAdapter>();
        services.AddScoped<ChangeQuoteService>();
        services.AddScoped<ChangeBindService>();
        services.AddScoped<ChangePreviewService>();
        services.AddScoped<IValidator<CreatePolicyChange>, CreatePolicyChangeValidator>();
        services.AddCommandAuditor<CreatePolicyChange, PolicyChangeCreateResponse, CreatePolicyChangeAuditor>();
        services.AddCommand<CreatePolicyChange, PolicyChangeCreateResponse, CreatePolicyChangeHandler>(
            CommandDescriptor.For("pol.PolicyChange.create") with { SupportsDryRun = true });
        services.AddScoped<IValidator<WithdrawJob>, WithdrawJobValidator>();
        services.AddCommandAuditor<WithdrawJob, JobWithdrawResponse, WithdrawJobAuditor>();
        services.AddCommand<WithdrawJob, JobWithdrawResponse, WithdrawJobHandler>(CommandDescriptor.For("pol.Job.withdraw"));
        // BO-POL-03: quote job lifecycle.
        services.AddScoped<JobList>();
        services.AddScoped<IValidator<NewVersion>, NewVersionValidator>();
        services.AddCommandAuditor<NewVersion, JobNewVersionResponse, NewVersionAuditor>();
        services.AddCommand<NewVersion, JobNewVersionResponse, NewVersionHandler>(CommandDescriptor.For("pol.Job.newVersion"));
        services.AddScoped<IValidator<CopyVersion>, CopyVersionValidator>();
        services.AddCommandAuditor<CopyVersion, JobCopyVersionResponse, CopyVersionAuditor>();
        services.AddCommand<CopyVersion, JobCopyVersionResponse, CopyVersionHandler>(CommandDescriptor.For("pol.Job.copyVersion"));
        services.AddScoped<IValidator<Requote>, RequoteValidator>();
        services.AddCommandAuditor<Requote, JobRequoteResponse, RequoteAuditor>();
        services.AddCommand<Requote, JobRequoteResponse, RequoteHandler>(CommandDescriptor.For("pol.Job.requote") with { SupportsDryRun = true });
        services.AddScoped<IValidator<NotTaken>, NotTakenValidator>();
        services.AddCommandAuditor<NotTaken, JobNotTakenResponse, NotTakenAuditor>();
        services.AddCommand<NotTaken, JobNotTakenResponse, NotTakenHandler>(CommandDescriptor.For("pol.Job.notTaken"));
        // BO-POL-04: compare, rebase, conflict resolution and the edit lease.
        services.AddScoped<VersionComparer>();
        services.AddScoped<JobLeases>();
        services.AddScoped<IValidator<Rebase>, RebaseValidator>();
        services.AddCommandAuditor<Rebase, JobRebaseResponse, RebaseAuditor>();
        services.AddCommand<Rebase, JobRebaseResponse, RebaseHandler>(CommandDescriptor.For("pol.Job.rebase") with { SupportsDryRun = true });
        services.AddScoped<IValidator<ResolveConflicts>, ResolveConflictsValidator>();
        services.AddCommandAuditor<ResolveConflicts, JobResolveConflictsResponse, ResolveConflictsAuditor>();
        services.AddCommand<ResolveConflicts, JobResolveConflictsResponse, ResolveConflictsHandler>(CommandDescriptor.For("pol.Job.resolveConflicts"));
        services.AddScoped<IValidator<LeaseJob>, LeaseJobValidator>();
        services.AddCommandAuditor<LeaseJob, JobLeaseResponse, LeaseJobAuditor>();
        services.AddCommand<LeaseJob, JobLeaseResponse, LeaseJobHandler>(CommandDescriptor.For("pol.Job.lease"));
        services.AddScoped<IValidator<ReleaseLease>, ReleaseLeaseValidator>();
        services.AddCommandAuditor<ReleaseLease, JobReleaseLeaseResponse, ReleaseLeaseAuditor>();
        services.AddCommand<ReleaseLease, JobReleaseLeaseResponse, ReleaseLeaseHandler>(CommandDescriptor.For("pol.Job.releaseLease"));
        services.AddErrorDefinitions(ChangeErrors.Definitions);

        // In-process contracts other modules call (D-ARC-16).
        services.AddScoped<IMigrationImporter, MigrationImport.PolicyMigrationImporter>();
        services.AddScoped<CoreIns.Modules.Migration.Contracts.Spi.IMigrationConformanceSamples>(sp => CoreIns.Modules.Migration.Contracts.Spi.EmbeddedConformanceSamples.Load(typeof(PolicyModule).Assembly, sp.GetRequiredService<CoreIns.Platform.Time.IClock>().Now.ToDateTimeOffset()));
        services.AddScoped<IMigrationReverser, MigrationImport.PolicyMigrationReverser>();
        services.AddScoped<IPolicySubmissionService, PolicySubmissionService>();
        services.AddScoped<IPolicyJobService, PolicyJobService>();
        services.AddScoped<IPolicyPolicyService, PolicyPolicyService>();
        services.AddScoped<IPolicyTermService, PolicyTermService>();
        services.AddScoped<IPolicySnapshotService, PolicySnapshotService>();

        // BO-POL-08: suspension and reactivation of a term's cover.
        services.AddSuspensionCommands();

        // BO-POL-11: earned premium and charge reconciliation (read-only queries).
        services.AddScoped<CoreIns.Modules.Policy.Commands.Earning.ComputeEarning>();
        services.AddScoped<CoreIns.Modules.Policy.Commands.Earning.ReconcileCharges>();
        services.AddScoped<IPolicyEarningService, PolicyEarningService>();
        services.AddScoped<IPolicyChargesService, PolicyChargesService>();
        services.AddPolicyMoveCommands();

        // BO-POL-07: reinstatement and rewrite of a cancelled term.
        services.AddLifecycleCommands();

        // BO-POL-06: scheduled cancellation, rescind and the sweep that runs due ones.
        services.AddScheduledCancellation(configuration);

        // SL3-POL-RENEW: manual renewal (create, offer, accept).
        services.AddRenewalCommands(configuration);

        // UW decides declines; POL marks the job (REQ-POL-156).
        services.AddEventHandler<DeclineIssuedV1, DeclineIssuedHandler>(EventDescriptor.From(DeclineIssuedV1.Descriptor), DeclineIssuedHandler.Name, ModuleCode.POL);

        // SL3-POL-CANCEL: policyholder cancellation now / flat (pol.Cancellation.create; dry run = the refund preview).
        services.AddScoped<ICancellationRefundMethods, IllustrativeRefundMethods>();
        // The production IProration is RAT's shared proration behind POL's port (never ReferenceProration, which is test-only, PITFALLS 43).
        // Replace, so exactly one registration survives next to POL-CHANGE's default.
        services.AddScoped<RatingProrationAdapter>();
        services.Replace(ServiceDescriptor.Scoped<IProration>(sp => sp.GetRequiredService<RatingProrationAdapter>()));
        services.AddScoped<IValidator<CancelPolicy>, CancelPolicyValidator>();
        services.AddCommandAuditor<CancelPolicy, CancellationCreateResponse, CancelPolicyAuditor>();
        services.AddCommand<CancelPolicy, CancellationCreateResponse, CancelPolicyHandler>(CommandDescriptor.For("pol.Cancellation.create") with { SupportsDryRun = true });

        // SL6-POL-WITHDRAW: statutory withdrawal / objection voids the term ab initio (pol.Withdrawal.submit). The cancellation handler is
        // resolved directly: the withdrawal command's own pipeline provides the transaction, dry run and idempotency.
        services.AddScoped<CancelPolicyHandler>();
        services.AddScoped<IValidator<SubmitWithdrawal>, SubmitWithdrawalValidator>();
        services.AddCommandAuditor<SubmitWithdrawal, WithdrawalSubmitResponse, SubmitWithdrawalAuditor>();
        services.AddCommand<SubmitWithdrawal, WithdrawalSubmitResponse, SubmitWithdrawalHandler>(CommandDescriptor.For("pol.Withdrawal.submit") with { SupportsDryRun = true });
        services.AddScoped<IPolicyWithdrawalService, PolicyWithdrawalService>();
        // BO-CHN-03: portal self-service change and renewal decision, in-process (the caller checks the permission matrix and ownership).
        services.AddScoped<IPolicyPolicyChangeService, PolicyPolicyChangeService>();
        services.AddScoped<IPolicyRenewalService, PolicyRenewalService>();

        // SL6-POL-NONPAY: CancellationForNonPaymentRequested / DelinquencyResolved consumers, the PSR queue (pol.Psr.*) and the scheduled-cancellation sweep.
        services.AddNonPaymentCancellation(configuration);

        // SL5-POL-ROLLBACK: PackRolledBack consumer, exception queue and review (REQ-POL-354 subset, D-SL5-10).
        services.AddPackRollback();

        services.AddSingleton<CoreIns.SharedKernel.Dsar.IDsarParticipant, CoreIns.Modules.Policy.Services.Dsar.PolicyDsarParticipant>();

        // BO-POL-12: migration import/reverse REST and subject-rights REST over the existing importer, reverser and DSAR participant.
        services.AddScoped<Commands.Import.PolicyImportRunner>();
        services.AddCommand<Commands.Import.ImportPolicy, CoreIns.Modules.Policy.Contracts.Api.ImportPolicyResponse, Commands.Import.ImportPolicyHandler>(CommandDescriptor.For("pol.Import.policy") with { SupportsDryRun = true });
        services.AddCommand<Commands.Import.ImportTerm, CoreIns.Modules.Policy.Contracts.Api.ImportTermResponse, Commands.Import.ImportTermHandler>(CommandDescriptor.For("pol.Import.term") with { SupportsDryRun = true });
        services.AddCommand<Commands.Import.ImportReverse, CoreIns.Modules.Policy.Contracts.Api.ImportReverseResponse, Commands.Import.ImportReverseHandler>(CommandDescriptor.For("pol.Import.reverse") with { SupportsDryRun = true });
        services.AddCommand<Commands.Import.ImportConvertCurrency, CoreIns.Modules.Policy.Contracts.Api.ImportConvertCurrencyResponse, Commands.Import.ImportConvertCurrencyHandler>(CommandDescriptor.For("pol.Import.convertCurrency") with { SupportsDryRun = true });
        services.AddCommand<Commands.Dsar.ExportDsar, CoreIns.Modules.Policy.Contracts.Api.DsarExportResponse, Commands.Dsar.ExportDsarHandler>(CommandDescriptor.For("pol.Dsar.export"));
        services.AddCommand<Commands.Dsar.RestrictDsar, CoreIns.Modules.Policy.Contracts.Api.DsarRestrictResponse, Commands.Dsar.RestrictDsarHandler>(CommandDescriptor.For("pol.Dsar.restrict"));
        services.AddErrorDefinitions(Errors);
        return services;
    }

    /// <summary>Status, bilingual title and description of every POL-ERR code the module raises (RFC 9457, D-API-15).</summary>
    internal static ErrorDefinition[] Errors { get; } =
    [
        ErrorDefinition.For(ModuleCode.POL, "VALIDATION", 422, "Τα στοιχεία δεν είναι έγκυρα", "The data is not valid")
            .Describe("Ένα ή περισσότερα πεδία δεν πέρασαν τον έλεγχο· το errors[] αναφέρει το πεδίο και τον λόγο.", "One or more fields failed validation; errors[] names each field and the reason."),
        ErrorDefinition.For(ModuleCode.POL, "RETROACTIVE-MTPL", 422, "Η ασφάλιση αστικής ευθύνης δεν αρχίζει αναδρομικά", "Motor liability cover cannot start retroactively")
            .Describe("Νέα ασφάλιση αρχίζει τώρα ή αργότερα, χωρίς εξαίρεση.", "New business starts now or later, without override."),
        ErrorDefinition.For(ModuleCode.POL, "SEGMENT-INVARIANT", 409, "Η χρονική συνέπεια του συμβολαίου παραβιάζεται", "The policy timeline would be inconsistent")
            .Describe("Η εγγραφή θα επικαλυπτόταν με υπάρχουσα περίοδο ισχύος.", "The record would overlap an existing period of cover."),
        ErrorDefinition.For(ModuleCode.POL, "NOT-FOUND", 404, "Δεν βρέθηκε", "Not found")
            .Describe("Η εγγραφή δεν υπάρχει στη νομική σας οντότητα.", "The record does not exist in your legal entity."),
        ErrorDefinition.For(ModuleCode.POL, "STALE", 409, "Η εργασία άλλαξε στο μεταξύ", "The job changed meanwhile")
            .Describe("Κάποιος άλλος άλλαξε την εργασία. Φορτώστε τη νεότερη έκδοση και επαναλάβετε.", "Someone else changed the job. Load the newer version and try again."),
        ErrorDefinition.For(ModuleCode.POL, "ILLEGAL-TRANSITION", 409, "Η ενέργεια δεν επιτρέπεται σε αυτή την κατάσταση", "The action is not allowed in this state")
            .Describe("Η κατάσταση της εργασίας δεν επιτρέπει αυτή την ενέργεια.", "The job's state does not allow this action."),
        ErrorDefinition.For(ModuleCode.POL, "RIGHT-EXPIRED", 422, "Το δικαίωμα υπαναχώρησης έχει λήξει", "The right of withdrawal has expired")
            .Describe("Η δήλωση ελήφθη μετά το τέλος της προθεσμίας υπαναχώρησης ή ένστασης.", "The declaration was received after the withdrawal or objection window closed."),
        ErrorDefinition.For(ModuleCode.POL, "EFFDATE-LIMIT", 422, "Η ημερομηνία έναρξης δεν επιτρέπεται", "The effective date is not allowed")
            .Describe("Νέα ασφάλιση δεν μπορεί να αρχίζει πριν από τώρα.", "New business cannot start before now."),
        ErrorDefinition.For(ModuleCode.POL, "PRODUCT-UNAVAILABLE", 503, "Το προϊόν δεν είναι διαθέσιμο", "The product is not available", retryable: true)
            .Describe("Δεν βρέθηκε έκδοση προϊόντος για την ημερομηνία και το κανάλι.", "No product version was found for the date and channel."),
        ErrorDefinition.For(ModuleCode.POL, "PRODUCER-INVALID", 422, "Ο κωδικός διαμεσολαβητή δεν είναι έγκυρος", "The producer code is not valid")
            .Describe("Ο διαμεσολαβητής δεν μπορεί να διαθέσει αυτό το προϊόν.", "The producer cannot write this product."),
        ErrorDefinition.For(ModuleCode.POL, "RATING", 422, "Η τιμολόγηση απέτυχε", "Rating failed")
            .Describe("Η τιμολόγηση δεν επέστρεψε χρήσιμο αποτέλεσμα. Ελέγξτε τα στοιχεία κινδύνου.", "Rating did not return a usable result. Check the risk data."),
        ErrorDefinition.For(ModuleCode.POL, "QUOTE-STALE", 409, "Η προσφορά δεν ισχύει πλέον", "The quote is no longer valid")
            .Describe("Η ισχύς της προσφοράς έληξε ή υπάρχει νεότερη έκδοση. Επανατιμολογήστε.", "The quote expired or a newer version exists. Requote it."),
        ErrorDefinition.For(ModuleCode.POL, "QUICK-QUOTE-NOT-BINDABLE", 422, "Η γρήγορη προσφορά δεν δεσμεύεται", "A quick quote cannot be bound")
            .Describe("Οι τιμές γρήγορης προσφοράς είναι ενδεικτικές. Ολοκληρώστε πλήρη προσφορά.", "Quick-quote prices are indicative. Complete a full quote."),
        ErrorDefinition.For(ModuleCode.POL, "HUMAN-CONFIRMATION-REQUIRED", 422, "Απαιτείται ρητή επιβεβαίωση", "Explicit confirmation is required")
            .Describe("Ο χρήστης πρέπει να επιβεβαιώσει ρητά τη σύναψη.", "The user must confirm the bind explicitly."),
        ErrorDefinition.For(ModuleCode.POL, "GATE-FAILED", 422, "Δεν πέρασε έλεγχος σύναψης", "A bind gate failed")
            .Describe("Ένας έλεγχος πριν από τη σύναψη δεν ολοκληρώθηκε.", "A check before binding could not be completed."),
        ErrorDefinition.For(ModuleCode.POL, "DEPENDENCY-UNAVAILABLE", 503, "Μια απαραίτητη υπηρεσία δεν είναι διαθέσιμη", "A required service is not available", retryable: true)
            .Describe("Η λειτουργία χρειάζεται υπηρεσία άλλης ενότητας που δεν έχει ακόμη συνδεθεί.", "The operation needs another module's service that is not wired yet."),
        ErrorDefinition.For(ModuleCode.POL, PolicyErrorNames.OutOfSequence, 422, "Η ενέργεια προηγείται της τελευταίας δεσμευμένης συναλλαγής του όρου", "The effective time is earlier than the term's latest bound transaction")
            .Describe("Η ενέργεια ισχύει από ημερομηνία πριν από την τελευταία δεσμευμένη συναλλαγή του όρου. Επιλέξτε μεταγενέστερη ημερομηνία ή ξεκινήστε από τη νεότερη κατάσταση.", "The action takes effect before the term's latest bound transaction. Choose a later date or start again from the latest state."),
        ErrorDefinition.For(ModuleCode.POL, "OPEN-JOB", 422, "Υπάρχει ανοιχτή εργασία στο συμβόλαιο", "The policy has an open job")
            .Describe("Μια πρόταση, προσφορά ή προγραμματισμένη αλλαγή είναι ακόμη ανοιχτή· ολοκληρώστε ή αποσύρετέ την πρώτα.", "A draft, quote or scheduled change is still open; finish or withdraw it first."),
        ErrorDefinition.For(ModuleCode.POL, "LOCKED", 409, "Η πρόταση επεξεργάζεται από άλλον χρήστη", "The draft is being edited by someone else")
            .Describe("Άλλος χρήστης κρατά το δικαίωμα επεξεργασίας (lease)· περιμένετε τη λήξη ή ζητήστε την αποδέσμευση.", "Another user holds the edit lease; wait for it to expire or ask for it to be released."),
        ErrorDefinition.For(ModuleCode.POL, "NOT-PREEMPTED", 409, "Η εργασία δεν έχει προηγηθεί από άλλη συναλλαγή", "The job was not preempted")
            .Describe("Η αλλαγή βασίζεται ακόμη στην τρέχουσα κατάσταση του όρου· δεν χρειάζεται rebase.", "The change still rests on the term's current head; no rebase is needed."),
        ErrorDefinition.For(ModuleCode.POL, "CONFLICTS-OPEN", 409, "Υπάρχουν ανοιχτές συγκρούσεις", "There are open conflicts")
            .Describe("Η εργασία έχει συγκρούσεις rebase που δεν έχουν επιλυθεί· επιλύστε τες πριν τη σύναψη.", "The job has rebase conflicts that are not decided; resolve them before binding."),
        ErrorDefinition.For(ModuleCode.POL, "NOT-AVAILABLE", 501, "Η λειτουργία δεν είναι ακόμη διαθέσιμη", "The operation is not available yet")
            .Describe("Η λειτουργία ανήκει σε επόμενο πακέτο εργασιών.", "The operation belongs to a later work package."),
    ];
}
