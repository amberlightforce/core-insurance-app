using CoreIns.Modules.Claims.Contracts.Events;
using CoreIns.Modules.Migration.Contracts.Spi;
using CoreIns.Modules.Policy.Contracts.Events;
using CoreIns.Modules.Reinsurance.Accounting;
using CoreIns.Modules.Reinsurance.Cession;
using CoreIns.Modules.Reinsurance.Authority;
using CoreIns.Modules.Reinsurance.Intake;
using CoreIns.Modules.Reinsurance.Recovery;
using CoreIns.Modules.Reinsurance.Contracts;
using CoreIns.Modules.Reinsurance.Contracts.Api;
using CoreIns.Modules.Reinsurance.Persistence;
using CoreIns.Modules.Reinsurance.Registry;
using CoreIns.Platform;
using CoreIns.Platform.Approvals;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Events;
using CoreIns.Platform.Persistence;
using CoreIns.SharedKernel.Identifiers;
using FluentValidation;
using Hangfire;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CoreIns.Modules.Reinsurance;

/// <summary>
/// Composition entry point of the Reinsurance module (PRD-08 Reinsurance). The Host calls <see cref="AddReinsuranceModule"/>;
/// the migrate job applies <see cref="Databases"/>. SL4-RI-REGISTRY builds the module foundation and the XoL treaty
/// registry: contract, version, section, layer, clause and participation, the Draft → Submitted → Approved → Active →
/// Expired lifecycle with a maker-checker approval through PLT bound to the content hash, activation and expiry at the
/// period boundaries (Athens), and the registry queries. PTY is reached only through its generated contract (D-ARC-16).
/// </summary>
public static class ReinsuranceModule
{
    /// <summary>PostgreSQL schema owned by this module. No other module reads it.</summary>
    public const string Schema = "ri";

    /// <summary>The gapless numbering series of reinsurance contracts per legal entity (REQ-RI-030); configured in <c>Platform:Numbering:Schemes</c>.</summary>
    public const string ContractSeries = "RI_CONTRACT";

    /// <summary>All PostgreSQL schemas owned by this module, created by the migrate job.</summary>
    public static IReadOnlyList<string> Schemas { get; } = [Schema];

    /// <summary>
    /// The module database for the migrate job. Least privilege per table: the contract header and the version move
    /// (SELECT, INSERT, UPDATE; triggers freeze identity and an approved version); the section, layer, clause and
    /// participation rows are append-only (SELECT, INSERT). Nothing gets DELETE (REQ-RI-065).
    /// </summary>
    public static IReadOnlyList<ModuleDatabaseDefinition> Databases { get; } =
    [
        new(
            ModuleCode.RI,
            Schema,
            connectionString => ModuleDbContextRegistration.CreateForMigration<ReinsuranceDbContext>(connectionString, Schema),
            appRole =>
            [
                $"REVOKE ALL ON ALL TABLES IN SCHEMA {Schema} FROM {appRole}",
                $"GRANT SELECT, INSERT, UPDATE ON {Schema}.contract, {Schema}.contract_version TO {appRole}",
                $"GRANT SELECT, INSERT, UPDATE ON {Schema}.dsar_restriction TO {appRole}",
                $"GRANT SELECT, INSERT ON {Schema}.section, {Schema}.layer, {Schema}.clause, {Schema}.participation TO {appRole}",
                // SL4-RI-RECOVERY: the claim view moves; the recovery rows, their batch and the exception log are sealed (SELECT, INSERT only).
                $"GRANT SELECT, INSERT, UPDATE ON {Schema}.claim_view, {Schema}.claim_exposure, {Schema}.claim_amount TO {appRole}",
                $"GRANT SELECT, INSERT ON {Schema}.claim_event, {Schema}.recovery_batch, {Schema}.recovery, {Schema}.intake_exception TO {appRole}",
                // SL6-RI-CESSION-DELTA: the premium ledger, cession rows, exception log and tracker are sealed (SELECT, INSERT only).
                $"GRANT SELECT, INSERT ON {Schema}.premium_delta, {Schema}.cession, {Schema}.cession_exception, {Schema}.tracker TO {appRole}",
                $"GRANT SELECT, INSERT, UPDATE ON {Schema}.cession_treaty TO {appRole}",
                $"GRANT SELECT, INSERT, UPDATE ON {Schema}.cession_exception_state TO {appRole}",
                // BO-RI-10: premium accounting rows are append-only (SELECT, INSERT only).
                $"GRANT SELECT, INSERT ON {Schema}.deposit_schedule, {Schema}.adjustment, {Schema}.commission, {Schema}.accounting_decision TO {appRole}",
                // BO-RI-08: occurrences (a link is stamped when unlinked) and the sealed manual adjustments.
                $"GRANT SELECT, INSERT, UPDATE ON {Schema}.occurrence, {Schema}.occurrence_claim TO {appRole}",
                $"GRANT SELECT, INSERT ON {Schema}.recovery_adjustment TO {appRole}",
                // BO-RI-11: the technical account is append-only (SELECT, INSERT only).
                $"GRANT SELECT, INSERT ON {Schema}.account_item TO {appRole}",
                // BO-RI-14: statements move through their workflow (UPDATE; the content is sealed by a trigger), their lines are append-only.
                $"GRANT SELECT, INSERT, UPDATE ON {Schema}.statement TO {appRole}",
                $"GRANT SELECT, INSERT ON {Schema}.statement_line TO {appRole}",
                // BO-RI-15: a cash call moves through its workflow and its lines count what was received (UPDATE; the call is sealed by a trigger), receipts are append-only.
                $"GRANT SELECT, INSERT, UPDATE ON {Schema}.cash_call, {Schema}.cash_call_line TO {appRole}",
                $"GRANT SELECT, INSERT ON {Schema}.cash_call_receipt TO {appRole}",
                // BO-RI-16: a settlement moves through approval and release (UPDATE; the net is sealed by a trigger, rows are never deleted).
                $"GRANT SELECT, INSERT, UPDATE ON {Schema}.settlement TO {appRole}",
                // BO-RI-01: programmes and their versions move (UPDATE; a trigger seals identity and, past DRAFT, the content); the layers of a Draft are replaced (DELETE, guarded).
                $"GRANT SELECT, INSERT, UPDATE ON {Schema}.programme, {Schema}.programme_version TO {appRole}",
                $"GRANT SELECT, INSERT, DELETE ON {Schema}.programme_layer TO {appRole}",
                // BO-RI-05: security rule sets and line table versions are append-only (SELECT, INSERT only).
                $"GRANT SELECT, INSERT ON {Schema}.security_rule, {Schema}.line_table TO {appRole}",
            ]),
    ];

    /// <summary>Registers the module's services: DbContext, commands, queries, in-process contract, scanner, error definitions.</summary>
    public static IServiceCollection AddReinsuranceModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddReinsuranceAuthorityTypes();

        services.AddOptions<ReinsuranceOptions>().Bind(configuration.GetSection(ReinsuranceOptions.Section)).ValidateDataAnnotations().ValidateOnStart();
        services.AddModuleDbContext<ReinsuranceDbContext>(Schema);
        services.AddSingleton<CoreIns.SharedKernel.Dsar.IDsarParticipant, CoreIns.Modules.Reinsurance.Services.Dsar.ReinsuranceDsarParticipant>();

        services.AddScoped<PartyDirectory>();
        services.AddScoped<ContractLifecycleService>();
        services.AddScoped<ContractReader>();
        services.AddScoped<CoreIns.Modules.Reinsurance.Cession.RiReadModels>();

        services.AddScoped<IValidator<CreateContract>, CreateContractValidator>();
        services.AddCommandAuditor<CreateContract, ContractCreateResponse, CreateContractAuditor>();
        services.AddCommand<CreateContract, ContractCreateResponse, CreateContractHandler>(
            CommandDescriptor.For("ri.Contract.create") with { SupportsDryRun = true });
        services.AddScoped<IValidator<UpdateContract>, UpdateContractValidator>();
        services.AddCommandAuditor<UpdateContract, ContractUpdateResponse, UpdateContractAuditor>();
        services.AddCommand<UpdateContract, ContractUpdateResponse, UpdateContractHandler>(
            CommandDescriptor.For("ri.Contract.update") with { SupportsDryRun = true });
        services.AddScoped<IValidator<SubmitContract>, SubmitContractValidator>();
        services.AddCommandAuditor<SubmitContract, ContractSubmitResponse, SubmitContractAuditor>();
        services.AddCommand<SubmitContract, ContractSubmitResponse, SubmitContractHandler>(
            CommandDescriptor.For("ri.Contract.submit") with { SupportsDryRun = true });
        services.AddScoped<IValidator<ApproveContract>, ApproveContractValidator>();
        services.AddCommandAuditor<ApproveContract, ContractApproveResponse, ApproveContractAuditor>();
        services.AddCommand<ApproveContract, ContractApproveResponse, ApproveContractHandler>(
            CommandDescriptor.For("ri.Contract.approve") with { SupportsDryRun = true });
        services.AddScoped<IValidator<EndorseContract>, EndorseContractValidator>();
        services.AddCommandAuditor<EndorseContract, ContractEndorseResponse, EndorseContractAuditor>();
        services.AddCommand<EndorseContract, ContractEndorseResponse, EndorseContractHandler>(
            CommandDescriptor.For("ri.Contract.endorse") with { SupportsDryRun = true });
        services.AddScoped<IValidator<ApproveEndorsement>, ApproveEndorsementValidator>();
        services.AddCommandAuditor<ApproveEndorsement, ContractApproveEndorsementResponse, ApproveEndorsementAuditor>();
        services.AddCommand<ApproveEndorsement, ContractApproveEndorsementResponse, ApproveEndorsementHandler>(
            CommandDescriptor.For("ri.Contract.approveEndorsement") with { SupportsDryRun = true });
        services.AddScoped<ContractVersionQuery>();

        // BO-RI-01: the programme aggregate (create, update, renew); reads through ProgrammeReader.
        services.AddScoped<ProgrammeReader>();
        services.AddScoped<IValidator<CreateProgramme>, CreateProgrammeValidator>();
        services.AddCommandAuditor<CreateProgramme, ProgrammeCreateResponse, CreateProgrammeAuditor>();
        services.AddCommand<CreateProgramme, ProgrammeCreateResponse, CreateProgrammeHandler>(CommandDescriptor.For("ri.Programme.create"));
        services.AddScoped<IValidator<UpdateProgramme>, UpdateProgrammeValidator>();
        services.AddCommandAuditor<UpdateProgramme, ProgrammeUpdateResponse, UpdateProgrammeAuditor>();
        services.AddCommand<UpdateProgramme, ProgrammeUpdateResponse, UpdateProgrammeHandler>(CommandDescriptor.For("ri.Programme.update"));
        services.AddScoped<IValidator<RenewProgramme>, RenewProgrammeValidator>();
        services.AddCommandAuditor<RenewProgramme, ProgrammeRenewResponse, RenewProgrammeAuditor>();
        services.AddCommand<RenewProgramme, ProgrammeRenewResponse, RenewProgrammeHandler>(
            CommandDescriptor.For("ri.Programme.renew") with { SupportsDryRun = true });
        // BO-RI-02: programme approval (maker-checker through PLT, RI.PROGRAMME_APPROVE).
        services.AddScoped<ProgrammeApprovals>();
        services.AddScoped<IValidator<SubmitProgramme>, SubmitProgrammeValidator>();
        services.AddCommandAuditor<SubmitProgramme, ProgrammeSubmitResponse, SubmitProgrammeAuditor>();
        services.AddCommand<SubmitProgramme, ProgrammeSubmitResponse, SubmitProgrammeHandler>(
            CommandDescriptor.For("ri.Programme.submit") with { SupportsDryRun = true });
        services.AddScoped<IValidator<ApproveProgramme>, ApproveProgrammeValidator>();
        services.AddCommandAuditor<ApproveProgramme, ProgrammeApproveResponse, ApproveProgrammeAuditor>();
        services.AddCommand<ApproveProgramme, ProgrammeApproveResponse, ApproveProgrammeHandler>(CommandDescriptor.For("ri.Programme.approve"));
        services.AddScoped<IValidator<ReturnProgramme>, ReturnProgrammeValidator>();
        services.AddCommandAuditor<ReturnProgramme, ProgrammeReturnResponse, ReturnProgrammeAuditor>();
        services.AddCommand<ReturnProgramme, ProgrammeReturnResponse, ReturnProgrammeHandler>(CommandDescriptor.For("ri.Programme.return"));

        // BO-RI-10: premium accounting (deposit schedules, adjustment premium, sliding-scale commission). Adjustments and commission are
        // decided by their own approve operations, never in the generic approvals inbox.
        services.AddOwnerDecidedApprovalType(AccountingApprovals.ApprovalType);
        services.AddScoped<AccountingApprovals>();
        services.AddScoped<DepositScheduleReader>();
        services.AddScoped<CommissionHistoryReader>();
        services.AddScoped<IValidator<RescheduleDeposit>, RescheduleDepositValidator>();
        services.AddCommandAuditor<RescheduleDeposit, DepositScheduleRescheduleResponse, RescheduleDepositAuditor>();
        services.AddCommand<RescheduleDeposit, DepositScheduleRescheduleResponse, RescheduleDepositHandler>(
            CommandDescriptor.For("ri.DepositSchedule.reschedule") with { SupportsDryRun = true });
        services.AddScoped<IValidator<CalculateAdjustment>, CalculateAdjustmentValidator>();
        services.AddCommandAuditor<CalculateAdjustment, AdjustmentCalculateResponse, CalculateAdjustmentAuditor>();
        services.AddCommand<CalculateAdjustment, AdjustmentCalculateResponse, CalculateAdjustmentHandler>(
            CommandDescriptor.For("ri.Adjustment.calculate") with { SupportsDryRun = true });
        services.AddScoped<IValidator<ApproveAdjustment>, ApproveAdjustmentValidator>();
        services.AddCommandAuditor<ApproveAdjustment, AdjustmentApproveResponse, ApproveAdjustmentAuditor>();
        services.AddCommand<ApproveAdjustment, AdjustmentApproveResponse, ApproveAdjustmentHandler>(
            CommandDescriptor.For("ri.Adjustment.approve") with { SupportsDryRun = true });
        services.AddScoped<IValidator<AdjustCommission>, AdjustCommissionValidator>();
        services.AddCommandAuditor<AdjustCommission, CommissionAdjustResponse, AdjustCommissionAuditor>();
        services.AddCommand<AdjustCommission, CommissionAdjustResponse, AdjustCommissionHandler>(
            CommandDescriptor.For("ri.Commission.adjust") with { SupportsDryRun = true });
        services.AddScoped<IValidator<ApproveCommission>, ApproveCommissionValidator>();
        services.AddCommandAuditor<ApproveCommission, CommissionApproveResponse, ApproveCommissionAuditor>();
        services.AddCommand<ApproveCommission, CommissionApproveResponse, ApproveCommissionHandler>(
            CommandDescriptor.For("ri.Commission.approve") with { SupportsDryRun = true });

        // BO-RI-11: the technical account (items, balances; append-only, reversals instead of edits).
        services.AddScoped<AccountItemReader>();
        services.AddScoped<IValidator<GenerateItems>, GenerateItemsValidator>();
        services.AddCommandAuditor<GenerateItems, ItemGenerateResponse, GenerateItemsAuditor>();
        services.AddCommand<GenerateItems, ItemGenerateResponse, GenerateItemsHandler>(CommandDescriptor.For("ri.Item.generate"));
        services.AddScoped<IValidator<ReverseItem>, ReverseItemValidator>();
        services.AddCommandAuditor<ReverseItem, ItemReverseResponse, ReverseItemAuditor>();
        services.AddCommand<ReverseItem, ItemReverseResponse, ReverseItemHandler>(CommandDescriptor.For("ri.Item.reverse"));

        // BO-RI-14: reinsurer statements (sealed content, maker-checker, answer, reissue as a new version).
        services.AddScoped<IValidator<GenerateStatement>, GenerateStatementValidator>();
        services.AddCommandAuditor<GenerateStatement, StatementGenerateResponse, GenerateStatementAuditor>();
        services.AddCommand<GenerateStatement, StatementGenerateResponse, GenerateStatementHandler>(CommandDescriptor.For("ri.Statement.generate"));
        services.AddScoped<IValidator<SubmitStatement>, SubmitStatementValidator>();
        services.AddCommandAuditor<SubmitStatement, StatementSubmitResponse, SubmitStatementAuditor>();
        services.AddCommand<SubmitStatement, StatementSubmitResponse, SubmitStatementHandler>(CommandDescriptor.For("ri.Statement.submit"));
        services.AddScoped<IValidator<ApproveStatement>, ApproveStatementValidator>();
        services.AddCommandAuditor<ApproveStatement, StatementApproveResponse, ApproveStatementAuditor>();
        services.AddCommand<ApproveStatement, StatementApproveResponse, ApproveStatementHandler>(CommandDescriptor.For("ri.Statement.approve"));
        services.AddScoped<IValidator<IssueStatement>, IssueStatementValidator>();
        services.AddCommandAuditor<IssueStatement, StatementIssueResponse, IssueStatementAuditor>();
        services.AddCommand<IssueStatement, StatementIssueResponse, IssueStatementHandler>(CommandDescriptor.For("ri.Statement.issue"));
        services.AddScoped<IValidator<RecordStatementResponse>, RecordStatementResponseValidator>();
        services.AddCommandAuditor<RecordStatementResponse, StatementRecordResponseResponse, RecordStatementResponseAuditor>();
        services.AddCommand<RecordStatementResponse, StatementRecordResponseResponse, RecordStatementResponseHandler>(CommandDescriptor.For("ri.Statement.recordResponse"));
        services.AddScoped<IValidator<ReissueStatement>, ReissueStatementValidator>();
        services.AddCommandAuditor<ReissueStatement, StatementReissueResponse, ReissueStatementAuditor>();
        services.AddCommand<ReissueStatement, StatementReissueResponse, ReissueStatementHandler>(CommandDescriptor.For("ri.Statement.reissue"));

        // BO-RI-15: cash calls (raised above the threshold, sent, settled by receipts, cancelled under maker-checker).
        services.AddScoped<CashCallReader>();
        services.AddScoped<IValidator<RaiseCashCall>, RaiseCashCallValidator>();
        services.AddCommandAuditor<RaiseCashCall, CashCallRaiseResponse, RaiseCashCallAuditor>();
        services.AddCommand<RaiseCashCall, CashCallRaiseResponse, RaiseCashCallHandler>(CommandDescriptor.For("ri.CashCall.raise"));
        services.AddScoped<IValidator<IssueCashCall>, IssueCashCallValidator>();
        services.AddCommandAuditor<IssueCashCall, CashCallIssueResponse, IssueCashCallAuditor>();
        services.AddCommand<IssueCashCall, CashCallIssueResponse, IssueCashCallHandler>(CommandDescriptor.For("ri.CashCall.issue"));
        services.AddScoped<IValidator<RecordCashCallReceipt>, RecordCashCallReceiptValidator>();
        services.AddCommandAuditor<RecordCashCallReceipt, CashCallRecordReceiptResponse, RecordCashCallReceiptAuditor>();
        services.AddCommand<RecordCashCallReceipt, CashCallRecordReceiptResponse, RecordCashCallReceiptHandler>(CommandDescriptor.For("ri.CashCall.recordReceipt"));
        services.AddScoped<IValidator<CancelCashCall>, CancelCashCallValidator>();
        services.AddCommandAuditor<CancelCashCall, CashCallCancelResponse, CancelCashCallAuditor>();
        services.AddCommand<CancelCashCall, CashCallCancelResponse, CancelCashCallHandler>(CommandDescriptor.For("ri.CashCall.cancel"));

        // BO-RI-05: panel changes (filed as endorsements), security rules and the line table.
        services.AddScoped<SecurityReader>();
        services.AddScoped<LineTableReader>();
        services.AddScoped<PanelEndorsement>();
        services.AddScoped<IValidator<AddParticipations>, AddParticipationsValidator>();
        services.AddCommandAuditor<AddParticipations, ParticipationAddResponse, AddParticipationsAuditor>();
        services.AddCommand<AddParticipations, ParticipationAddResponse, AddParticipationsHandler>(CommandDescriptor.For("ri.Participation.add") with { SupportsDryRun = true });
        services.AddScoped<IValidator<ReplaceParticipation>, ReplaceParticipationValidator>();
        services.AddCommandAuditor<ReplaceParticipation, ParticipationReplaceResponse, ReplaceParticipationAuditor>();
        services.AddCommand<ReplaceParticipation, ParticipationReplaceResponse, ReplaceParticipationHandler>(CommandDescriptor.For("ri.Participation.replace") with { SupportsDryRun = true });
        services.AddScoped<IValidator<SetSecurityRules>, SetSecurityRulesValidator>();
        services.AddCommandAuditor<SetSecurityRules, SecurityRulesSetResponse, SetSecurityRulesAuditor>();
        services.AddCommand<SetSecurityRules, SecurityRulesSetResponse, SetSecurityRulesHandler>(CommandDescriptor.For("ri.SecurityRules.set") with { SupportsDryRun = true });
        services.AddScoped<IValidator<SetLineTable>, SetLineTableValidator>();
        services.AddCommandAuditor<SetLineTable, LineTableSetResponse, SetLineTableAuditor>();
        services.AddCommand<SetLineTable, LineTableSetResponse, SetLineTableHandler>(CommandDescriptor.For("ri.LineTable.set") with { SupportsDryRun = true });

        // BO-RI-16: manual settlement (propose the net, approve under RI.SETTLEMENT, release or record off-system).
        services.AddScoped<SettlementReader>();
        services.AddScoped<IValidator<ProposeSettlement>, ProposeSettlementValidator>();
        services.AddCommandAuditor<ProposeSettlement, SettlementProposeResponse, ProposeSettlementAuditor>();
        services.AddCommand<ProposeSettlement, SettlementProposeResponse, ProposeSettlementHandler>(CommandDescriptor.For("ri.Settlement.propose"));
        services.AddScoped<IValidator<ApproveSettlement>, ApproveSettlementValidator>();
        services.AddCommandAuditor<ApproveSettlement, SettlementApproveResponse, ApproveSettlementAuditor>();
        services.AddCommand<ApproveSettlement, SettlementApproveResponse, ApproveSettlementHandler>(CommandDescriptor.For("ri.Settlement.approve"));
        services.AddScoped<IValidator<ReleaseSettlement>, ReleaseSettlementValidator>();
        services.AddCommandAuditor<ReleaseSettlement, SettlementReleaseResponse, ReleaseSettlementAuditor>();
        services.AddCommand<ReleaseSettlement, SettlementReleaseResponse, ReleaseSettlementHandler>(CommandDescriptor.For("ri.Settlement.release"));
        services.AddScoped<IValidator<RecordManualSettlement>, RecordManualSettlementValidator>();
        services.AddCommandAuditor<RecordManualSettlement, SettlementRecordManualResponse, RecordManualSettlementAuditor>();
        services.AddCommand<RecordManualSettlement, SettlementRecordManualResponse, RecordManualSettlementHandler>(CommandDescriptor.For("ri.Settlement.recordManual"));

        // The scanner's per-contract command (internal, no HTTP; exactly-once by the row lock and the state it finds).
        services.AddCommandAuditor<ApplyDueLifecycle, string, ApplyDueLifecycleAuditor>();
        services.AddCommand<ApplyDueLifecycle, string, ApplyDueLifecycleHandler>(
            CommandDescriptor.For("ri.Contract.applyDueLifecycle") with { RequiresIdempotencyKey = false, Idempotent = false });
        services.AddScoped<LifecycleScanner>();
        services.AddScoped<ReinsuranceLifecycleJob>();
        if (string.Equals(configuration["APP_ROLE"], "worker", StringComparison.OrdinalIgnoreCase))
        {
            services.AddHostedService<LifecycleJobRegistrar>();
        }

        // In-process contracts other modules call (D-ARC-16).
        services.AddScoped<IReinsuranceContractService, ReinsuranceContractService>();
        services.AddScoped<IReinsuranceRecoveryService, ReinsuranceRecoveryService>();

        // SL4-RI-RECOVERY: claim view (CLM event consumers), recovery booking and the recovery queries.
        services.AddScoped<RecoveryBooker>();
        services.AddScoped<RecoveryReader>();

        // BO-RI-08: full restatement, occurrences, manual adjustments and the aggregate tracker.
        services.AddScoped<AggregateTrackerReader>();
        services.AddScoped<IValidator<RecalculateRecoveries>, RecalculateRecoveriesValidator>();
        services.AddCommandAuditor<RecalculateRecoveries, RecoveryRecalculateResponse, RecalculateRecoveriesAuditor>();
        services.AddCommand<RecalculateRecoveries, RecoveryRecalculateResponse, RecalculateRecoveriesHandler>(CommandDescriptor.For("ri.Recovery.recalculate"));
        services.AddScoped<IValidator<LinkOccurrence>, LinkOccurrenceValidator>();
        services.AddCommandAuditor<LinkOccurrence, OccurrenceLinkResponse, LinkOccurrenceAuditor>();
        services.AddCommand<LinkOccurrence, OccurrenceLinkResponse, LinkOccurrenceHandler>(CommandDescriptor.For("ri.Occurrence.link") with { SupportsDryRun = true });
        services.AddScoped<IValidator<UnlinkOccurrence>, UnlinkOccurrenceValidator>();
        services.AddCommandAuditor<UnlinkOccurrence, OccurrenceUnlinkResponse, UnlinkOccurrenceAuditor>();
        services.AddCommand<UnlinkOccurrence, OccurrenceUnlinkResponse, UnlinkOccurrenceHandler>(CommandDescriptor.For("ri.Occurrence.unlink") with { SupportsDryRun = true });
        services.AddScoped<IValidator<AdjustRecovery>, AdjustRecoveryValidator>();
        services.AddCommandAuditor<AdjustRecovery, RecoveryAdjustResponse, AdjustRecoveryAuditor>();
        services.AddCommand<AdjustRecovery, RecoveryAdjustResponse, AdjustRecoveryHandler>(CommandDescriptor.For("ri.Recovery.adjust") with { SupportsDryRun = true });
        services.AddScoped<ClaimIntake>();
        services.AddEventHandler<ClaimReportedV1, ClaimReportedHandler>(EventDescriptor.From(ClaimReportedV1.Descriptor), ClaimReportedHandler.Name, ModuleCode.RI);
        services.AddEventHandler<ExposureCreatedV1, ExposureCreatedHandler>(EventDescriptor.From(ExposureCreatedV1.Descriptor), ExposureCreatedHandler.Name, ModuleCode.RI);
        services.AddEventHandler<ReserveChangedV1, ReserveChangedHandler>(EventDescriptor.From(ReserveChangedV1.Descriptor), ReserveChangedHandler.Name, ModuleCode.RI);
        services.AddEventHandler<PaymentIssuedV1, PaymentIssuedHandler>(EventDescriptor.From(PaymentIssuedV1.Descriptor), PaymentIssuedHandler.Name, ModuleCode.RI);
        services.AddEventHandler<PaymentVoidedV1, PaymentVoidedHandler>(EventDescriptor.From(PaymentVoidedV1.Descriptor), PaymentVoidedHandler.Name, ModuleCode.RI);
        services.AddEventHandler<RecoveryRecordedV1, RecoveryRecordedHandler>(EventDescriptor.From(RecoveryRecordedV1.Descriptor), RecoveryRecordedHandler.Name, ModuleCode.RI);
        services.AddEventHandler<ClaimClosedV1, ClaimClosedHandler>(EventDescriptor.From(ClaimClosedV1.Descriptor), ClaimClosedHandler.Name, ModuleCode.RI);
        services.AddEventHandler<ClaimReopenedV1, ClaimReopenedHandler>(EventDescriptor.From(ClaimReopenedV1.Descriptor), ClaimReopenedHandler.Name, ModuleCode.RI);

        // SL6-RI-CESSION-DELTA: premium cession (target minus booked) from POL premium delta sets; the opening-aggregate tracker.
        services.AddOptions<CessionOptions>().Bind(configuration.GetSection(CessionOptions.Section));
        services.AddScoped<Registry.CessionTreatyRegistry>();
        services.AddScoped<CessionIntake>();
        services.AddScoped<CessionPreviewService>();
        services.AddScoped<IValidator<RerunCession>, RerunCessionValidator>();
        services.AddCommandAuditor<RerunCession, CessionRerunResponse, RerunCessionAuditor>();
        services.AddCommand<RerunCession, CessionRerunResponse, RerunCessionHandler>(CommandDescriptor.For("ri.Cession.rerun") with { SupportsDryRun = true });
        services.AddScoped<IValidator<AssignCessionException>, AssignCessionExceptionValidator>();
        services.AddCommandAuditor<AssignCessionException, CessionExceptionAssignResponse, AssignCessionExceptionAuditor>();
        services.AddCommand<AssignCessionException, CessionExceptionAssignResponse, AssignCessionExceptionHandler>(CommandDescriptor.For("ri.CessionException.assign"));
        services.AddScoped<IValidator<ResolveCessionException>, ResolveCessionExceptionValidator>();
        services.AddCommandAuditor<ResolveCessionException, CessionExceptionResolveResponse, ResolveCessionExceptionAuditor>();
        services.AddCommand<ResolveCessionException, CessionExceptionResolveResponse, ResolveCessionExceptionHandler>(CommandDescriptor.For("ri.CessionException.resolve") with { SupportsDryRun = true });
        services.AddScoped<IValidator<RerunCessionException>, RerunCessionExceptionValidator>();
        services.AddCommandAuditor<RerunCessionException, CessionExceptionRerunResponse, RerunCessionExceptionAuditor>();
        services.AddCommand<RerunCessionException, CessionExceptionRerunResponse, RerunCessionExceptionHandler>(CommandDescriptor.For("ri.CessionException.rerun"));
        services.AddScoped<TrackerService>();
        services.AddScoped<IMigrationImporter, MigrationImport.ReinsuranceMigrationImporter>();
        services.AddScoped<CoreIns.Modules.Migration.Contracts.Spi.IMigrationConformanceSamples>(sp => CoreIns.Modules.Migration.Contracts.Spi.EmbeddedConformanceSamples.Load(typeof(ReinsuranceModule).Assembly, sp.GetRequiredService<CoreIns.Platform.Time.IClock>().Now.ToDateTimeOffset()));
        services.AddScoped<IMigrationReverser, MigrationImport.ReinsuranceMigrationReverser>();
        services.AddScoped<IMigrationReconciliationReader, MigrationImport.ReinsuranceMigrationReconciliationReader>();
        services.AddEventHandler<ChargeDeltaEmittedV1, ChargeDeltaCessionHandler>(EventDescriptor.From(ChargeDeltaEmittedV1.Descriptor), ChargeDeltaCessionHandler.Name, ModuleCode.RI);

        services.AddErrorDefinitions(Errors);
        return services;
    }

    /// <summary>Status, bilingual title and description of every RI-ERR code the module raises (RFC 9457, D-API-15).</summary>
    internal static ErrorDefinition[] Errors { get; } =
    [
        ErrorDefinition.For(ModuleCode.RI, "NOT-FOUND", 404, "Δεν βρέθηκε", "Not found")
            .Describe("Η σύμβαση δεν υπάρχει στη νομική σας οντότητα.", "The contract does not exist in your legal entity."),
        ErrorDefinition.For(ModuleCode.RI, "STALE", 409, "Η σύμβαση άλλαξε στο μεταξύ", "The contract changed meanwhile", retryable: true)
            .Describe("Κάποιος άλλος άλλαξε τη σύμβαση. Φορτώστε τη νεότερη έκδοση και επαναλάβετε.", "Someone else changed the contract. Load the newer version and try again."),
        ErrorDefinition.For(ModuleCode.RI, "STATE", 422, "Η ενέργεια δεν επιτρέπεται σε αυτή την κατάσταση", "The action is not allowed in this state")
            .Describe("Η κατάσταση της σύμβασης δεν επιτρέπει αυτή την ενέργεια.", "The contract's status does not allow this action."),
        ErrorDefinition.For(ModuleCode.RI, "SOD", 403, "Διαχωρισμός καθηκόντων", "Separation of duties")
            .Describe("Όποιος καταχώρισε, επεξεργάστηκε ή υπέβαλε τη σύμβαση δεν μπορεί να την εγκρίνει.", "Whoever entered, edited or submitted the contract cannot approve it."),
        ErrorDefinition.For(ModuleCode.RI, "SIGNED-LINES", 422, "Τα υπογεγραμμένα μερίδια δεν είναι έγκυρα", "The signed lines are not valid")
            .Describe("Το άθροισμα των υπογεγραμμένων μεριδίων πρέπει να ισούται με το τοποθετημένο ποσοστό, με ακριβώς έναν ηγέτη.", "Signed lines must add up to the placed share, with exactly one lead."),
        ErrorDefinition.For(ModuleCode.RI, "SECURITY", 422, "Παραβίαση κανόνων ασφάλειας αντασφαλιστών", "The panel breaches the security rules")
            .Describe("Ο αντασφαλιστής δεν πληροί το κατώτατο όριο αξιολόγησης ή υπερβαίνει το ανώτατο μερίδιο.", "The reinsurer is below the rating floor or over the maximum share."),
        ErrorDefinition.For(ModuleCode.RI, "OVERLAP", 422, "Επικαλυπτόμενες ζώνες", "The bands overlap")
            .Describe("Οι ζώνες του πίνακα γραμμών δεν πρέπει να επικαλύπτονται.", "The bands of a line table must not overlap."),
        ErrorDefinition.For(ModuleCode.RI, "REINSURER-ID", 422, "Μη έγκυρος αντασφαλιστής ή μεσίτης", "The reinsurer or broker is not valid")
            .Describe("Ο αντασφαλιστής και ο μεσίτης πρέπει να είναι ενεργά νομικά πρόσωπα του μητρώου μερών.", "The reinsurer and the broker must be usable organisation parties."),
        ErrorDefinition.For(ModuleCode.RI, "OCCURRENCE", 422, "Μη έγκυρη ομαδοποίηση συμβάντος", "The occurrence is not valid")
            .Describe("Οι απαιτήσεις πρέπει να ανήκουν στην ίδια σύμβαση και να μη συμμετέχουν σε άλλο συμβάν.", "The claims must fall under one contract and not belong to another occurrence."),
        ErrorDefinition.For(ModuleCode.RI, "AUTHORITY", 403, "Ανεπαρκής εξουσιοδότηση", "Not enough authority")
            .Describe("Δεν διαθέτετε εξουσιοδότηση για το ποσό της προσαρμογής.", "You do not hold the authority for the amount of the adjustment."),
        ErrorDefinition.For(ModuleCode.RI, "RECALCULATION-REFUSED", 422, "Ο επανυπολογισμός απορρίφθηκε", "The recalculation was refused")
            .Describe("Ο υπολογισμός δεν μπορεί να ολοκληρωθεί με τα τρέχοντα δεδομένα· δεν καταχωρήθηκε τίποτα.", "The calculation cannot complete on the current data; nothing was booked."),
        ErrorDefinition.For(ModuleCode.RI, "NOT-AVAILABLE", 501, "Η λειτουργία δεν είναι ακόμη διαθέσιμη", "The operation is not available yet")
            .Describe("Η λειτουργία ανήκει σε επόμενο πακέτο εργασιών.", "The operation belongs to a later work package."),
    ];
}

/// <summary>
/// Registers the recurring lifecycle scan with Hangfire when the process runs as the worker (D-ARC-04): activation at the
/// period start and expiry at the period end, every <see cref="ReinsuranceOptions.ScannerIntervalMinutes"/> minutes.
/// </summary>
internal sealed partial class LifecycleJobRegistrar(IRecurringJobManager jobs, IOptions<ReinsuranceOptions> options, ILogger<LifecycleJobRegistrar> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            var minutes = options.Value.ScannerIntervalMinutes;
            jobs.AddOrUpdate<ReinsuranceLifecycleJob>(
                ReinsuranceLifecycleJob.JobId, job => job.RunAsync(CancellationToken.None), $"*/{minutes} * * * *");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogRegistrationFailed(logger, ex);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Error, Message = "The reinsurance lifecycle job could not be registered with Hangfire.")]
    private static partial void LogRegistrationFailed(ILogger logger, Exception exception);
}
