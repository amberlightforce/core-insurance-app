using CoreIns.Modules.Compliance.Contracts.Events;
using CoreIns.Modules.Market.Contracts.Events;
using CoreIns.Modules.Work.Commands;
using CoreIns.Modules.Work.Contracts;
using CoreIns.Modules.Work.Contracts.Api;
using CoreIns.Modules.Work.Domain;
using CoreIns.Modules.Work.Events;
using CoreIns.Modules.Work.Inbound;
using CoreIns.Modules.Work.Jobs;
using CoreIns.Modules.Work.Notes;
using CoreIns.Modules.Work.Persistence;
using CoreIns.Modules.Work.Requests;
using CoreIns.Modules.Work.Search;
using CoreIns.Modules.Work.Queries;
using CoreIns.Modules.Work.Services;
using CoreIns.Modules.Work.Services.Dsar;
using CoreIns.Platform;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Events;
using CoreIns.Platform.Persistence;
using CoreIns.Platform.Search;
using CoreIns.SharedKernel.Dsar;
using CoreIns.SharedKernel.Identifiers;
using FluentValidation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Modules.Work;

/// <summary>
/// Composition entry point of the Work module (PRD-13 Work management).
/// The Host calls <see cref="AddWorkModule"/>; the module registers its own services here.
/// </summary>
public static class WorkModule
{
    /// <summary>PostgreSQL schema owned by this module. No other module reads it.</summary>
    public const string Schema = "wrk";

    /// <summary>All PostgreSQL schemas owned by this module, created by the migrate job.</summary>
    public static IReadOnlyList<string> Schemas { get; } = [Schema];

    /// <summary>The module database for the migrate job: SELECT, INSERT, UPDATE for the app role (no DELETE).</summary>
    public static IReadOnlyList<ModuleDatabaseDefinition> Databases { get; } =
        [ModuleDbContextRegistration.Define<WorkDbContext>(ModuleCode.WRK, Schema)];

    /// <summary>
    /// Registers the module's services: its DbContext, the activity core (create, list, get, assign, complete, skip, cancel, getNext), the
    /// pack-rollback review consumer, the SLA sweep (worker role) and the DSAR participant.
    /// </summary>
    public static IServiceCollection AddWorkModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleDbContext<WorkDbContext>(Schema);
        services.AddSingleton<IDsarParticipant, WorkDsarParticipant>();

        services.AddScoped<IWorkUserDirectory, PlatformWorkUserDirectory>();
        services.AddSingleton<CatalogueCache>();
        services.AddScoped<WorkCatalogue>();
        services.AddScoped<PatternCatalogueReader>();
        services.AddScoped<IValidator<UpsertPatterns>, UpsertPatternsValidator>();
        services.AddCommandAuditor<UpsertPatterns, PatternCatalogue, UpsertPatternsAuditor>();
        services.AddCommand<UpsertPatterns, PatternCatalogue, UpsertPatternsHandler>(CommandDescriptor.For("wrk.Pattern.upsert"));
        services.AddScoped<AssignmentRouter>();
        services.AddScoped<AssignmentSimulator>();
        services.AddScoped<ActivityEngine>();
        services.AddScoped<ActivityReader>();
        services.AddScoped<IValidator<CreateActivity>, CreateActivityValidator>();
        services.AddCommandAuditor<CreateActivity, ActivityCreateResponse, CreateActivityAuditor>();
        services.AddCommand<CreateActivity, ActivityCreateResponse, CreateActivityHandler>(CommandDescriptor.For("wrk.Activity.create"));
        services.AddScoped<IValidator<AssignActivity>, AssignActivityValidator>();
        services.AddCommandAuditor<AssignActivity, ActivityAssignResponse, AssignActivityAuditor>();
        services.AddCommand<AssignActivity, ActivityAssignResponse, AssignActivityHandler>(CommandDescriptor.For("wrk.Activity.assign"));
        services.AddScoped<IValidator<CompleteActivity>, CompleteActivityValidator>();
        services.AddCommandAuditor<CompleteActivity, ActivityCompleteResponse, CompleteActivityAuditor>();
        services.AddCommand<CompleteActivity, ActivityCompleteResponse, CompleteActivityHandler>(CommandDescriptor.For("wrk.Activity.complete"));
        services.AddScoped<IValidator<SkipActivity>, SkipActivityValidator>();
        services.AddCommandAuditor<SkipActivity, ActivitySkipResponse, SkipActivityAuditor>();
        services.AddCommand<SkipActivity, ActivitySkipResponse, SkipActivityHandler>(CommandDescriptor.For("wrk.Activity.skip"));
        services.AddScoped<IValidator<CancelActivity>, CancelActivityValidator>();
        services.AddCommandAuditor<CancelActivity, ActivityCancelResponse, CancelActivityAuditor>();
        services.AddCommand<CancelActivity, ActivityCancelResponse, CancelActivityHandler>(CommandDescriptor.For("wrk.Activity.cancel"));
        services.AddCommandAuditor<GetNextActivity, QueueGetNextResponse, GetNextActivityAuditor>();
        services.AddCommand<GetNextActivity, QueueGetNextResponse, GetNextActivityHandler>(CommandDescriptor.For("wrk.Queue.getNext"));
        services.AddScoped<IValidator<UpdateActivity>, UpdateActivityValidator>();
        services.AddCommandAuditor<UpdateActivity, ActivityUpdateResponse, UpdateActivityAuditor>();
        services.AddCommand<UpdateActivity, ActivityUpdateResponse, UpdateActivityHandler>(CommandDescriptor.For("wrk.Activity.update"));
        services.AddScoped<IValidator<BulkReassignActivities>, BulkReassignActivitiesValidator>();
        services.AddCommandAuditor<BulkReassignActivities, ActivityBulkReassignResponse, BulkReassignActivitiesAuditor>();
        services.AddCommand<BulkReassignActivities, ActivityBulkReassignResponse, BulkReassignActivitiesHandler>(
            CommandDescriptor.For("wrk.Activity.bulkReassign") with { SupportsDryRun = true });
        services.AddScoped<IWorkActivityService, WorkActivityService>();
        services.AddScoped<IWorkInboundDocumentService, WorkInboundDocumentService>();

        // BO-WRK-07: notes on business objects.
        services.AddScoped<NoteService>();
        services.AddCommandAuditor<CreateNote, NoteCreateResponse, CreateNoteAuditor>();
        services.AddCommand<CreateNote, NoteCreateResponse, CreateNoteHandler>(CommandDescriptor.For("wrk.Note.create"));
        services.AddCommandAuditor<EditNote, NoteEditResponse, EditNoteAuditor>();
        services.AddCommand<EditNote, NoteEditResponse, EditNoteHandler>(CommandDescriptor.For("wrk.Note.edit"));
        services.AddCommandAuditor<DeleteNote, NoteDeleteResponse, DeleteNoteAuditor>();
        services.AddCommand<DeleteNote, NoteDeleteResponse, DeleteNoteHandler>(CommandDescriptor.For("wrk.Note.delete"));
        services.AddCommandAuditor<ExportNotes, NoteExportResponse, ExportNotesAuditor>();
        services.AddCommand<ExportNotes, NoteExportResponse, ExportNotesHandler>(CommandDescriptor.For("wrk.Note.export"));

        // BO-WRK-09: back-office requests.
        services.AddScoped<RequestService>();
        services.AddCommandAuditor<SubmitRequest, RequestSubmitResponse, SubmitRequestAuditor>();
        services.AddCommand<SubmitRequest, RequestSubmitResponse, SubmitRequestHandler>(CommandDescriptor.For("wrk.Request.submit") with { SupportsDryRun = true });
        services.AddCommandAuditor<ReplyRequest, RequestReplyResponse, ReplyRequestAuditor>();
        services.AddCommand<ReplyRequest, RequestReplyResponse, ReplyRequestHandler>(CommandDescriptor.For("wrk.Request.reply"));
        services.AddCommandAuditor<RequestInfoRequest, RequestRequestInfoResponse, RequestInfoRequestAuditor>();
        services.AddCommand<RequestInfoRequest, RequestRequestInfoResponse, RequestInfoRequestHandler>(CommandDescriptor.For("wrk.Request.requestInfo"));
        services.AddCommandAuditor<WithdrawRequest, RequestWithdrawResponse, WithdrawRequestAuditor>();
        services.AddCommand<WithdrawRequest, RequestWithdrawResponse, WithdrawRequestHandler>(CommandDescriptor.For("wrk.Request.withdraw"));
        services.AddCommandAuditor<CloseRequest, RequestCloseResponse, CloseRequestAuditor>();
        services.AddCommand<CloseRequest, RequestCloseResponse, CloseRequestHandler>(CommandDescriptor.For("wrk.Request.close"));
        services.AddCommandAuditor<ToComplaintRequest, RequestToComplaintResponse, ToComplaintRequestAuditor>();
        services.AddCommand<ToComplaintRequest, RequestToComplaintResponse, ToComplaintRequestHandler>(CommandDescriptor.For("wrk.Request.toComplaint") with { SupportsDryRun = true });
        services.AddScoped<IWorkRequestService, WorkRequestService>();

        // BO-WRK-11: inbound documents with a malware scan (the scanner port is bound by AddWorkMalwareScanner).
        services.AddScoped<InboundService>();
        services.AddCommandAuditor<SubmitInbound, InboundDocumentSubmitResponse, SubmitInboundAuditor>();
        services.AddCommand<SubmitInbound, InboundDocumentSubmitResponse, SubmitInboundHandler>(CommandDescriptor.For("wrk.InboundDocument.submit"));
        services.AddCommandAuditor<VerifyInbound, InboundDocumentVerifyResponse, VerifyInboundAuditor>();
        services.AddCommand<VerifyInbound, InboundDocumentVerifyResponse, VerifyInboundHandler>(CommandDescriptor.For("wrk.InboundDocument.verify"));
        services.AddCommandAuditor<SplitInbound, InboundDocumentSplitResponse, SplitInboundAuditor>();
        services.AddCommand<SplitInbound, InboundDocumentSplitResponse, SplitInboundHandler>(CommandDescriptor.For("wrk.InboundDocument.split"));
        services.AddCommandAuditor<LinkInbound, InboundDocumentLinkResponse, LinkInboundAuditor>();
        services.AddCommand<LinkInbound, InboundDocumentLinkResponse, LinkInboundHandler>(CommandDescriptor.For("wrk.InboundDocument.link"));
        services.AddCommandAuditor<RelinkInbound, InboundDocumentRelinkResponse, RelinkInboundAuditor>();
        services.AddCommand<RelinkInbound, InboundDocumentRelinkResponse, RelinkInboundHandler>(CommandDescriptor.For("wrk.InboundDocument.relink"));
        services.AddCommandAuditor<RejectInbound, InboundDocumentRejectResponse, RejectInboundAuditor>();
        services.AddCommand<RejectInbound, InboundDocumentRejectResponse, RejectInboundHandler>(CommandDescriptor.For("wrk.InboundDocument.reject"));
        services.AddCommandAuditor<RedactInbound, InboundDocumentRedactResponse, RedactInboundAuditor>();
        services.AddCommand<RedactInbound, InboundDocumentRedactResponse, RedactInboundHandler>(CommandDescriptor.For("wrk.InboundDocument.redact"));
        services.AddCommandAuditor<ReprocessInbound, InboundDocumentReprocessResponse, ReprocessInboundAuditor>();
        services.AddCommand<ReprocessInbound, InboundDocumentReprocessResponse, ReprocessInboundHandler>(CommandDescriptor.For("wrk.InboundDocument.reprocess"));
        services.AddCommandAuditor<ExportInbound, InboundDocumentExportResponse, ExportInboundAuditor>();
        services.AddCommand<ExportInbound, InboundDocumentExportResponse, ExportInboundHandler>(CommandDescriptor.For("wrk.InboundDocument.export"));

        // BO-WRK-14: desktop, global search over the module read ports, palette and recent items.
        services.AddScoped<GlobalSearchService>();
        services.AddScoped<PaletteService>();
        services.AddScoped<RecentItemService>();
        services.AddScoped<DesktopService>();
        services.AddSingleton<PaletteRegistry>();
        services.AddGlobalSearchSource<NoteGlobalSearchSource>();
        services.AddGlobalSearchSource<ActivityGlobalSearchSource>();
        services.AddScoped<IWorkCommandRegistryService, WorkCommandRegistryService>();
        // TODO(hardening): each module should register its own navigation entries with AddPaletteCommands; Work lists the main areas for now.
        services.AddPaletteCommands(
            new PaletteCommand("home", ModuleCode.WRK, "Desktop", "/", null, Keywords: ["home", "αρχική"]),
            new PaletteCommand("work.inbox", ModuleCode.WRK, "Work inbox", "/work", "wrk.Activity.list", Keywords: ["tasks", "εργασίες"]),
            new PaletteCommand("pty.parties", ModuleCode.PTY, "Parties", "/parties", "pty.Party.search", Keywords: ["customers", "πελάτες"]),
            new PaletteCommand("pol.policies", ModuleCode.POL, "Policies", "/policies", "pol.Policy.search", Keywords: ["συμβόλαια"]),
            new PaletteCommand("uw.underwriting", ModuleCode.UW, "Underwriting", "/underwriting", "pol.Job.list", Keywords: ["quotes", "προσφορές"]),
            new PaletteCommand("clm.claims", ModuleCode.CLM, "Claims", "/claims", "clm.Claim.search", Keywords: ["αποζημιώσεις"]),
            new PaletteCommand("doc.documents", ModuleCode.DOC, "Documents", "/documents", "doc.Document.search", Keywords: ["έγγραφα"]));

        // D-SL5-10: a pack rollback gets a review activity in the rollback queue.
        services.AddEventHandler<PackRolledBackV1, PackRolledBackReviewHandler>(
            EventDescriptor.From(PackRolledBackV1.Descriptor), PackRolledBackReviewHandler.Name, ModuleCode.WRK);

        // BO-WRK-04: an escalated complaint and a rejected fiscal document each get one follow-up activity.
        services.AddEventHandler<ComplaintEscalatedV1, ComplaintEscalatedHandler>(
            EventDescriptor.From(ComplaintEscalatedV1.Descriptor), ComplaintEscalatedHandler.Name, ModuleCode.WRK);
        services.AddEventHandler<FiscalDocRejectedV1, FiscalDocRejectedHandler>(
            EventDescriptor.From(FiscalDocRejectedV1.Descriptor), FiscalDocRejectedHandler.Name, ModuleCode.WRK);

        // SLABreached: the sweep marks and publishes once per activity (worker role only).
        services.AddOptions<WorkOptions>().Bind(configuration.GetSection(WorkOptions.Section));
        services.AddSingleton<SlaSweepRunner>();
        services.AddSingleton<SlaCalendars>();
        if (string.Equals(configuration["APP_ROLE"], "worker", StringComparison.OrdinalIgnoreCase))
        {
            services.AddHostedService<SlaSweeper>();
        }

        services.AddErrorDefinitions(WorkErrors.Definitions);
        return services;
    }
}
