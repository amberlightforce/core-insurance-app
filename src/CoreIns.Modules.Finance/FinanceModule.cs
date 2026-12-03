using System.Text.Json;
using CoreIns.Modules.Billing.Contracts.Events;
using CoreIns.Modules.Claims.Contracts.Events;
using CoreIns.Modules.Finance.Persistence;
using CoreIns.Modules.Finance.Posting;
using CoreIns.Modules.Finance.Queries;
using CoreIns.Modules.Policy.Contracts.Events;
using CoreIns.Modules.Reinsurance.Contracts.Events;
using CoreIns.Platform;
using CoreIns.Platform.Approvals;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Contracts.Events;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Events;
using CoreIns.Platform.Persistence;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Modules.Finance;

/// <summary>
/// Composition entry point of the Finance module (PRD-09 Finance sub-ledger). The Host calls <see cref="AddFinanceModule"/>;
/// the migrate job applies <see cref="Databases"/>. SL-FIN slice: event intake in the worker (BIL BillingEntryPosted is
/// the posting source, POL and other BIL events are context, D-SLC-12), data-driven posting rules, balanced append-only
/// journals, a minimal GR-TEST chart, and the journal and posting-rule read APIs. SL2-FIN-CLM adds the claims postings
/// (D-SL2-08): CLM ReserveChanged and PaymentIssued plus BIL's disbursement entries, claim dimensions on journal lines,
/// and journals listed by claim.
/// </summary>
public static class FinanceModule
{
    /// <summary>PostgreSQL schema owned by this module. No other module reads it.</summary>
    public const string Schema = "fin";

    /// <summary>All PostgreSQL schemas owned by this module, created by the migrate job.</summary>
    public static IReadOnlyList<string> Schemas { get; } = [Schema];

    /// <summary>
    /// The module database for the migrate job: EF Core migrations of <c>fin</c> (tables, triggers, seed), then the app
    /// role's privileges — reference data read-only, journals insert-only (REQ-FIN-070), business events updatable.
    /// </summary>
    public static IReadOnlyList<ModuleDatabaseDefinition> Databases { get; } =
    [
        new(ModuleCode.FIN, Schema, connectionString => ModuleDbContextRegistration.CreateForMigration<FinanceDbContext>(connectionString, Schema), FinanceSql.Grants),
    ];

    /// <summary>Registers the module's services: DbContext, intake handlers, posting, queries and error definitions.</summary>
    public static IServiceCollection AddFinanceModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddModuleDbContext<FinanceDbContext>(Schema);
        services.AddSingleton<CoreIns.SharedKernel.Dsar.IDsarParticipant, CoreIns.Modules.Finance.Services.Dsar.FinanceDsarParticipant>();
        services.AddScoped<ReferenceData>();
        services.AddScoped<JournalWriter>();
        services.AddScoped<JournalReversal>();
        services.AddScoped<CoreIns.Modules.Migration.Contracts.Spi.IMigrationImporter, MigrationImport.FinanceMigrationImporter>();
        services.AddScoped<CoreIns.Modules.Migration.Contracts.Spi.IMigrationConformanceSamples>(sp => CoreIns.Modules.Migration.Contracts.Spi.EmbeddedConformanceSamples.Load(typeof(FinanceModule).Assembly, sp.GetRequiredService<CoreIns.Platform.Time.IClock>().Now.ToDateTimeOffset()));
        services.AddScoped<CoreIns.Modules.Migration.Contracts.Spi.IMigrationReverser, MigrationImport.FinanceMigrationReverser>();
        services.AddScoped<CoreIns.Modules.Migration.Contracts.Spi.IMigrationReconciliationReader, MigrationImport.FinanceMigrationReconciliationReader>();
        services.AddScoped<PaymentVoidPosting>();
        services.AddScoped<TaxTreatmentCheck>();
        services.AddScoped<Intake>();
        services.AddScoped<FinancePeriods>();
        services.AddScoped<OosCorrections>();
        services.AddScoped<CoreIns.Modules.Finance.Contracts.IFinancePeriodService, FinancePeriodService>();
        services.AddScoped<JournalReader>();
        services.AddScoped<ClearingInvariants>();
        services.AddScoped<PostingRuleReader>();
        services.AddScoped<FinanceOpsReader>();
        services.AddScoped<ManualJournalReader>();
        services.AddScoped<BalanceReader>();
        services.AddScoped<WrittenPremiumReader>();

        // BO-FIN-02: reversal of a posted manual or FIN-run journal through the correction path (reason mandatory, never into a closed period).
        services.AddCommand<Commands.ReverseJournal, CoreIns.Modules.Finance.Contracts.Api.JournalReverseResponse, Commands.ReverseJournalHandler>(
            CommandDescriptor.For("fin.Journal.reverse") with { SupportsDryRun = true });

        // BO-FIN-07: posting rule authoring (draft, compile, test, previewImpact, submit, decide); an approval appends an effective-dated rule-set version.
        services.AddScoped<Commands.PostingRuleAuthoringService>();
        services.AddCommand<MigrationImport.ImportOpeningBalances, CoreIns.Modules.Finance.Contracts.Api.ImportOpeningBalancesResponse, MigrationImport.ImportOpeningBalancesHandler>(CommandDescriptor.For("fin.Import.openingBalances") with { SupportsDryRun = true });
        services.AddCommand<MigrationImport.ImportIfrs17Groups, CoreIns.Modules.Finance.Contracts.Api.ImportIfrs17GroupsResponse, MigrationImport.ImportIfrs17GroupsHandler>(CommandDescriptor.For("fin.Import.ifrs17Groups") with { SupportsDryRun = true });
        services.AddCommand<MigrationImport.ImportEarningBaseline, CoreIns.Modules.Finance.Contracts.Api.ImportEarningBaselineResponse, MigrationImport.ImportEarningBaselineHandler>(CommandDescriptor.For("fin.Import.earningBaseline") with { SupportsDryRun = true });
        services.AddCommand<MigrationImport.ImportLic, CoreIns.Modules.Finance.Contracts.Api.ImportLicResponse, MigrationImport.ImportLicHandler>(CommandDescriptor.For("fin.Import.lic") with { SupportsDryRun = true });
        services.AddCommand<MigrationImport.ImportReverseBatch, CoreIns.Modules.Finance.Contracts.Api.ImportReverseBatchResponse, MigrationImport.ImportReverseBatchHandler>(CommandDescriptor.For("fin.Import.reverseBatch") with { SupportsDryRun = true });
        services.AddCommand<MigrationImport.ImportConvertCurrency, CoreIns.Modules.Finance.Contracts.Api.ImportConvertCurrencyResponse, MigrationImport.ImportConvertCurrencyHandler>(CommandDescriptor.For("fin.Import.convertCurrency") with { SupportsDryRun = true });
        services.AddCommand<Commands.ExportDsar, CoreIns.Modules.Finance.Contracts.Api.DsarExportResponse, Commands.ExportDsarHandler>(CoreIns.Platform.Commands.CommandDescriptor.For("fin.Dsar.export"));
        services.AddCommand<Commands.RestrictDsar, CoreIns.Modules.Finance.Contracts.Api.DsarRestrictResponse, Commands.RestrictDsarHandler>(CoreIns.Platform.Commands.CommandDescriptor.For("fin.Dsar.restrict"));
        services.AddCommand<Commands.DraftPostingRules, Domain.PostingRulesAuthoringResult, Commands.DraftPostingRulesHandler>(CommandDescriptor.For("fin.PostingRules.draft"));
        services.AddCommand<Commands.CompilePostingRules, Domain.PostingRulesAuthoringResult, Commands.CompilePostingRulesHandler>(CommandDescriptor.For("fin.PostingRules.compile"));
        services.AddCommand<Commands.TestPostingRules, Domain.PostingRulesAuthoringResult, Commands.TestPostingRulesHandler>(CommandDescriptor.For("fin.PostingRules.test") with { SupportsDryRun = true });
        services.AddCommand<Commands.PreviewPostingRuleImpact, Domain.PostingRulesAuthoringResult, Commands.PreviewPostingRuleImpactHandler>(CommandDescriptor.For("fin.PostingRules.previewImpact") with { SupportsDryRun = true });
        services.AddCommand<Commands.SubmitPostingRules, Domain.PostingRulesAuthoringResult, Commands.SubmitPostingRulesHandler>(CommandDescriptor.For("fin.PostingRules.submit"));
        services.AddCommand<Commands.DecidePostingRules, Domain.PostingRulesAuthoringResult, Commands.DecidePostingRulesHandler>(CommandDescriptor.For("fin.PostingRules.decide"));
        services.AddAuthorityType(Commands.PostingRuleApproval.Definition);
        services.AddOwnerDecidedApprovalType(Commands.PostingRuleApproval.Type);

        // BO-FIN-01a: manual journal proposals (create, withdraw); submit and decide are BO-FIN-01b.
        services.AddCommand<Commands.CreateManualJournal, Domain.ManualJournalEnvelope, Commands.CreateManualJournalHandler>(
            CommandDescriptor.For("fin.ManualJournal.create") with { SupportsDryRun = true });
        services.AddCommand<Commands.WithdrawManualJournal, Domain.ManualJournalEnvelope, Commands.WithdrawManualJournalHandler>(CommandDescriptor.For("fin.ManualJournal.withdraw"));
        services.AddCommand<Commands.SubmitManualJournal, Domain.ManualJournalEnvelope, Commands.SubmitManualJournalHandler>(CommandDescriptor.For("fin.ManualJournal.submit"));
        services.AddCommand<Commands.DecideManualJournal, Domain.ManualJournalEnvelope, Commands.DecideManualJournalHandler>(CommandDescriptor.For("fin.ManualJournal.decide"));

        // Maker-checker of manual journals (BO-FIN-01b): FIN decides through its own operation, which posts the approved journal.
        services.AddAuthorityType(Commands.ManualJournalApproval.Definition);
        services.AddOwnerDecidedApprovalType(Commands.ManualJournalApproval.Type);
        services.AddScoped<Domain.ICloseTaskGate, Commands.ManualJournalsCloseGate>();
        services.AddScoped<FluentValidation.IValidator<Commands.RerunIntakeExceptions>, Commands.IntakeExceptionValidator<Commands.RerunIntakeExceptions>>();
        services.AddCommandAuditor<Commands.RerunIntakeExceptions, CoreIns.Modules.Finance.Contracts.Api.IntakeExceptionRerunResponse, Commands.IntakeExceptionAuditor<Commands.RerunIntakeExceptions>>();
        services.AddCommand<Commands.RerunIntakeExceptions, CoreIns.Modules.Finance.Contracts.Api.IntakeExceptionRerunResponse, Commands.IntakeExceptionHandler<Commands.RerunIntakeExceptions>>(CoreIns.Platform.Commands.CommandDescriptor.For("fin.IntakeException.rerun"));
        services.AddScoped<FluentValidation.IValidator<Commands.MarkDuplicateIntakeExceptions>, Commands.IntakeExceptionValidator<Commands.MarkDuplicateIntakeExceptions>>();
        services.AddCommandAuditor<Commands.MarkDuplicateIntakeExceptions, CoreIns.Modules.Finance.Contracts.Api.IntakeExceptionRerunResponse, Commands.IntakeExceptionAuditor<Commands.MarkDuplicateIntakeExceptions>>();
        services.AddCommand<Commands.MarkDuplicateIntakeExceptions, CoreIns.Modules.Finance.Contracts.Api.IntakeExceptionRerunResponse, Commands.IntakeExceptionHandler<Commands.MarkDuplicateIntakeExceptions>>(CoreIns.Platform.Commands.CommandDescriptor.For("fin.IntakeException.markDuplicate"));
        services.AddScoped<FluentValidation.IValidator<Commands.RejectIntakeExceptions>, Commands.IntakeExceptionValidator<Commands.RejectIntakeExceptions>>();
        services.AddCommandAuditor<Commands.RejectIntakeExceptions, CoreIns.Modules.Finance.Contracts.Api.IntakeExceptionRerunResponse, Commands.IntakeExceptionAuditor<Commands.RejectIntakeExceptions>>();
        services.AddCommand<Commands.RejectIntakeExceptions, CoreIns.Modules.Finance.Contracts.Api.IntakeExceptionRerunResponse, Commands.IntakeExceptionHandler<Commands.RejectIntakeExceptions>>(CoreIns.Platform.Commands.CommandDescriptor.For("fin.IntakeException.reject"));

        // Intake (worker): the posting source, the policy context and the context-only events (REQ-FIN-001, -036).
        services.AddEventHandler<JsonElement, BillingEntryPostedHandler>(Descriptor(BillingEntryPostedV1.Descriptor), "FIN.Intake.BillingEntryPosted", ModuleCode.FIN);
        services.AddEventHandler<PolicyBoundContext, PolicyBoundHandler>(Descriptor(PolicyBoundV1.Descriptor), "FIN.Intake.PolicyBound", ModuleCode.FIN);
        services.AddScoped<PolicyBoundHandler>();
        services.AddEventHandler<RenewalBoundContext, RenewalBoundHandler>(Descriptor(RenewalBoundV1.Descriptor), "FIN.Intake.RenewalBound", ModuleCode.FIN);
        services.AddEventHandler<JsonElement, ContextEventHandler>(Descriptor(ChargeDeltaEmittedV1.Descriptor), "FIN.Intake.ChargeDeltaEmitted", ModuleCode.FIN);
        services.AddEventHandler<JsonElement, ContextEventHandler>(Descriptor(InvoiceIssuedV1.Descriptor), "FIN.Intake.InvoiceIssued", ModuleCode.FIN);
        services.AddEventHandler<JsonElement, ContextEventHandler>(Descriptor(PaymentReceivedV1.Descriptor), "FIN.Intake.PaymentReceived", ModuleCode.FIN);
        services.AddEventHandler<JsonElement, ContextEventHandler>(Descriptor(CashAllocatedV1.Descriptor), "FIN.Intake.CashAllocated", ModuleCode.FIN);

        // Claims (D-SL2-08): CLM ReserveChanged and PaymentIssued post; the cash side comes from BIL's disbursement
        // entries (BillingEntryPosted above); BIL Disbursement* and the other CLM events are context only.
        services.AddEventHandler<JsonElement, ClaimFactHandler>(Descriptor(ReserveChangedV1.Descriptor), "FIN.Intake.ReserveChanged", ModuleCode.FIN);
        services.AddEventHandler<JsonElement, ClaimFactHandler>(Descriptor(PaymentIssuedV1.Descriptor), "FIN.Intake.PaymentIssued", ModuleCode.FIN);

        // SL4-FIN-V4: recoveries by type, payment voids and RI recoverables (REQ-FIN-159, -160, -164).
        services.AddEventHandler<JsonElement, ClaimFactHandler>(Descriptor(RecoveryRecordedV1.Descriptor), "FIN.Intake.RecoveryRecorded", ModuleCode.FIN);
        services.AddEventHandler<JsonElement, ClaimFactHandler>(Descriptor(PaymentVoidedV1.Descriptor), "FIN.Intake.PaymentVoided", ModuleCode.FIN);
        services.AddEventHandler<JsonElement, ClaimFactHandler>(Descriptor(RecoveryCalculatedV1.Descriptor), "FIN.Intake.RecoveryCalculated", ModuleCode.FIN);
        foreach (var (contract, name) in new (EventContract, string)[]
                 {
                     (ClaimReportedV1.Descriptor, "ClaimReported"),
                     (ExposureCreatedV1.Descriptor, "ExposureCreated"),
                     (TransactionSetApprovedV1.Descriptor, "TransactionSetApproved"),
                     (ClaimClosedV1.Descriptor, "ClaimClosed"),
                     (DisbursementIssuedV1.Descriptor, "DisbursementIssued"),
                     (DisbursementClearedV1.Descriptor, "DisbursementCleared"),
                     (DisbursementRejectedV1.Descriptor, "DisbursementRejected"),
                     (DisbursementStoppedV1.Descriptor, "DisbursementStopped"),
                     (DisbursementVoidedV1.Descriptor, "DisbursementVoided"),
                     (DisbursementReturnedV1.Descriptor, "DisbursementReturned"),
                 })
        {
            services.AddEventHandler<JsonElement, ContextEventHandler>(Descriptor(contract), "FIN.Intake." + name, ModuleCode.FIN);
        }

        Commands.PeriodCloseRegistration.AddPeriodClose(services);

        // BO-FIN-06a: the earning engine; its run gates the EARNING_RUN close task.
        services.AddScoped<Services.EarningEngine>();
        services.AddScoped<EarningReader>();
        // BO-FIN-14a: IFRS 17 groups and assignments (assigned on PolicyBound and RIContractActivated, corrected by documented reversal) and the LRC movements.
        services.AddScoped<Services.Ifrs17Assigner>();
        services.AddScoped<Ifrs17Reader>();
        services.AddCommand<Commands.CorrectIfrs17Assignment, CoreIns.Modules.Finance.Contracts.Api.Ifrs17GroupCorrectAssignmentResponse, Commands.CorrectIfrs17AssignmentHandler>(
            CommandDescriptor.For("fin.Ifrs17Group.correctAssignment") with { SupportsDryRun = true });
        services.AddEventHandler<CoreIns.Modules.Reinsurance.Contracts.Events.RIContractActivatedV1, RiContractActivatedHandler>(Descriptor(CoreIns.Modules.Reinsurance.Contracts.Events.RIContractActivatedV1.Descriptor), "FIN.Intake.RIContractActivated", ModuleCode.FIN);
        services.AddScoped<Domain.ICloseTaskGate, Commands.EarningRunGate>();
        // BO-FIN-08: the reconciliation framework; its open breaks gate the RECONCILIATIONS close task.
        services.AddScoped<Services.ReconciliationService>();
        services.AddScoped<CoreIns.Modules.Finance.Contracts.IFinanceReconciliationService, Services.FinanceReconciliationContract>();
        services.AddScoped<CoreIns.Modules.Finance.Contracts.IFinanceActuarialInputsService, Services.FinanceActuarialInputsContract>();
        services.AddScoped<CoreIns.Modules.Finance.Contracts.IFinanceActuarialResultsService, Services.FinanceActuarialResultsContract>();
        services.AddScoped<Domain.ICloseTaskGate, Commands.ReconciliationsCloseGate>();
        services.AddCommand<Commands.RunReconciliation, CoreIns.Modules.Finance.Contracts.Api.ReconciliationRunResponse, Commands.RunReconciliationHandler>(CommandDescriptor.For("fin.Reconciliation.run"));
        services.AddCommand<Commands.MatchReconciliationBreak, CoreIns.Modules.Finance.Contracts.Api.ReconciliationMatchResponse, Commands.MatchReconciliationBreakHandler>(CommandDescriptor.For("fin.Reconciliation.match"));
        services.AddCommand<Commands.ExchangeReconciliationTotals, CoreIns.Modules.Finance.Contracts.Api.ReconciliationExchangeResponse, Commands.ExchangeReconciliationTotalsHandler>(CommandDescriptor.For("fin.Reconciliation.exchange"));
        services.AddCommand<Commands.RunEarning, CoreIns.Modules.Finance.Contracts.Api.EarningRunResponse, Commands.RunEarningHandler>(CommandDescriptor.For("fin.Earning.run"));

        // BO-FIN-09: IPT returns from the ledger; payment through BIL TAX_REMITTANCE.
        Commands.TaxReturnRegistration.AddTaxReturns(services);

        // BO-FIN-10: levy returns per levy type (authority); payment through a BIL_LEVY disbursement.
        Commands.LevyReturnRegistration.AddLevyReturns(services);
        Commands.GlExtractRegistration.AddGlExtracts(services);
        Commands.EvidencePackRegistration.AddEvidencePacks(services);

        // BO-FIN-14b: actuarial inputs (policy and claim extract) and results (submit, validate, maker-checker approve posting IBNR and LIC adjustments, reject).
        Commands.ActuarialRegistration.AddActuarial(services);

        // BO-FIN-12: FX rates, revaluation of foreign-currency monetary balances and translation to the presentation currency.
        Commands.FxRegistration.AddFx(services);

        services.AddOptions<FinanceOptions>().Bind(configuration.GetSection(FinanceOptions.Section)).ValidateDataAnnotations().ValidateOnStart();

        services.AddErrorDefinitions(Errors);
        return services;
    }

    private static EventDescriptor Descriptor(EventContract contract) => EventDescriptor.From(contract);

    /// <summary>Status, bilingual title and description of every FIN-ERR code the module raises (RFC 9457, D-API-15).</summary>
    internal static ErrorDefinition[] Errors { get; } =
    [
        ErrorDefinition.For(ModuleCode.FIN, "NOT-FOUND", 404, "Δεν βρέθηκε", "Not found")
            .Describe("Η εγγραφή δεν υπάρχει για τη νομική σας οντότητα.", "The record does not exist for your legal entity."),
        ErrorDefinition.For(ModuleCode.FIN, "VALIDATION", 400, "Μη έγκυρο αίτημα", "Invalid request")
            .Describe("Ελέγξτε τις παραμέτρους του αιτήματος.", "Check the request parameters."),
        ErrorDefinition.For(ModuleCode.FIN, "ALREADY-REVERSED", 409, "Η εγγραφή έχει ήδη αντιλογιστεί", "The journal is already reversed")
            .Describe("Μια ημερολογιακή εγγραφή αντιλογίζεται μία μόνο φορά.", "A journal can be reversed only once."),
        ErrorDefinition.For(ModuleCode.FIN, "SOURCE-OWNED", 422, "Η εγγραφή ανήκει σε άλλη ενότητα", "The journal belongs to another module")
            .Describe("Εγγραφές που προέρχονται από γεγονότα άλλων ενοτήτων διορθώνονται από την ενότητα προέλευσης.", "Journals sourced from other modules' events are corrected by the source module."),
        ErrorDefinition.For(ModuleCode.FIN, "EVIDENCE-REQUIRED", 422, "Απαιτείται τεκμήριο", "Evidence is required")
            .Describe("Μια χειρόγραφη εγγραφή χρειάζεται παραπομπή σε έγγραφο ή αίτημα.", "A manual journal needs a document or ticket reference."),
        ErrorDefinition.For(ModuleCode.FIN, "TEMPLATE-ACCOUNT", 422, "Μη επιτρεπτός λογαριασμός", "Account not allowed")
            .Describe("Ο λογαριασμός δεν υπάρχει στο ενεργό λογιστικό σχέδιο ή τηρείται μόνο από κανόνες καταχώρισης.", "The account is not in the active chart or is kept by posting rules only."),
        ErrorDefinition.For(ModuleCode.FIN, "PERIOD-LOCKED", 409, "Η περίοδος είναι κλειδωμένη", "The period is locked")
            .Describe("Δεν επιτρέπονται εγγραφές σε κλειδωμένη λογιστική περίοδο.", "No entries are accepted in a locked accounting period."),
        ErrorDefinition.For(ModuleCode.FIN, "SOD", 403, "Διαχωρισμός καθηκόντων", "Segregation of duties")
            .Describe("Μόνο ο δημιουργός της εγγραφής μπορεί να την αποσύρει.", "Only the maker of the journal can withdraw it."),
        ErrorDefinition.For(ModuleCode.FIN, "STATE", 409, "Η κατάσταση δεν το επιτρέπει", "The state does not allow this")
            .Describe("Η χειρόγραφη εγγραφή δεν βρίσκεται σε κατάσταση που επιτρέπει την ενέργεια.", "The manual journal is not in a state that allows the action."),
        ErrorDefinition.For(ModuleCode.FIN, "UNBALANCED", 422, "Μη ισοσκελισμένη εγγραφή", "Unbalanced journal")
            .Describe("Οι χρεώσεις πρέπει να ισούνται με τις πιστώσεις σε κάθε νόμισμα.", "Debits must equal credits in every currency."),
        ErrorDefinition.For(ModuleCode.FIN, "GATES-FAILED", 422, "Δεν ολοκληρώθηκαν οι έλεγχοι κλεισίματος", "Close checks not complete")
            .Describe("Όλες οι εργασίες κλεισίματος πρέπει να έχουν υπογραφεί και να μην εκκρεμεί κάποιος έλεγχος.", "Every close task must be signed off and no check may be pending."),
        ErrorDefinition.For(ModuleCode.FIN, "APPROVAL-REQUIRED", 422, "Απαιτείται δεύτερο πρόσωπο", "A second person is required")
            .Describe("Η ενέργεια πρέπει να γίνει ή να εγκριθεί από άλλο πρόσωπο.", "The action must be done or approved by a different person."),
        ErrorDefinition.For(ModuleCode.FIN, "TOTALS-SCHEMA", 422, "Μη έγκυρα σύνολα ελέγχου", "Invalid control totals")
            .Describe("Τα σύνολα ελέγχου πρέπει να έχουν νόμισμα, ποσό με έως 2 δεκαδικά και μία γραμμή ανά νόμισμα.", "Control totals need a currency, an amount with at most 2 decimals and one line per currency."),
        ErrorDefinition.For(ModuleCode.FIN, "RECON-UNEXPLAINED", 422, "Ανεξήγητη διαφορά συμφωνίας", "Unexplained reconciliation difference")
            .Describe("Το λογιστικό υπόλοιπο και οι φορολογικές γραμμές της τιμολόγησης διαφέρουν και η διαφορά δεν έχει εξηγηθεί.", "The ledger and the BIL tax lines differ and the difference is not explained."),
        ErrorDefinition.For(ModuleCode.FIN, "RETURN-NOT-APPROVED", 422, "Η δήλωση δεν έχει εγκριθεί", "The return is not approved")
            .Describe("Η ενέργεια απαιτεί δήλωση που έχει εγκριθεί από δεύτερο πρόσωπο.", "The action needs a return that a second person approved."),
        ErrorDefinition.For(ModuleCode.FIN, "EXTRACT-STATE", 422, "Η κατάσταση δεν επιτρέπει την εξαγωγή", "The state does not allow the extract")
            .Describe("Η εξαγωγή γίνεται από κλειδωμένη περίοδο· η διορθωτική μετά από επανάνοιγμα.", "An extract is made from a locked period; a corrective one follows a reopen and a new lock."),
        ErrorDefinition.For(ModuleCode.FIN, "SPI-UNBOUND", 422, "Οι φορολογικοί κανόνες δεν είναι διαθέσιμοι", "The tax rules are not available")
            .Describe("Το πακέτο χώρας δεν διαθέτει οριστικοποιημένους κανόνες ΦΠΑ ασφαλίστρων για τη νομική οντότητα (στην παραγωγή απαιτείται νομική οριστικοποίηση).", "The country pack holds no settled IPT rules for the legal entity (Production needs legal settlement)."),
        ErrorDefinition.For(ModuleCode.FIN, "COMPILE", 422, "Οι κανόνες καταχώρισης δεν μεταγλωττίζονται", "The posting rules do not compile")
            .Describe("Το σύνολο κανόνων έχει σφάλματα (άγνωστος λογαριασμός, διπλός κανόνας ή ισοδύναμοι κανόνες).", "The rule set has errors (unknown account, duplicate rule or rules that can tie)."),
        ErrorDefinition.For(ModuleCode.FIN, "GOLDEN", 422, "Αποτυχία δειγματικών γεγονότων", "Sample events fail")
            .Describe("Ένα δειγματικό γεγονός δεν δίνει τον κανόνα ή τον λογαριασμό που αναμενόταν.", "A sample event does not produce the rule or account that was expected."),
        ErrorDefinition.For(ModuleCode.FIN, "IMPORT", 422, "Μη έγκυρη εισαγωγή", "The legacy import is not valid")
            .Describe("Τα δεδομένα δεν περνούν τους ελέγχους.", "The legacy data fails the checks (for example it does not tie, or the period is closed); see the detail."),
        ErrorDefinition.For(ModuleCode.FIN, "IMPORT-REVERSAL-BLOCKED", 409, "Η αναίρεση μπλοκάρεται", "The batch reversal is blocked")
            .Describe("Υπάρχουν κινήσεις μετά τη μετάπτωση.", "Journals were posted against the opening balance accounts after the migration; nothing is reversed."),
        ErrorDefinition.For(ModuleCode.FIN, "RATE-MISSING", 422, "Λείπει η ισοτιμία", "An FX rate is missing")
            .Describe("Δεν υπάρχει αποθηκευμένη ισοτιμία εντός του επιτρεπτού χρονικού ορίου για το ζεύγος νομισμάτων στο τέλος της περιόδου.", "No stored FX rate within the allowed age for the currency pair at the period end; record one."),
        ErrorDefinition.For(ModuleCode.FIN, "NOT-AVAILABLE", 501, "Δεν είναι διαθέσιμο", "The operation is not available yet")
            .Describe("Επόμενο πακέτο εργασίας.", "The operation belongs to a later work package."),
        ErrorDefinition.For(ModuleCode.FIN, "RESULTSET-INCOMPLETE", 422, "Ελλιπές σύνολο αποτελεσμάτων", "The result set is incomplete")
            .Describe("Το σύνολο αναλογιστικών αποτελεσμάτων χρειάζεται σύνολα ελέγχου και τουλάχιστον μία γραμμή.", "The actuarial result set needs control totals and at least one line."),
    ];
}
