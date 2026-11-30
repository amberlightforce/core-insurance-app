using CoreIns.Platform.Search;
using CoreIns.Modules.Documents.Services.Dsar;
using CoreIns.SharedKernel.Dsar;
using CoreIns.Modules.Documents.Commands;
using CoreIns.Modules.Documents.Contracts;
using CoreIns.Modules.Documents.Contracts.Api;
using CoreIns.Modules.Documents.Persistence;
using CoreIns.Modules.Documents.Queries;
using CoreIns.Modules.Documents.Rendering;
using CoreIns.Modules.Documents.Services;
using CoreIns.Platform;
using CoreIns.Platform.Approvals;
using CoreIns.Platform.Authority;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Persistence;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using FluentValidation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Modules.Documents;

/// <summary>
/// Composition entry point of the Documents module (PRD-10 Documents). SL6-DOC-CORE builds a minimal service: letters
/// from four HTML templates (el, en), stub delivery channels, delivery evidence and the statutory delivery proof.
/// </summary>
public static class DocumentsModule
{
    /// <summary>PostgreSQL schema owned by this module. No other module reads it.</summary>
    public const string Schema = "doc";

    /// <summary>All PostgreSQL schemas owned by this module, created by the migrate job.</summary>
    public static IReadOnlyList<string> Schemas { get; } = [Schema];

    /// <summary>The module database for the migrate job: SELECT, INSERT, UPDATE for the app role (no DELETE).</summary>
    public static IReadOnlyList<ModuleDatabaseDefinition> Databases { get; } =
        [ModuleDbContextRegistration.Define<DocumentsDbContext>(ModuleCode.DOC, Schema)];

    /// <summary>Registers the module's services: DbContext, commands, reader, the request SPI and errors.</summary>
    public static IServiceCollection AddDocumentsModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.Configure<DocumentsOptions>(configuration.GetSection(DocumentsOptions.Section));
        services.AddModuleDbContext<DocumentsDbContext>(Schema);
        services.AddSingleton<IDsarParticipant, DocumentsDsarParticipant>();
        services.AddScoped<DocumentReader>();
        services.AddGlobalSearchSource<DocumentGlobalSearchSource>(); // BO-WRK-14
        services.AddScoped<TemplateCatalogue>();
        services.AddScoped<ArchiveCompleteness>();

        // The request is idempotent on (template key, request number) by itself; callers inside a unit of work pass no HTTP key.
        services.AddScoped<IValidator<RequestDocument>, RequestDocumentValidator>();
        services.AddCommand<RequestDocument, DocumentRequestOutcome, RequestDocumentHandler>(
            CommandDescriptor.For("doc.Document.request") with { RequiresIdempotencyKey = false });
        services.AddCommand<RequestBatch, DocumentRequestBatchResponse, RequestBatchHandler>(CommandDescriptor.For("doc.Document.requestBatch"));
        services.AddCommand<RenderAsOf, DocumentRenderAsOfResponse, RenderAsOfHandler>(CommandDescriptor.For("doc.Document.renderAsOf"));
        services.AddCommand<ImportDocument, DocumentImportResponse, ImportDocumentHandler>(CommandDescriptor.For("doc.Document.import") with { SupportsDryRun = true });
        services.AddCommand<ExportSubject, SubjectExportResponse, ExportSubjectHandler>(CommandDescriptor.For("doc.Subject.export") with { RequiresIdempotencyKey = false, Idempotent = false });
        services.AddCommand<RestrictSubject, SubjectRestrictResponse, RestrictSubjectHandler>(CommandDescriptor.For("doc.Subject.restrict"));
        services.AddCommand<EraseSubject, SubjectEraseResponse, EraseSubjectHandler>(CommandDescriptor.For("doc.Subject.erase"));
        services.AddScoped<IpidReader>();
        services.AddSingleton<ISignatureProvider, StubSignatureProvider>();
        services.AddScoped<ReceiveSignatureEventHandler>();
        services.AddScoped<SignatureReader>();
        services.AddCommand<CreateEnvelope, SignatureCreateEnvelopeResponse, CreateEnvelopeHandler>(CommandDescriptor.For("doc.Signature.createEnvelope"));
        services.AddCommand<SendEnvelope, SignatureSendResponse, SendEnvelopeHandler>(CommandDescriptor.For("doc.Signature.send"));
        services.AddCommand<RemindEnvelope, SignatureRemindResponse, RemindEnvelopeHandler>(CommandDescriptor.For("doc.Signature.remind"));
        services.AddCommand<VoidEnvelope, SignatureVoidResponse, VoidEnvelopeHandler>(CommandDescriptor.For("doc.Signature.void"));
        services.AddCommand<IssueProofOfCover, DocumentRequestOutcome, IssueProofOfCoverHandler>(CommandDescriptor.For("doc.ProofOfCover.issue"));
        services.AddCommand<PublishIpid, IpidGetResponse, PublishIpidHandler>(CommandDescriptor.For("doc.Ipid.get") with { RequiresIdempotencyKey = false });
        services.AddScoped<IValidator<ReceiveProviderEvent>, ReceiveProviderEventValidator>();
        services.AddCommand<ReceiveProviderEvent, ProviderEventResult, ReceiveProviderEventHandler>(
            CommandDescriptor.For("doc.ProviderEvent.receive") with { RequiresIdempotencyKey = false });
        services.AddCommand<ReprintDocument, ReprintResult, ReprintDocumentHandler>(CommandDescriptor.For("doc.Document.reprint"));
        services.AddCommand<DecideReprint, DecideReprintResult, DecideReprintHandler>(CommandDescriptor.For("doc.Document.decideReprint"));
        services.AddScoped<DocWorkTasks>();
        services.AddAuthorityType(new AuthorityTypeDefinition(AuthorityTypeCode.Parse(ReprintApproval.Authority), ModuleCode.DOC,
            new LocalizedText("Επανεκτύπωση νόμιμης ειδοποίησης", "Statutory notice reprint"),
            [new AuthorityDimensionDefinition("template", DimensionKind.Code)]));
        services.AddOwnerDecidedApprovalType(ReprintApproval.Type);
        services.AddCommand<ResendDocument, ResendResult, ResendDocumentHandler>(CommandDescriptor.For("doc.Document.resend"));
        services.AddCommand<SetDocumentHidden, HiddenResult, SetDocumentHiddenHandler>(CommandDescriptor.For("doc.Document.hide"));
        services.AddCommand<SupersedeDocument, SupersedeResult, SupersedeDocumentHandler>(CommandDescriptor.For("doc.Document.supersede"));
        services.AddCommand<StoreArchive, ArchiveStoreResponse, StoreArchiveHandler>(CommandDescriptor.For("doc.Archive.store"));
        services.AddCommand<VerifyArchive, ArchiveVerifyResponse, VerifyArchiveHandler>(CommandDescriptor.For("doc.Archive.verify"));
        services.AddCommand<AddRendition, ArchiveAddRenditionResponse, AddRenditionHandler>(CommandDescriptor.For("doc.Archive.addRendition"));
        services.AddCommand<SetRetentionClass, ArchiveSetRetentionClassResponse, SetRetentionClassHandler>(CommandDescriptor.For("doc.Archive.setRetentionClass"));
        services.AddCommand<ExportEvidencePack, EvidencePackExportResponse, ExportEvidencePackHandler>(CommandDescriptor.For("doc.EvidencePack.export"));

        services.AddCommand<RenderDocumentPdf, DocumentRenderPdfResponse, RenderDocumentPdfHandler>(CommandDescriptor.For("doc.Document.renderPdf"));
        services.AddSingleton<IPdfPostProcessor, PassThroughPdfPostProcessor>();
        var gotenberg = configuration[$"{DocumentsOptions.Section}:GotenbergUrl"];
        gotenberg = string.IsNullOrWhiteSpace(gotenberg) ? configuration["DocRender:Url"] : gotenberg;
        if (Uri.TryCreate(gotenberg, UriKind.Absolute, out var gotenbergUri))
        {
            var timeout = int.TryParse(configuration[$"{DocumentsOptions.Section}:GotenbergTimeoutSeconds"], out var t) && t > 0 ? t : 30;
            services.AddHttpClient<IPdfRenderer, GotenbergPdfRenderer>(c =>
            {
                c.BaseAddress = new Uri(gotenbergUri.AbsoluteUri.TrimEnd('/') + "/");
                c.Timeout = TimeSpan.FromSeconds(timeout);
            });
        }
        else
        {
            services.AddSingleton<IPdfRenderer, PlainPdfRenderer>();
        }

        services.AddScoped<IDocumentRequestService, DocumentRequestService>();
        services.AddScoped<IDocumentsProofOfCoverService, DocumentsProofOfCoverService>();
        services.AddScoped<IDocumentsIpidService, DocumentsIpidService>();
        services.AddScoped<IDocumentContentService, DocumentContentService>();
        services.AddScoped<IDocumentArchiveService, DocumentArchiveService>();
        services.AddScoped<IDocumentEvidenceService, DocumentEvidenceService>();

        services.AddErrorDefinitions(Errors);
        return services;
    }

    /// <summary>Status, bilingual title and description of every DOC-ERR code this slice raises (RFC 9457, D-API-15).</summary>
    internal static ErrorDefinition[] Errors { get; } =
    [
        ErrorDefinition.For(ModuleCode.DOC, "NOT-FOUND", 404, "Δεν βρέθηκε", "Not found")
            .Describe("Η εγγραφή δεν υπάρχει στη νομική σας οντότητα.", "The record does not exist in your legal entity."),
        ErrorDefinition.For(ModuleCode.DOC, "PAYLOAD-INVALID", 422, "Μη έγκυρα δεδομένα εγγράφου", "The document data is not valid")
            .Describe("Το πρότυπο ή οι τιμές του δεν είναι έγκυρα.", "The template or its placeholder values are not valid."),
        ErrorDefinition.For(ModuleCode.DOC, "LANGUAGE-NOT-APPROVED", 422, "Η γλώσσα δεν είναι εγκεκριμένη", "The language is not approved")
            .Describe("Επιτρέπονται μόνο τα ελληνικά και τα αγγλικά.", "Only Greek and English are approved."),
        ErrorDefinition.For(ModuleCode.DOC, "CHANNEL-NOT-PERMITTED", 403, "Το κανάλι δεν επιτρέπεται", "The channel is not permitted")
            .Describe("Το μέσο ή ο πάροχος δεν είναι διαθέσιμος για αυτή την παράδοση.", "The medium or provider is not available for this delivery."),
        ErrorDefinition.For(ModuleCode.DOC, "BINDING-MISSING", 422, "Δεν βρέθηκε πρότυπο", "No template binding")
            .Describe("Δεν υπάρχει εγκεκριμένη έκδοση προτύπου σε ισχύ για τον τύπο και το πεδίο.", "No approved template version is in force for the document type and scope."),
        ErrorDefinition.For(ModuleCode.DOC, "NOT-BOUND", 422, "Η συναλλαγή δεν έχει δεσμευτεί", "The transaction is not bound")
            .Describe("Σημείωμα κάλυψης εκδίδεται μόνο για δεσμευμένη συναλλαγή με ενεργή κάλυψη.", "A cover note is issued only for a bound transaction whose term carries cover."),
        ErrorDefinition.For(ModuleCode.DOC, "FORBIDDEN", 403, "Δεν επιτρέπεται", "Not allowed")
            .Describe("Μόνο ο λήπτης της ασφάλισης μπορεί να λάβει το σημείωμα κάλυψης.", "Only the policyholder can obtain the cover note."),
        ErrorDefinition.For(ModuleCode.DOC, "RETENTION-CLASS-UNKNOWN", 422, "Άγνωστη κλάση διατήρησης", "Unknown retention class")
            .Describe("Η κλάση διατήρησης δεν υπάρχει στη λίστα του πακέτου αγοράς.", "The retention class is not in the market pack list."),
        ErrorDefinition.For(ModuleCode.DOC, "PACK-TOO-LARGE", 422, "Πολύ μεγάλο πακέτο τεκμηρίων", "The evidence pack is too large")
            .Describe("Το εύρος περιέχει περισσότερα έγγραφα από το όριο· περιορίστε το.", "The scope holds more documents than the limit; narrow it."),
        ErrorDefinition.For(ModuleCode.DOC, "INVALID-STATE-TRANSITION", 409, "Η ενέργεια δεν επιτρέπεται σε αυτή την κατάσταση", "The action is not allowed in this state")
            .Describe("Το έγγραφο βρίσκεται σε κατάσταση που δεν επιτρέπει αυτή την ενέργεια.", "The document is in a state that does not allow this action."),
        ErrorDefinition.For(ModuleCode.DOC, "ROLE-REQUIRED", 403, "Απαιτείται ρόλος διαχειριστή", "Administrator role required")
            .Describe("Η απόσυρση ή αντικατάσταση νόμιμης ειδοποίησης απαιτεί τον ρόλο διαχειριστή.", "Withdrawing or replacing a statutory notice needs the administrator role."),
        ErrorDefinition.For(ModuleCode.DOC, "DSAR-RESTRICTED", 422, "Περιορισμένα δεδομένα παραλήπτη", "The recipient data is restricted")
            .Describe("Τα δεδομένα του παραλήπτη είναι περιορισμένα (DSAR)· δεν γίνεται νέα αποστολή.", "The recipient data is restricted (DSAR); no new delivery is made."),
        ErrorDefinition.For(ModuleCode.DOC, "RENDER-FAILED", 502, "Η απόδοση PDF απέτυχε", "PDF rendering failed")
            .Describe("Η υπηρεσία απόδοσης PDF δεν ανταποκρίθηκε ή απέρριψε το έγγραφο· δοκιμάστε ξανά.", "The PDF rendering service did not respond or refused the document; try again."),
        ErrorDefinition.For(ModuleCode.DOC, "SUBJECT-INVALID", 422, "Μη έγκυρο υποκείμενο δεδομένων", "The data subject is not valid")
            .Describe("Λείπει το αναγνωριστικό του μέρους ή η ημερομηνία διατήρησης δεν είναι έγκυρη.", "The party id is missing or the retention end is not a valid date."),
        ErrorDefinition.For(ModuleCode.DOC, "BATCH-INVALID", 422, "Μη έγκυρη δέσμη αιτημάτων", "The batch is not valid")
            .Describe("Η δέσμη είναι κενή, υπερβαίνει το όριο ή έχει διπλό κλειδί στοιχείου.", "The batch is empty, over the limit or repeats an item key."),
        ErrorDefinition.For(ModuleCode.DOC, "ASOF-UNSUPPORTED", 422, "Η απόδοση ως προς ημερομηνία δεν υποστηρίζεται", "As-of rendering not supported")
            .Describe("Η ημερομηνία ή ο τρόπος διατύπωσης δεν υποστηρίζεται (μελλοντική ημερομηνία, knownAt).", "The date or wording mode is not supported (future date, knownAt)."),
        ErrorDefinition.For(ModuleCode.DOC, "IMPORT-INVALID", 422, "Μη έγκυρη εισαγωγή εγγράφου", "The document import is not valid")
            .Describe("Το αρχείο ή τα στοιχεία εισαγωγής δεν είναι έγκυρα.", "The file or the import details are not valid."),
        ErrorDefinition.For(ModuleCode.DOC, "SIGNATORY-IDENTIFIER-MISSING", 422, "Λείπει το αναγνωριστικό υπογράφοντος", "Signatory identifier missing")
            .Describe("Κάθε υπογράφων χρειάζεται έγκυρο email ως αναγνωριστικό.", "Every signatory needs a valid email address as identifier."),
        ErrorDefinition.For(ModuleCode.DOC, "PROVIDER-UNAVAILABLE", 503, "Ο πάροχος υπογραφής δεν είναι διαθέσιμος", "The e-signature provider is not available")
            .Describe("Δεν υπάρχει διαθέσιμος πάροχος ηλεκτρονικής υπογραφής για το επίπεδο ή το περιβάλλον.", "No e-signature provider is available for the level or the environment."),
        ErrorDefinition.For(ModuleCode.DOC, "HUMAN-SIGNATURE-REQUIRED", 422, "Απαιτείται άνθρωπος για την υπογραφή", "A human is required for signatures")
            .Describe("Πράκτορες τεχνητής νοημοσύνης δεν δημιουργούν ούτε αλλάζουν φακέλους υπογραφής.", "AI agents cannot create or change signature envelopes."),
        ErrorDefinition.For(ModuleCode.DOC, "HASH-MISMATCH", 422, "Το αποτύπωμα δεν ταιριάζει", "The hash does not match")
            .Describe("Το δηλωμένο αποτύπωμα SHA-256 διαφέρει από το περιεχόμενο.", "The declared SHA-256 differs from the content."),
    ];
}
