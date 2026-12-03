using CoreIns.Modules.Migration.Contracts.Spi;
using CoreIns.Modules.Migration.Services.Dsar;
using CoreIns.SharedKernel.Dsar;
using CoreIns.Modules.Billing.Contracts.Events;
using CoreIns.Modules.Migration.Authority;
using CoreIns.Modules.Migration.Commands;
using CoreIns.Modules.Migration.Contracts;
using CoreIns.Modules.Migration.Domain;
using CoreIns.Modules.Migration.Persistence;
using CoreIns.Modules.Migration.Services;
using CoreIns.Modules.Migration.Services.Reconciliation;
using CoreIns.Modules.Migration.Services.SignOff;
using CoreIns.Modules.Migration.Services.Mapping;
using CoreIns.Modules.Migration.Services.Waves;
using CoreIns.Modules.Migration.Services.Coexistence;
using CoreIns.Modules.Migration.Services.Handover;
using CoreIns.Modules.Migration.Services.Archive;
using CoreIns.Modules.Migration.Services.Decommission;
using CoreIns.Modules.Migration.Services.Cutover;
using CoreIns.Modules.Migration.Services.Quality;
using CoreIns.Modules.Migration.Services.Staging;
using CoreIns.Platform;
using CoreIns.Platform.Approvals;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Events;
using CoreIns.Platform.Persistence;
using CoreIns.SharedKernel.Identifiers;
using FluentValidation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Modules.Migration;

/// <summary>
/// Composition entry point of the Migration module (PRD-16). SL6-MIG-FRAME builds the framework: xref registry, batches with
/// dry run and idempotent import through <c>IMigrationImporter</c>, maker-checker approval of the real run, reverse through
/// <c>IMigrationReverser</c> and coexistence routing. Modules register their importer and reverser as scoped services.
/// </summary>
public static class MigrationModule
{
    /// <summary>PostgreSQL schema owned by this module. No other module reads it.</summary>
    public const string Schema = "mig";

    /// <summary>All PostgreSQL schemas owned by this module, created by the migrate job.</summary>
    public static IReadOnlyList<string> Schemas { get; } = [Schema];

    /// <summary>The module database for the migrate job: SELECT, INSERT, UPDATE for the app role (no DELETE).</summary>
    public static IReadOnlyList<ModuleDatabaseDefinition> Databases { get; } =
        [ModuleDbContextRegistration.Define<MigrationDbContext>(ModuleCode.MIG, Schema)];

    /// <summary>Registers the module's services.</summary>
    public static IServiceCollection AddMigrationModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddModuleDbContext<MigrationDbContext>(Schema);
        services.AddSingleton<IDsarParticipant, MigrationDsarParticipant>();
        services.AddMigrationAuthorityTypes();
        services.AddOwnerDecidedApprovalType(BatchApproval.Type);
        services.AddOwnerDecidedApprovalType(SignOffApproval.Type);
        services.AddOwnerDecidedApprovalType(MappingApproval.Type);
        services.AddScoped<BatchRunner>();
        services.AddScoped<IMigrationImporter, PlatformMigrationImporter>();
        services.AddOptions<MigrationBatchOptions>().Bind(configuration.GetSection(MigrationBatchOptions.Section));
        services.AddScoped<BatchProcessor>();
        services.AddSingleton<BatchWorkerRunner>();
        if (string.Equals(configuration["APP_ROLE"], "worker", StringComparison.OrdinalIgnoreCase))
        {
            services.AddHostedService<BatchWorker>();
        }

        services.AddScoped<MigrationReader>();
        services.AddScoped<MigrationArchiveReader>();

        services.AddScoped<IValidator<CreateBatch>, CreateBatchValidator>();
        services.AddCommand<CreateBatch, BatchResponse, CreateBatchHandler>(CommandDescriptor.For("mig.Batch.create"));
        services.AddCommand<StartBatch, BatchResponse, StartBatchHandler>(CommandDescriptor.For("mig.Batch.start"));
        services.AddCommand<ApproveBatch, BatchResponse, ApproveBatchHandler>(CommandDescriptor.For("mig.Batch.approve"));
        services.AddCommand<PauseBatch, BatchResponse, PauseBatchHandler>(CommandDescriptor.For("mig.Batch.pause"));
        services.AddCommand<ResumeBatch, BatchResponse, PauseBatchHandler>(CommandDescriptor.For("mig.Batch.resume"));
        services.AddCommand<ReverseBatch, BatchResponse, ReverseBatchHandler>(CommandDescriptor.For("mig.Batch.reverse"));
        services.AddScoped<IValidator<RegisterXref>, RegisterXrefValidator>();
        services.AddCommand<RegisterXref, XrefView, RegisterXrefHandler>(CommandDescriptor.For("mig.Xref.register"));
        services.AddScoped<IValidator<OverrideRouting>, OverrideRoutingValidator>();
        services.AddCommand<OverrideRouting, RoutingView, OverrideRoutingHandler>(CommandDescriptor.For("mig.Routing.override"));

        services.AddCommand<RedriveBatch, BatchResponse, RedriveBatchHandler>(CommandDescriptor.For("mig.Batch.redrive"));
        services.AddCommand<CheckConformance, ConformanceResponse, CheckConformanceHandler>(CommandDescriptor.For("mig.ImportContract.conformance"));
        services.AddCommand<EnquiryGet, EnquiryResponse, EnquiryGetHandler>(CommandDescriptor.For("mig.Enquiry.get") with { Idempotent = false });
        services.AddCommandAuditor<EnquiryGet, EnquiryResponse, EnquiryGetAuditor>();
        services.AddCommand<ArchiveSubjectExportCommand, ArchiveDsarResponse, ArchiveDsarHandler>(CommandDescriptor.For("mig.Archive.subjectExport") with { Idempotent = false });
        services.AddCommand<ArchiveRectificationNoteCommand, ArchiveDsarResponse, ArchiveDsarHandler>(CommandDescriptor.For("mig.Archive.rectificationNote"));
        services.AddCommand<ArchiveRestrictCommand, ArchiveDsarResponse, ArchiveDsarHandler>(CommandDescriptor.For("mig.Archive.restrict"));
        services.AddCommand<ArchiveEraseCommand, ArchiveDsarResponse, ArchiveDsarHandler>(CommandDescriptor.For("mig.Archive.erase") with { SupportsDryRun = true });

        services.AddScoped<ReconciliationService>();
        services.AddCommand<LoadControlTotals, ReconLoadView, LoadControlTotalsHandler>(CommandDescriptor.For("mig.Recon.loadControlTotals"));
        services.AddCommand<RunReconciliation, ReconReportView, RunReconciliationHandler>(CommandDescriptor.For("mig.Recon.run"));

        services.AddScoped<SignOffService>();
        services.AddCommand<WaiveVariances, SignOffWaiveView, WaiveVariancesHandler>(CommandDescriptor.For("mig.Signoff.waive"));
        services.AddCommand<RequestSignOff, SignOffStatusView, RequestSignOffHandler>(CommandDescriptor.For("mig.Signoff.request"));
        services.AddCommand<ApproveSignOff, SignOffStatusView, SignOffDecisionHandler>(CommandDescriptor.For("mig.Signoff.approve"));
        services.AddCommand<RejectSignOff, SignOffStatusView, SignOffDecisionHandler>(CommandDescriptor.For("mig.Signoff.reject"));

        services.AddScoped<LegacyStaging>();
        services.AddCommand<LoadStaging, StagingSnapshotView, LoadStagingHandler>(CommandDescriptor.For("mig.Staging.load"));

        services.AddScoped<DataQualityService>();
        services.AddCommand<RunProfile, DqRunView, RunProfileHandler>(CommandDescriptor.For("mig.Profile.run"));
        services.AddCommand<WaiveFinding, DqWaiverView, WaiveFindingHandler>(CommandDescriptor.For("mig.Dq.waive"));

        services.AddScoped<MappingService>();
        services.AddCommand<CreateMappingSpec, MappingSpecView, CreateMappingSpecHandler>(CommandDescriptor.For("mig.Mapping.create"));
        services.AddCommand<PublishMappingSpec, MappingSpecView, PublishMappingSpecHandler>(CommandDescriptor.For("mig.Mapping.publish"));

        services.AddScoped<RoutingPeriods>();
        services.AddScoped<WaveConversion>();
        services.AddScoped<WaveService>();
        services.AddCommand<PlanWave, WaveView, WaveCommandHandler>(CommandDescriptor.For("mig.Wave.plan"));
        services.AddCommand<ConvertWave, WaveView, WaveCommandHandler>(CommandDescriptor.For("mig.Wave.convert"));
        services.AddCommand<AdjustWave, WaveView, WaveCommandHandler>(CommandDescriptor.For("mig.Wave.adjust"));
        services.AddCommand<CloseWave, WaveView, WaveCommandHandler>(CommandDescriptor.For("mig.Wave.close"));

        services.AddScoped<CutoverService>();
        services.AddCommand<PlanCutover, CutoverPlanView, CutoverCommandHandler>(CommandDescriptor.For("mig.Cutover.plan"));
        services.AddCommand<StartCutoverStep, CutoverPlanView, CutoverCommandHandler>(CommandDescriptor.For("mig.Cutover.startStep"));
        services.AddCommand<CompleteCutoverStep, CutoverPlanView, CutoverCommandHandler>(CommandDescriptor.For("mig.Cutover.completeStep"));
        services.AddCommand<RollbackCutover, CutoverPlanView, CutoverCommandHandler>(CommandDescriptor.For("mig.Cutover.rollback"));

        services.AddScoped<PaymentRerouting>();
        services.AddCommand<HandoffMisdirectedPayments, HandoffView, MisdirectedPaymentCommandHandler>(CommandDescriptor.For("mig.MisdirectedPayment.handoff"));
        services.AddCommand<AcknowledgeMisdirectedPayment, MisdirectedPaymentView, MisdirectedPaymentCommandHandler>(CommandDescriptor.For("mig.MisdirectedPayment.acknowledge"));
        services.AddEventHandler<PaymentReceivedV1, PaymentReceivedRerouteHandler>(EventDescriptor.From(PaymentReceivedV1.Descriptor), PaymentReceivedRerouteHandler.Name, ModuleCode.MIG);

        services.AddScoped<HandoverService>();
        services.AddCommand<RegisterHandoverUnit, HandoverUnitView, HandoverCommandHandler>(CommandDescriptor.For("mig.Handover.register"));
        services.AddCommand<HandoffHandoverUnits, HandoverFileView, HandoverCommandHandler>(CommandDescriptor.For("mig.Handover.handoff"));
        services.AddCommand<ConfirmHandoverUnit, HandoverUnitView, HandoverCommandHandler>(CommandDescriptor.For("mig.Handover.confirm"));

        services.AddScoped<ArchiveLoader>();
        services.AddScoped<ArchiveNotes>();
        services.AddCommand<LoadArchive, ArchiveLoadView, ArchiveLoadHandler>(CommandDescriptor.For("mig.Archive.load"));
        services.AddCommand<VerifyArchive, ArchiveVerifyView, ArchiveLoadHandler>(CommandDescriptor.For("mig.Archive.verify"));

        services.AddScoped<DecommissionService>();
        services.AddCommand<AttestDecommission, DecommissionChecklistView, DecommissionCommandHandler>(CommandDescriptor.For("mig.Decommission.attest"));
        services.AddCommand<ConfirmDecommission, DecommissionChecklistView, DecommissionCommandHandler>(CommandDescriptor.For("mig.Decommission.confirm"));

        services.AddScoped<IMigrationXrefService, MigrationXrefService>();
        services.AddScoped<IMigrationRoutingService, MigrationRoutingService>();

        services.AddErrorDefinitions(MigrationErrors.Definitions);
        return services;
    }
}
