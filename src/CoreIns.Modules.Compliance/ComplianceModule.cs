using CoreIns.Modules.Compliance.Services.Dsar;
using CoreIns.SharedKernel.Dsar;
using CoreIns.Modules.Compliance.AiRegister;
using CoreIns.Modules.Compliance.Bureau;
using CoreIns.Modules.Compliance.Evidence;
using CoreIns.Modules.Compliance.Obligations;
using CoreIns.Modules.Compliance.MigrationImport;
using CoreIns.Modules.Compliance.Clocks;
using CoreIns.Modules.Migration.Contracts.Spi;
using CoreIns.Modules.Compliance.Commands;
using CoreIns.Modules.Compliance.Complaints;
using CoreIns.Modules.Compliance.Contracts;
using CoreIns.Modules.Compliance.Contracts.Api;
using CoreIns.Modules.Compliance.Dsar;
using CoreIns.Modules.Compliance.Persistence;
using CoreIns.Modules.Compliance.Reconciliation;
using CoreIns.Modules.Compliance.Returns;
using CoreIns.Modules.Compliance.Submissions;
using CoreIns.Modules.Compliance.Taxonomy;
using CoreIns.Modules.Compliance.Queries;
using CoreIns.Modules.Compliance.Services;
using CoreIns.Platform;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Persistence;
using CoreIns.SharedKernel.Identifiers;
using FluentValidation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Modules.Compliance;

/// <summary>
/// Composition entry point of the Compliance module (PRD-11 Compliance). The Host calls <see cref="AddComplianceModule"/>;
/// the migrate job applies <see cref="Databases"/>. SL-BIL builds only the fiscal-document request path on the
/// <c>FiscalDocumentChannel</c> SPI (W5-CMP-01 subset, a stub channel bound by the Host outside Production).
/// </summary>
public static class ComplianceModule
{
    /// <summary>PostgreSQL schema owned by this module. No other module reads it.</summary>
    public const string Schema = "cmp";

    /// <summary>All PostgreSQL schemas owned by this module, created by the migrate job.</summary>
    public static IReadOnlyList<string> Schemas { get; } = [Schema];

    /// <summary>The module database for the migrate job: SELECT, INSERT, UPDATE for the app role (no DELETE).</summary>
    public static IReadOnlyList<ModuleDatabaseDefinition> Databases { get; } =
        [ModuleDbContextRegistration.Define<ComplianceDbContext>(ModuleCode.CMP, Schema)];

    /// <summary>Registers the module's services: DbContext, the fiscal-document command and query, in-process contract, errors.</summary>
    public static IServiceCollection AddComplianceModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddModuleDbContext<ComplianceDbContext>(Schema);
        services.AddSingleton<IDsarParticipant, ComplianceDsarParticipant>();
        services.AddScoped<FiscalDocumentReader>();

        services.AddScoped<IValidator<RequestFiscalDocument>, RequestFiscalDocumentValidator>();
        services.AddCommandAuditor<RequestFiscalDocument, FiscalDocumentRequestResponse, RequestFiscalDocumentAuditor>();
        services.AddCommand<RequestFiscalDocument, FiscalDocumentRequestResponse, RequestFiscalDocumentHandler>(
            CommandDescriptor.For("cmp.FiscalDocument.request") with { SupportsDryRun = true });

        services.AddScoped<FiscalDocumentOperations>();
        services.AddScoped<IValidator<ResubmitFiscalDocument>, ResubmitFiscalDocumentValidator>();
        services.AddScoped<IValidator<BulkResubmitFiscalDocuments>, BulkResubmitFiscalDocumentsValidator>();
        services.AddScoped<IValidator<CancelFiscalDocument>, CancelFiscalDocumentValidator>();
        services.AddScoped<IValidator<CorrectFiscalDocument>, CorrectFiscalDocumentValidator>();
        services.AddCommandAuditor<ResubmitFiscalDocument, FiscalDocumentResubmitResponse, ResubmitFiscalDocumentAuditor>();
        services.AddCommandAuditor<BulkResubmitFiscalDocuments, FiscalDocumentBulkResubmitResponse, BulkResubmitFiscalDocumentsAuditor>();
        services.AddCommandAuditor<CancelFiscalDocument, FiscalDocumentCancelResponse, CancelFiscalDocumentAuditor>();
        services.AddCommandAuditor<CorrectFiscalDocument, FiscalDocumentCorrectResponse, CorrectFiscalDocumentAuditor>();
        services.AddCommand<ResubmitFiscalDocument, FiscalDocumentResubmitResponse, ResubmitFiscalDocumentHandler>(CommandDescriptor.For("cmp.FiscalDocument.resubmit"));
        services.AddCommand<BulkResubmitFiscalDocuments, FiscalDocumentBulkResubmitResponse, BulkResubmitFiscalDocumentsHandler>(
            CommandDescriptor.For("cmp.FiscalDocument.bulkResubmit") with { SupportsDryRun = true });
        services.AddCommand<CancelFiscalDocument, FiscalDocumentCancelResponse, CancelFiscalDocumentHandler>(
            CommandDescriptor.For("cmp.FiscalDocument.cancel") with { SupportsDryRun = true });
        services.AddCommand<CorrectFiscalDocument, FiscalDocumentCorrectResponse, CorrectFiscalDocumentHandler>(
            CommandDescriptor.For("cmp.FiscalDocument.correct") with { SupportsDryRun = true });

        services.AddScoped<IComplianceFiscalDocumentService, ComplianceFiscalDocumentService>();

        // Fiscal reconciliation (BO-CMP-07): run, breaks table and the nightly job (worker role only, switchable).
        services.AddOptions<FiscalReconciliationOptions>().Bind(configuration.GetSection(FiscalReconciliationOptions.Section));
        services.AddScoped<FiscalReconciliationEngine>();
        services.AddCommandAuditor<RunFiscalReconciliation, FiscalReconciliationRunResponse, RunFiscalReconciliationAuditor>();
        services.AddCommand<RunFiscalReconciliation, FiscalReconciliationRunResponse, RunFiscalReconciliationHandler>(
            CommandDescriptor.For("cmp.FiscalReconciliation.run") with { SupportsDryRun = true });
        services.AddCommand<SweepFiscalReconciliation, int, SweepFiscalReconciliationHandler>(
            CommandDescriptor.For("cmp.FiscalReconciliation.sweep") with { RequiresIdempotencyKey = false, Idempotent = false });
        services.AddSingleton<FiscalReconciliationRunner>();
        if (string.Equals(configuration["APP_ROLE"], "worker", StringComparison.OrdinalIgnoreCase))
        {
            services.AddHostedService<FiscalReconciliationSweeper>();
        }

        services.AddAiRegister();
        // Clock engine (SL6-CMP-CLOCK): commands, queries, in-process contracts and the sweeper (worker role only).
        services.AddOptions<ClockOptions>().Bind(configuration.GetSection(ClockOptions.Section));
        services.AddScoped<ClockEngine>();
        services.AddScoped<ClockReader>();
        services.AddScoped<IValidator<StartClock>, StartClockValidator>();
        services.AddScoped<IValidator<PauseClock>, PauseClockValidator>();
        services.AddScoped<IValidator<ResumeClock>, ResumeClockValidator>();
        services.AddScoped<IValidator<StopClock>, StopClockValidator>();
        services.AddScoped<IValidator<CancelClock>, CancelClockValidator>();
        services.AddScoped<IValidator<ExtendClock>, ExtendClockValidator>();
        services.AddScoped<IValidator<ProposeClockDef>, ProposeClockDefValidator>();
        services.AddScoped<IValidator<DecideClockDef>, DecideClockDefValidator>();
        services.AddCommand<ProposeClockDef, ClockDefProposeResponse, ProposeClockDefHandler>(CommandDescriptor.For("cmp.ClockDef.propose"));
        services.AddCommand<DecideClockDef, ClockDefDecideResponse, DecideClockDefHandler>(CommandDescriptor.For("cmp.ClockDef.decide"));
        services.AddCommand<StartClock, ClockStartResponse, StartClockHandler>(CommandDescriptor.For("cmp.Clock.start") with { SupportsDryRun = true });
        services.AddCommand<PauseClock, ClockPauseResponse, PauseClockHandler>(CommandDescriptor.For("cmp.Clock.pause"));
        services.AddCommand<ResumeClock, ClockResumeResponse, ResumeClockHandler>(CommandDescriptor.For("cmp.Clock.resume"));
        services.AddCommand<StopClock, ClockStopResponse, StopClockHandler>(CommandDescriptor.For("cmp.Clock.stop"));
        services.AddCommand<CancelClock, ClockCancelResponse, CancelClockHandler>(CommandDescriptor.For("cmp.Clock.cancel"));
        services.AddCommand<ExtendClock, ClockExtendResponse, ExtendClockHandler>(CommandDescriptor.For("cmp.Clock.extend"));
        services.AddCommand<SweepClock, string, SweepClockHandler>(CommandDescriptor.For("cmp.Clock.sweep") with { RequiresIdempotencyKey = false, Idempotent = false });
        services.AddScoped<IComplianceClockService, ComplianceClockService>();
        services.AddScoped<IMigrationImporter, MigrationImport.ComplianceMigrationImporter>();
        services.AddScoped<CoreIns.Modules.Migration.Contracts.Spi.IMigrationConformanceSamples>(sp => CoreIns.Modules.Migration.Contracts.Spi.EmbeddedConformanceSamples.Load(typeof(ComplianceModule).Assembly, sp.GetRequiredService<CoreIns.Platform.Time.IClock>().Now.ToDateTimeOffset()));
        services.AddScoped<IComplianceClockDefService, ComplianceClockDefService>();
        services.AddSingleton<ClockSweepRunner>();
        if (string.Equals(configuration["APP_ROLE"], "worker", StringComparison.OrdinalIgnoreCase))
        {
            services.AddHostedService<ClockSweeper>();
        }

        // DSAR case orchestration and disclosure log (SL6-CMP-DSAR).
        services.AddOptions<DsarOptions>();
        services.AddScoped<DsarEngine>();
        services.AddScoped<DsarReader>();
        services.AddScoped<IValidator<CreateDsar>, CreateDsarValidator>();
        services.AddCommand<CreateDsar, DsarCreateResponse, CreateDsarHandler>(CommandDescriptor.For("cmp.Dsar.create"));
        services.AddCommand<VerifyDsarIdentity, DsarVerifyIdentityResponse, VerifyDsarIdentityHandler>(CommandDescriptor.For("cmp.Dsar.verifyIdentity"));
        services.AddCommand<StartDsarFanOut, DsarStartFanOutResponse, StartDsarFanOutHandler>(CommandDescriptor.For("cmp.Dsar.startFanOut"));
        services.AddCommand<RetryDsarTask, DsarRetryTaskResponse, RetryDsarTaskHandler>(CommandDescriptor.For("cmp.Dsar.retryTask"));
        services.AddCommand<DecideDsarItem, DsarDecideItemResponse, DecideDsarItemHandler>(CommandDescriptor.For("cmp.Dsar.decideItem"));
        services.AddCommand<ApproveDsar, DsarApproveResponse, ApproveDsarHandler>(CommandDescriptor.For("cmp.Dsar.approve"));
        services.AddCommand<ExtendDsar, DsarExtendResponse, ExtendDsarHandler>(CommandDescriptor.For("cmp.Dsar.extend"));
        services.AddCommand<RefuseDsar, DsarRefuseResponse, RefuseDsarHandler>(CommandDescriptor.For("cmp.Dsar.refuse"));
        services.AddCommand<ExportDsar, DsarExportResponse, ExportDsarHandler>(CommandDescriptor.For("cmp.Dsar.export"));
        services.AddCommand<RestrictDsar, DsarRestrictResponse, RestrictDsarHandler>(CommandDescriptor.For("cmp.Dsar.restrict"));
        services.AddCommand<EraseDsar, DsarEraseResponse, EraseDsarHandler>(CommandDescriptor.For("cmp.Dsar.erase"));
        services.AddCommand<RecordDisclosure, DisclosureLogRecordResponse, RecordDisclosureHandler>(CommandDescriptor.For("cmp.DisclosureLog.record"));


        // Complaint handling (W8-CMP-01): register to close, reply with second-user approval, 50-day reply clock.
        services.AddOptions<ComplaintOptions>().Bind(configuration.GetSection(ComplaintOptions.Section));
        services.AddScoped<ComplaintWorkTasks>();
        services.AddScoped<IComplianceComplaintService, ComplianceComplaintService>();
        services.AddScoped<ComplaintEngine>();
        services.AddScoped<ComplaintReader>();
        services.AddScoped<IValidator<CreateComplaint>, CreateComplaintValidator>();
        services.AddScoped<IValidator<ClassifyComplaint>, ClassifyComplaintValidator>();
        services.AddScoped<IValidator<LinkComplaint>, LinkComplaintValidator>();
        services.AddScoped<IValidator<AddComplaintAction>, AddComplaintActionValidator>();
        services.AddScoped<IValidator<SubmitComplaintReply>, SubmitComplaintReplyValidator>();
        services.AddCommand<CreateComplaint, ComplaintCreateResponse, CreateComplaintHandler>(CommandDescriptor.For("cmp.Complaint.create"));
        services.AddCommand<ClassifyComplaint, ComplaintClassifyResponse, ClassifyComplaintHandler>(CommandDescriptor.For("cmp.Complaint.classify"));
        services.AddCommand<LinkComplaint, ComplaintLinkResponse, LinkComplaintHandler>(CommandDescriptor.For("cmp.Complaint.link"));
        services.AddCommand<AcknowledgeComplaint, ComplaintAcknowledgeResponse, AcknowledgeComplaintHandler>(CommandDescriptor.For("cmp.Complaint.acknowledge"));
        services.AddCommand<AddComplaintAction, ComplaintAddActionResponse, AddComplaintActionHandler>(CommandDescriptor.For("cmp.Complaint.addAction"));
        services.AddCommand<SubmitComplaintReply, ComplaintSubmitReplyResponse, SubmitComplaintReplyHandler>(CommandDescriptor.For("cmp.Complaint.submitReply"));
        services.AddCommand<ApproveComplaintReply, ComplaintApproveReplyResponse, ApproveComplaintReplyHandler>(CommandDescriptor.For("cmp.Complaint.approveReply"));
        services.AddCommand<EscalateComplaint, ComplaintEscalateResponse, EscalateComplaintHandler>(CommandDescriptor.For("cmp.Complaint.escalate"));
        services.AddCommand<CloseComplaint, ComplaintCloseResponse, CloseComplaintHandler>(CommandDescriptor.For("cmp.Complaint.close"));

        services.AddSubmissions();
        services.AddReturns();
        services.AddBureau(configuration);
        services.AddEvidence();
        services.AddObligations();
        services.AddTaxonomy();
        services.AddImports();

        services.AddErrorDefinitions(Errors);
        return services;
    }

    /// <summary>Status, bilingual title and description of every CMP-ERR code the fiscal path raises (RFC 9457, D-API-15).</summary>
    internal static ErrorDefinition[] Errors { get; } =
    [
        ErrorDefinition.For(ModuleCode.CMP, "NOT-FOUND", 404, "Δεν βρέθηκε", "Not found")
            .Describe("Η εγγραφή δεν υπάρχει στη νομική σας οντότητα.", "The record does not exist in your legal entity."),
        ErrorDefinition.For(ModuleCode.CMP, "SOURCE-UNKNOWN", 422, "Άγνωστη πηγή φορολογικού παραστατικού", "Unknown fiscal source")
            .Describe("Ο τύπος πηγής δεν είναι αποδεκτός για φορολογικό παραστατικό.", "The source type is not accepted for a fiscal document."),
        ErrorDefinition.For(ModuleCode.CMP, "FISCAL-TOTAL", 422, "Τα ποσά του παραστατικού δεν είναι έγκυρα", "The document amounts are not valid")
            .Describe("Οι γραμμές πρέπει να έχουν ένα νόμισμα και στρογγυλοποίηση σε λεπτά.", "Lines must share one currency and be rounded to minor units."),
        ErrorDefinition.For(ModuleCode.CMP, "TRANSPORT-UNAVAILABLE", 503, "Το κανάλι φορολογικών παραστατικών δεν είναι διαθέσιμο", "The fiscal-document channel is not available", retryable: true)
            .Describe("Δεν έχει συνδεθεί κανάλι διαβίβασης για τη νομική οντότητα.", "No transmission channel is bound for the legal entity."),
        ErrorDefinition.For(ModuleCode.CMP, "VALIDATION", 422, "Μη έγκυρο αίτημα παραστατικού", "The fiscal-document request is not valid")
            .Describe("Η συσχέτιση ισχύει μόνο για πιστωτικά και πρέπει να συμφωνεί με το αρχικό παραστατικό.", "A correlation applies to credits only and must match the original document."),
        ErrorDefinition.For(ModuleCode.CMP, "CORRELATED-NOT-FOUND", 422, "Δεν βρέθηκε το συσχετισμένο παραστατικό", "The correlated document was not found")
            .Describe("Το πιστωτικό πρέπει να αναφέρεται σε καταχωρημένο παραστατικό έκδοσης του ίδιου αντισυμβαλλομένου (όχι σε άλλο πιστωτικό).", "A credit must refer to a Registered ISSUE document of the same counterparty (not to another credit)."),
        ErrorDefinition.For(ModuleCode.CMP, "IDEMPOTENCY-MISMATCH", 409, "Το κλειδί παραστατικού χρησιμοποιήθηκε με διαφορετικό περιεχόμενο", "The fiscal key was already used with different content")
            .Describe("Η ίδια πηγή, ρόλος και αναθεώρηση υπάρχουν ήδη με άλλο αντισυμβαλλόμενο ή ποσά.", "The same source, role and revision already exist with another counterparty or amounts."),
        ErrorDefinition.For(ModuleCode.CMP, "APPROVAL-SAME-USER", 403, "Ο εγκρίνων πρέπει να διαφέρει από τον υποβάλλοντα", "The approver must differ from the submitter")
            .Describe("Η έγκριση απαιτεί δεύτερο χρήστη (αρχή των τεσσάρων ματιών).", "Approval needs a second user (four-eyes principle)."),
        ErrorDefinition.For(ModuleCode.CMP, "CLOCK-UNKNOWN", 422, "Άγνωστο ρολόι", "Unknown clock")
            .Describe("Δεν υπάρχει ορισμός ρολογιού με αυτόν τον κωδικό.", "No clock definition has this code."),
        ErrorDefinition.For(ModuleCode.CMP, "CLOCK-NO-VALUE", 422, "Το ρολόι δεν έχει τιμή για τη δικαιοδοσία", "The clock has no value for the jurisdiction")
            .Describe("Ο ορισμός δεν ισχύει για τη δικαιοδοσία της νομικής οντότητας.", "The definition does not apply to the legal entity's jurisdiction."),
        ErrorDefinition.For(ModuleCode.CMP, "CLOCK-STATE", 422, "Η ενέργεια δεν επιτρέπεται στην κατάσταση του ρολογιού", "The action is not allowed in the clock's state")
            .Describe("Η τρέχουσα κατάσταση του ρολογιού δεν επιτρέπει αυτή την ενέργεια.", "The clock's current state does not allow this action."),
        ErrorDefinition.For(ModuleCode.CMP, "CLOCK-CANCEL-REASON", 422, "Απαιτείται αιτιολογία ακύρωσης", "A cancellation reason is required")
            .Describe("Η ακύρωση ρολογιού χρειάζεται αιτιολογία.", "Cancelling a clock needs a reason."),
        ErrorDefinition.For(ModuleCode.CMP, "EXTENSION-NOT-ALLOWED", 422, "Το ρολόι δεν επιδέχεται παράταση", "The clock cannot be extended")
            .Describe("Ο ορισμός του ρολογιού δεν προβλέπει παράταση.", "The clock definition does not allow an extension."),
        ErrorDefinition.For(ModuleCode.CMP, "IDENTITY-NOT-VERIFIED", 422, "Η ταυτότητα του υποκειμένου δεν έχει επαληθευτεί", "The data subject's identity is not verified")
            .Describe("Η επαλήθευση ταυτότητας πρέπει να προηγηθεί της διανομής του αιτήματος.", "Identity verification must come before the fan-out."),
        ErrorDefinition.For(ModuleCode.CMP, "DSAR-STATE", 422, "Η ενέργεια δεν επιτρέπεται στην κατάσταση του αιτήματος", "The action is not allowed in the request's state")
            .Describe("Η τρέχουσα κατάσταση του αιτήματος υποκειμένου δεν επιτρέπει αυτή την ενέργεια.", "The data-subject request's current state does not allow this action."),
        ErrorDefinition.For(ModuleCode.CMP, "APPROVAL-REQUIRED", 422, "Απαιτείται έγκριση DPO", "A DPO approval is required")
            .Describe("Η διαγραφή ή ο περιορισμός χρειάζεται έγκριση από DPO που δεν δημιούργησε το αίτημα.", "Erase or restrict needs the approval of a DPO who did not create the request."),
        ErrorDefinition.For(ModuleCode.CMP, "LEGAL-HOLD", 422, "Η διαγραφή μπλοκάρεται από νομική δέσμευση", "A legal hold blocks the purge")
            .Describe("Το αίτημα φέρει νομική δέσμευση· τα δεδομένα μπορούν μόνο να περιοριστούν.", "The request carries a legal hold; the data can only be restricted."),
        ErrorDefinition.For(ModuleCode.CMP, "SOD", 403, "Ο εγκρίνων πρέπει να διαφέρει από τον συντάκτη", "The approver must differ from the author")
            .Describe("Η απάντηση σε παράπονο εγκρίνεται από δεύτερο χρήστη (διαχωρισμός καθηκόντων).", "A complaint reply is approved by a second user (segregation of duties)."),
        ErrorDefinition.For(ModuleCode.CMP, "COMPLAINT-STATE", 422, "Η ενέργεια δεν επιτρέπεται στην κατάσταση του παραπόνου", "The action is not allowed in the complaint's state")
            .Describe("Η τρέχουσα κατάσταση του παραπόνου δεν επιτρέπει αυτή την ενέργεια.", "The complaint's current state does not allow this action."),
        ErrorDefinition.For(ModuleCode.CMP, "ROOT-CAUSE-REQUIRED", 422, "Απαιτείται βασική αιτία", "A root cause is required")
            .Describe("Ένα παράπονο που έγινε δεκτό κλείνει μόνο με καταγεγραμμένη βασική αιτία.", "An upheld complaint closes only with a recorded root cause."),
        ErrorDefinition.For(ModuleCode.CMP, "REDRESS-UNPAID", 422, "Η αποζημίωση δεν έχει καταβληθεί", "The redress is not paid")
            .Describe("Ένα παράπονο με επιδικασμένη αποζημίωση κλείνει μόνο με αριθμό πληρωμής ή καταγεγραμμένο λόγο μη καταβολής.", "An awarded complaint closes only with a payment reference or a recorded reason it is not paid."),
        ErrorDefinition.For(ModuleCode.CMP, "NOT-A-COMPLAINT", 422, "Δεν πρόκειται για παράπονο", "Not a complaint")
            .Describe("Η γνωστοποίηση ζημιάς δεν είναι παράπονο· καταχωρήστε την ως αίτημα αποζημίωσης.", "A claim notification is not a complaint; register it as a claim."),
        ErrorDefinition.For(ModuleCode.CMP, "NOT-REJECTED", 422, "Το παραστατικό δεν έχει απορριφθεί", "The fiscal document is not rejected")
            .Describe("Επανυποβολή επιτρέπεται μόνο σε απορριφθέν ή εκκρεμές παραστατικό.", "Only a Rejected or Pending fiscal document can be resubmitted."),
        ErrorDefinition.For(ModuleCode.CMP, "NOT-CANCELLABLE", 422, "Το παραστατικό δεν μπορεί να ακυρωθεί", "The fiscal document cannot be cancelled")
            .Describe("Ακύρωση επιτρέπεται σε καταχωρημένο παραστατικό έκδοσης ή σε απορριφθέν/εκκρεμές που δεν έχει πιστωθεί, διορθωθεί ή ακυρωθεί.", "Only a Registered ISSUE or a Rejected or Pending document that was not credited, corrected or cancelled can be cancelled."),
        ErrorDefinition.For(ModuleCode.CMP, "NOT-CORRECTABLE", 422, "Το παραστατικό δεν μπορεί να διορθωθεί", "The fiscal document cannot be corrected")
            .Describe("Διόρθωση επιτρέπεται μόνο σε καταχωρημένο παραστατικό έκδοσης που δεν έχει πιστωθεί, διορθωθεί ή ακυρωθεί.", "Only a Registered ISSUE document that was not credited, corrected or cancelled can be corrected."),
        ErrorDefinition.For(ModuleCode.CMP, "REQ-UNKNOWN", 422, "Άγνωστη απαίτηση", "The requirement is not known")
            .Describe("Το αναγνωριστικό απαίτησης δεν έχει τη μορφή REQ-<ΕΝΟΤΗΤΑ>-<αριθμός>.", "The requirement id does not have the form REQ-<MODULE>-<number>."),
        ErrorDefinition.For(ModuleCode.CMP, "TAXONOMY-UNKNOWN", 422, "Άγνωστη ταξινομία", "The taxonomy is not known")
            .Describe("Δεν υπάρχει ενεργή ταξινομία για την περίοδο της υποβολής ή η έκδοση δεν έχει εισαχθεί.", "No active taxonomy covers the submission period, or the version was not imported."),
        ErrorDefinition.For(ModuleCode.CMP, "TAXONOMY-UNVERIFIED", 422, "Μη επαληθευμένη ταξινομία", "The taxonomy is not verified")
            .Describe("Η ταξινομία είναι δοκιμαστική ή ενδεικτική και δεν γίνεται δεκτή στην παραγωγή.", "The taxonomy is test or illustrative content and is not accepted in Production."),
        ErrorDefinition.For(ModuleCode.CMP, "TAXONOMY-EXISTS", 409, "Η ταξινομία υπάρχει ήδη", "The taxonomy version already exists")
            .Describe("Η έκδοση έχει ήδη εισαχθεί με άλλο περιεχόμενο ή περιόδους αναφοράς.", "The version was already imported with other content or reference periods."),
        ErrorDefinition.For(ModuleCode.CMP, "TAXONOMY-PERIOD-OVERLAP", 422, "Επικάλυψη περιόδων ταξινομίας", "The taxonomy periods overlap")
            .Describe("Άλλη ενεργή έκδοση του ίδιου πακέτου καλύπτει την ίδια περίοδο αναφοράς.", "Another active version of the same package covers the same reference period."),
        ErrorDefinition.For(ModuleCode.CMP, "DATAPOINT-UNMAPPED", 422, "Μη αντιστοιχισμένο σημείο δεδομένων", "The data point is not mapped")
            .Describe("Το σημείο δεδομένων δεν υπάρχει στην ενεργή ταξινομία.", "The data point is not in the active taxonomy."),
        ErrorDefinition.For(ModuleCode.CMP, "OBLIGATION-EXISTS", 409, "Η υποχρέωση υπάρχει ήδη", "The obligation already exists")
            .Describe("Ο κωδικός υποχρέωσης είναι ήδη καταχωρημένος στο μητρώο.", "The obligation code is already in the register."),
        ErrorDefinition.For(ModuleCode.CMP, "OBLIGATION-UNKNOWN", 422, "Άγνωστη υποχρέωση", "The obligation is not known")
            .Describe("Η υποχρέωση δεν υπάρχει στο μητρώο.", "The obligation is not in the register."),
        ErrorDefinition.For(ModuleCode.CMP, "CONTROL-EXISTS", 409, "Ο έλεγχος υπάρχει ήδη", "The control already exists")
            .Describe("Το αναγνωριστικό ελέγχου είναι ήδη καταχωρημένο.", "The control id is already registered."),
        ErrorDefinition.For(ModuleCode.CMP, "CONTROL-UNKNOWN", 422, "Άγνωστος έλεγχος", "The control is not known")
            .Describe("Ο έλεγχος δεν υπάρχει στο μητρώο ελέγχων.", "The control is not in the control register."),
        ErrorDefinition.For(ModuleCode.CMP, "CHANGE-STATE", 422, "Η ενέργεια δεν επιτρέπεται στην κατάσταση της ρυθμιστικής αλλαγής", "The action is not allowed in the regulatory change state")
            .Describe("Η απόφαση δεν είναι δυνατή στην τρέχουσα κατάσταση της ρυθμιστικής αλλαγής.", "The decision is not possible in the current state of the regulatory change item."),
        ErrorDefinition.For(ModuleCode.CMP, "STALE-VERSION", 409, "Η εγγραφή έχει αλλάξει", "The record has changed")
            .Describe("Η εγγραφή τροποποιήθηκε από άλλον χρήστη· φορτώστε την ξανά και επαναλάβετε.", "The record was changed by someone else; reload it and retry."),
        ErrorDefinition.For(ModuleCode.CMP, "BULK-LIMIT", 422, "Υπέρβαση ορίου μαζικής επανυποβολής", "The bulk resubmit limit is exceeded")
            .Describe("Μία μαζική επανυποβολή δέχεται έως 50 παραστατικά.", "One bulk resubmit accepts at most 50 documents."),
        ErrorDefinition.For(ModuleCode.CMP, "VALIDATION-BLOCKING", 422, "Μη έγκυρο αίτημα", "The request is not valid")
            .Describe("Το αίτημα παραβιάζει κανόνα επικύρωσης που μπλοκάρει την ενέργεια.", "The request breaks a validation rule that blocks the action."),
        ErrorDefinition.For(ModuleCode.CMP, "SUBMISSION-STATE", 422, "Η ενέργεια δεν επιτρέπεται στην κατάσταση της υποβολής", "The action is not allowed in the submission's state")
            .Describe("Η τρέχουσα κατάσταση της ρυθμιστικής υποβολής δεν επιτρέπει αυτή την ενέργεια.", "The regulatory submission's current state does not allow this action."),
        ErrorDefinition.For(ModuleCode.CMP, "SUBMISSION-NOT-APPROVED", 422, "Η υποβολή δεν έχει εγκριθεί", "The submission is not approved")
            .Describe("Η υποβολή απαιτεί έγκριση του τρέχοντος περιεχομένου πριν την κατάθεση.", "The submission needs an approval of its current content before it is filed."),
        ErrorDefinition.For(ModuleCode.CMP, "SUBMISSION-UNVERIFIED-DUE", 422, "Η προθεσμία δεν έχει επαληθευτεί νομικά", "The due date is not legally verified")
            .Describe("Σε Production δεν εγκρίνεται ούτε κατατίθεται υποβολή με μη επαληθευμένη προθεσμία.", "In Production a submission with an unverified due date is neither approved nor filed."),
        ErrorDefinition.For(ModuleCode.CMP, "PACK-UNAVAILABLE", 422, "Το αρχείο τεκμηρίωσης δεν είναι διαθέσιμο", "The evidence archive is not available")
            .Describe("Η υπηρεσία αρχείου εγγράφων δεν είναι διαθέσιμη για τη δημιουργία πακέτου.", "The document archive service is not available to build a pack."),
        ErrorDefinition.For(ModuleCode.CMP, "BUREAU-UNVERIFIED", 422, "Η μορφή αρχείου γραφείου δεν έχει επαληθευτεί νομικά", "The bureau file layout is not legally verified")
            .Describe("Σε Production δεν παράγεται ούτε καταγράφεται χειροκίνητο αρχείο προς το γραφείο μέχρι να επαληθευτεί η μορφή (OQ-017).", "In Production a manual bureau file is neither generated nor answered until the layout is verified (OQ-017)."),
        ErrorDefinition.For(ModuleCode.CMP, "RETURN-STATE", 422, "Η ενέργεια δεν επιτρέπεται στην κατάσταση της δήλωσης", "The action is not allowed in the return's state")
            .Describe("Η τρέχουσα κατάσταση της ετήσιας δήλωσης δεν επιτρέπει αυτή την ενέργεια.", "The annual return's current state does not allow this action."),
        ErrorDefinition.For(ModuleCode.CMP, "RETURN-EXISTS", 422, "Υπάρχει ήδη ενεργή δήλωση", "An active return already exists")
            .Describe("Υπάρχει ενεργή δήλωση του ίδιου τύπου και περιόδου· τροποποιήστε την για νέα έκδοση.", "An active return of this type and period exists; amend it for a new version."),
        ErrorDefinition.For(ModuleCode.CMP, "RETURN-NOT-APPROVED", 422, "Η δήλωση δεν έχει εγκριθεί", "The return is not approved")
            .Describe("Η δήλωση απαιτεί έγκριση του τρέχοντος περιεχομένου πριν την υποβολή.", "The return needs an approval of its current content before it is submitted."),
        ErrorDefinition.For(ModuleCode.CMP, "RETURN-SOURCE-UNAVAILABLE", 422, "Η πηγή δεδομένων συμβολαίων δεν είναι διαθέσιμη", "The policy source is not available")
            .Describe("Δεν υπάρχει πηγή συμβολαίων κατοικίας για τη δήλωση ή τη συμφωνία ENFIA.", "No residential policy source is bound for the return or the ENFIA matching."),
        ErrorDefinition.For(ModuleCode.CMP, "RETURN-RULES-UNVERIFIED", 422, "Οι κανόνες δήλωσης δεν έχουν επαληθευτεί νομικά", "The return rules are not legally verified")
            .Describe("Σε Production δεν εγκρίνεται, υποβάλλεται ή διαβιβάζεται δήλωση με μη επαληθευμένους κανόνες.", "In Production a return or ENFIA confirmation on unverified rules is neither approved, filed nor transmitted."),
        ErrorDefinition.For(ModuleCode.CMP, "ENFIA-STATE", 422, "Η ενέργεια δεν επιτρέπεται στην κατάσταση της επιβεβαίωσης", "The action is not allowed in the confirmation's state")
            .Describe("Η τρέχουσα κατάσταση της επιβεβαίωσης ENFIA δεν επιτρέπει αυτή την ενέργεια.", "The ENFIA confirmation's current state does not allow this action."),
        ErrorDefinition.For(ModuleCode.CMP, "NOT-AVAILABLE", 501, "Η λειτουργία δεν είναι ακόμη διαθέσιμη", "The operation is not available yet")
            .Describe("Η λειτουργία ανήκει σε επόμενο πακέτο εργασιών.", "The operation belongs to a later work package."),
    ];
}
