using CoreIns.Platform.Search;
using CoreIns.Modules.Claims.MigrationImport;
using CoreIns.Modules.Claims.Services.Dsar;
using CoreIns.Modules.Claims.Authority;
using CoreIns.Modules.Migration.Contracts.Spi;
using CoreIns.Modules.Claims.Commands;
using CoreIns.Modules.Claims.Commands.Payments;
using CoreIns.Modules.Claims.Commands.FriendlySettlement;
using CoreIns.Modules.Claims.Api;
using CoreIns.Modules.Claims.Commands.Recoveries;
using CoreIns.Modules.Compliance.Contracts.Events;
using CoreIns.Modules.Claims.Contracts;
using CoreIns.Modules.Claims.Contracts.Api;
using CoreIns.Modules.Billing.Contracts.Events;
using CoreIns.Modules.Policy.Contracts.Events;
using CoreIns.Modules.Claims.Domain;
using CoreIns.Modules.Claims.Events;
using CoreIns.Modules.Claims.Persistence;
using CoreIns.Modules.Claims.Queries;
using CoreIns.Modules.Claims.Services;
using CoreIns.Modules.Claims.Services.Fraud;
using CoreIns.Platform;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Contracts.Events;
using CoreIns.Platform.Events;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Persistence;
using CoreIns.SharedKernel.Identifiers;
using FluentValidation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CoreIns.Modules.Claims;

/// <summary>
/// Composition entry point of the Claims module (PRD-07 Claims). The Host calls <see cref="AddClaimsModule"/>; the migrate
/// job applies <see cref="Databases"/>. SL2-CLM-CORE builds the claims reference vertical: FNOL (staff channel) with cover
/// verified on the POL snapshot at the loss date, the claim / exposure / claimant / incident model and state machine,
/// search, close with the close guard. POL is called only through its generated in-process contract (D-ARC-16).
/// </summary>
public static class ClaimsModule
{
    /// <summary>PostgreSQL schema owned by this module. No other module reads it.</summary>
    public const string Schema = "clm";

    /// <summary>All PostgreSQL schemas owned by this module, created by the migrate job.</summary>
    public static IReadOnlyList<string> Schemas { get; } = [Schema];

    /// <summary>
    /// The module database for the migrate job. Least privilege per table: claim, exposure, claimant and incident move
    /// (SELECT, INSERT, UPDATE); the FNOL snapshot is immutable (SELECT, INSERT; a trigger refuses UPDATE/DELETE for every
    /// role, REQ-CLM-044). Nothing gets DELETE.
    /// </summary>
    public static IReadOnlyList<ModuleDatabaseDefinition> Databases { get; } =
    [
        new(
            ModuleCode.CLM,
            Schema,
            connectionString => ModuleDbContextRegistration.CreateForMigration<ClaimsDbContext>(connectionString, Schema),
            appRole =>
            [
                $"REVOKE ALL ON ALL TABLES IN SCHEMA {Schema} FROM {appRole}",
                $"GRANT SELECT, INSERT, UPDATE ON {Schema}.claim, {Schema}.exposure, {Schema}.claimant, {Schema}.incident TO {appRole}",
                $"GRANT SELECT, INSERT, UPDATE ON {Schema}.dsar_restriction TO {appRole}",
                $"GRANT SELECT, INSERT, UPDATE ON {Schema}.migration_import TO {appRole}",
                $"GRANT SELECT, INSERT ON {Schema}.fnol_snapshot TO {appRole}",
                $"GRANT SELECT, INSERT, UPDATE ON {Schema}.fnol_draft TO {appRole}",
                $"GRANT SELECT, INSERT, UPDATE ON {Schema}.cat_event TO {appRole}",
                $"GRANT SELECT, INSERT, UPDATE ON {Schema}.certificate_request TO {appRole}",
                $"GRANT SELECT, INSERT, UPDATE ON {Schema}.service_request TO {appRole}",
                $"GRANT SELECT, INSERT, UPDATE ON {Schema}.vendor_ref TO {appRole}",
                $"GRANT SELECT, INSERT, UPDATE ON {Schema}.vendor_invoice TO {appRole}",
                $"GRANT SELECT, INSERT, UPDATE ON {Schema}.statutory_offer TO {appRole}",
                $"GRANT SELECT, INSERT, UPDATE ON {Schema}.conversation, {Schema}.diary_entry TO {appRole}",
                $"GRANT SELECT, INSERT, UPDATE ON {Schema}.fraud_score TO {appRole}",

                // Claim financials (SL2-CLM-MONEY, D-ARC-34): the ledger lines are insert-only; the set header, line flags,
                // payments and the payee read model move.
                $"GRANT SELECT, INSERT, UPDATE ON {Schema}.reserve_line, {Schema}.transaction_set, {Schema}.claim_payment, {Schema}.payee_account_view TO {appRole}",
                $"GRANT SELECT, INSERT ON {Schema}.financial_transaction TO {appRole}",
                $"GRANT SELECT, INSERT, UPDATE ON {Schema}.set_approval TO {appRole}",

                // Re-verification (SL3-CLM-REVERIFY): raised by the consumers, decided once, never deleted.
                $"GRANT SELECT, INSERT, UPDATE ON {Schema}.reverification TO {appRole}",
                $"GRANT SELECT, INSERT, UPDATE ON {Schema}.recovery, {Schema}.fs_case, {Schema}.fs_statement, {Schema}.fs_statement_line TO {appRole}",
            ]),
    ];

    /// <summary>Registers the module's services: DbContext, commands, queries, in-process contracts, error definitions.</summary>
    public static IServiceCollection AddClaimsModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddClaimsAuthorityTypes();

        services.AddOptions<ClaimsOptions>().Bind(configuration.GetSection(ClaimsOptions.Section)).ValidateDataAnnotations().ValidateOnStart();
        services.AddModuleDbContext<ClaimsDbContext>(Schema);
        services.AddSingleton<CoreIns.SharedKernel.Dsar.IDsarParticipant, CoreIns.Modules.Claims.Services.Dsar.ClaimsDsarParticipant>();

        services.AddScoped<ClaimProtection>();
        services.AddScoped<ClaimReader>();
        services.AddGlobalSearchSource<ClaimGlobalSearchSource>(); // BO-WRK-14
        services.AddScoped<FnolAssessment>();
        services.AddScoped<FnolValidation>();
        services.AddScoped<ICoverageSource, PolicySnapshotAdapter>();
        services.AddScoped<IMigrationImporter, MigrationImport.ClaimMigrationImporter>();
        services.AddScoped<CoreIns.Modules.Migration.Contracts.Spi.IMigrationConformanceSamples>(sp => CoreIns.Modules.Migration.Contracts.Spi.EmbeddedConformanceSamples.Load(typeof(ClaimsModule).Assembly, sp.GetRequiredService<CoreIns.Platform.Time.IClock>().Now.ToDateTimeOffset()));
        services.AddScoped<IMigrationReverser, MigrationImport.ClaimMigrationReverser>();
        services.AddScoped<IMigrationReconciliationReader, MigrationImport.ClaimMigrationReconciliationReader>();

        // Claim financials (SL2-CLM-MONEY): derived balances, the set lifecycle and the close guard over them (REQ-CLM-072/073).
        services.AddScoped<FinancialsReader>();
        services.AddScoped<SetDecisionRoutes>();
        services.AddScoped<SetLifecycle>();
        services.AddScoped<IClaimFinancialEngine, ClaimFinancialEngine>();
        services.TryAddScoped<IClaimFinancialEvidenceSource, ChainedClaimFinancialEvidenceSource>();
        services.AddScoped<IClaimFinancialEvidenceProvider, FsEvidenceProvider>();
        services.AddScoped<IClaimFinancialEvidenceProvider, FsStatementEvidenceProvider>();
        services.AddScoped<RecoveryCashBuffer>();
        services.AddScoped<IClaimFinancialEvidenceProvider, RecoveryEvidenceSource>();
        services.TryAddScoped<IClaimFinancialGuard, DerivedClaimFinancials>();

        services.AddScoped<IValidator<BuildTransactionSet>, BuildTransactionSetValidator>();
        services.AddCommandAuditor<BuildTransactionSet, TransactionSetBuildResponse, BuildTransactionSetAuditor>();
        services.AddCommand<BuildTransactionSet, TransactionSetBuildResponse, BuildTransactionSetHandler>(
            CommandDescriptor.For("clm.TransactionSet.build") with { SupportsDryRun = true });
        services.AddScoped<IValidator<SubmitTransactionSet>, SubmitTransactionSetValidator>();
        services.AddCommandAuditor<SubmitTransactionSet, TransactionSetSubmitResponse, SubmitTransactionSetAuditor>();
        services.AddCommand<SubmitTransactionSet, TransactionSetSubmitResponse, SubmitTransactionSetHandler>(
            CommandDescriptor.For("clm.TransactionSet.submit") with { SupportsDryRun = true });
        services.AddScoped<IValidator<CapturePayeeAccount>, CapturePayeeAccountValidator>();
        services.AddCommandAuditor<CapturePayeeAccount, PayeeAccountCaptureResponse, CapturePayeeAccountAuditor>();
        services.AddCommand<CapturePayeeAccount, PayeeAccountCaptureResponse, CapturePayeeAccountHandler>(CommandDescriptor.For("clm.PayeeAccount.capture"));

        // Internal commands run by the event handlers (the outbox marker makes them exactly-once; no idempotency key).
        services.AddCommandAuditor<ApplyApprovalDecision, ApprovalOutcome, ApplyApprovalDecisionAuditor>();
        services.AddCommand<ApplyApprovalDecision, ApprovalOutcome, ApplyApprovalDecisionHandler>(
            CommandDescriptor.For("clm.TransactionSet.applyDecision") with { RequiresIdempotencyKey = false, Idempotent = false });
        services.AddCommandAuditor<RecordDisbursementOutcome, string, RecordDisbursementOutcomeAuditor>();
        services.AddCommand<RecordDisbursementOutcome, string, RecordDisbursementOutcomeHandler>(
            CommandDescriptor.For("clm.Payment.recordDisbursement") with { RequiresIdempotencyKey = false, Idempotent = false });

        // Consumers (worker): PLT decisions on referred sets, BIL disbursement status (REQ-CLM-128).
        services.AddEventHandler<ApprovalDecidedV1, ApprovalDecidedHandler>(EventDescriptor.From(ApprovalDecidedV1.Descriptor), ApprovalDecidedHandler.Name, ModuleCode.CLM);
        services.AddEventHandler<DisbursementIssuedV1, DisbursementIssuedHandler>(
            EventDescriptor.From(DisbursementIssuedV1.Descriptor), DisbursementIssuedHandler.Name, ModuleCode.CLM);
        services.AddEventHandler<DisbursementClearedV1, DisbursementClearedHandler>(
            EventDescriptor.From(DisbursementClearedV1.Descriptor), DisbursementClearedHandler.Name, ModuleCode.CLM);

        // Payment corrections (SL4-CLM-PAYOPS): void, stop, reissue, BIL's correction facts, the settlement receipt and its MARK.
        services.AddScoped<PaymentCorrections>();
        services.AddScoped<SettlementReceipt>();
        services.AddScoped<IValidator<VoidPayment>, VoidPaymentValidator>();
        services.AddCommandAuditor<VoidPayment, PaymentVoidResponse, VoidPaymentAuditor>();
        services.AddCommand<VoidPayment, PaymentVoidResponse, VoidPaymentHandler>(CommandDescriptor.For("clm.Payment.void") with { SupportsDryRun = true });
        services.AddScoped<IValidator<StopPayment>, StopPaymentValidator>();
        services.AddCommandAuditor<StopPayment, PaymentStopResponse, StopPaymentAuditor>();
        services.AddCommand<StopPayment, PaymentStopResponse, StopPaymentHandler>(CommandDescriptor.For("clm.Payment.stop") with { SupportsDryRun = true });
        services.AddScoped<IValidator<ReissuePayment>, ReissuePaymentValidator>();
        services.AddCommandAuditor<ReissuePayment, PaymentReissueResponse, ReissuePaymentAuditor>();
        services.AddCommand<ReissuePayment, PaymentReissueResponse, ReissuePaymentHandler>(CommandDescriptor.For("clm.Payment.reissue") with { SupportsDryRun = true });
        services.AddCommandAuditor<RecordDisbursementCorrection, string, RecordDisbursementCorrectionAuditor>();
        services.AddCommand<RecordDisbursementCorrection, string, RecordDisbursementCorrectionHandler>(
            CommandDescriptor.For("clm.Payment.recordCorrection") with { RequiresIdempotencyKey = false, Idempotent = false });
        services.AddCommandAuditor<RecordPaymentFiscalMark, string, RecordPaymentFiscalMarkAuditor>();
        services.AddCommand<RecordPaymentFiscalMark, string, RecordPaymentFiscalMarkHandler>(
            CommandDescriptor.For("clm.Payment.recordFiscalMark") with { RequiresIdempotencyKey = false, Idempotent = false });
        services.AddEventHandler<DisbursementStoppedV1, DisbursementStoppedHandler>(
            EventDescriptor.From(DisbursementStoppedV1.Descriptor), DisbursementStoppedHandler.Name, ModuleCode.CLM);
        services.AddEventHandler<DisbursementVoidedV1, DisbursementVoidedHandler>(
            EventDescriptor.From(DisbursementVoidedV1.Descriptor), DisbursementVoidedHandler.Name, ModuleCode.CLM);
        services.AddEventHandler<DisbursementReturnedV1, DisbursementReturnedHandler>(
            EventDescriptor.From(DisbursementReturnedV1.Descriptor), DisbursementReturnedHandler.Name, ModuleCode.CLM);
        services.AddEventHandler<DisbursementRejectedV1, DisbursementRejectedHandler>(
            EventDescriptor.From(DisbursementRejectedV1.Descriptor), DisbursementRejectedHandler.Name, ModuleCode.CLM);
        services.AddEventHandler<FiscalDocRegisteredV1, FiscalDocRegisteredHandler>(
            EventDescriptor.From(FiscalDocRegisteredV1.Descriptor), FiscalDocRegisteredHandler.Name, ModuleCode.CLM);

        // Re-verification (SL3-CLM-REVERIFY, REQ-CLM-057/058): POL changes raise a demand, a human keeps or adopts (REQ-CLM-002).
        services.AddCommandAuditor<RaiseReverification, int, RaiseReverificationAuditor>();
        services.AddCommand<RaiseReverification, int, RaiseReverificationHandler>(
            CommandDescriptor.For("clm.Reverification.raise") with { RequiresIdempotencyKey = false, Idempotent = false });
        services.AddEventHandler<PolicyChangedV1, PolicyChangedHandler>(EventDescriptor.From(PolicyChangedV1.Descriptor), PolicyChangedHandler.Name, ModuleCode.CLM);
        services.AddEventHandler<PolicyCancelledV1, PolicyCancelledHandler>(
            EventDescriptor.From(PolicyCancelledV1.Descriptor), PolicyCancelledHandler.Name, ModuleCode.CLM);
        services.AddScoped<IValidator<ReverifyCoverage>, ReverifyCoverageValidator>();
        services.AddCommandAuditor<ReverifyCoverage, CoverageReverifyResponse, ReverifyCoverageAuditor>();
        services.AddCommand<ReverifyCoverage, CoverageReverifyResponse, ReverifyCoverageHandler>(
            CommandDescriptor.For("clm.Coverage.reverify") with { SupportsDryRun = true });

        services.AddScoped<IValidator<SubmitFnol>, SubmitFnolValidator>();
        services.AddCommandAuditor<SubmitFnol, FnolSubmitResponse, SubmitFnolAuditor>();
        services.AddCommand<SubmitFnol, FnolSubmitResponse, SubmitFnolHandler>(CommandDescriptor.For("clm.Fnol.submit") with { SupportsDryRun = true });

        services.AddScoped<IValidator<CloseClaim>, CloseClaimValidator>();
        services.AddCommandAuditor<CloseClaim, ClaimCloseResponse, CloseClaimAuditor>();
        services.AddCommand<CloseClaim, ClaimCloseResponse, CloseClaimHandler>(CommandDescriptor.For("clm.Claim.close") with { SupportsDryRun = true });

        services.AddScoped<IValidator<CreateExposure>, CreateExposureValidator>();
        services.AddCommandAuditor<CreateExposure, ExposureCreateResponse, CreateExposureAuditor>();
        services.AddCommand<CreateExposure, ExposureCreateResponse, CreateExposureHandler>(CommandDescriptor.For("clm.Exposure.create") with { SupportsDryRun = true });
        services.AddScoped<IValidator<DecideCoverage>, DecideCoverageValidator>();
        services.AddCommandAuditor<DecideCoverage, CoverageDecideResponse, DecideCoverageAuditor>();
        services.AddCommand<DecideCoverage, CoverageDecideResponse, DecideCoverageHandler>(
            CommandDescriptor.For("clm.Coverage.decide") with { SupportsDryRun = true });
        services.AddScoped<FraudFactsReader>();
        services.AddScoped<IValidator<ScoreFraud>, ScoreFraudValidator>();
        services.AddCommandAuditor<ScoreFraud, FraudScoreResponse, ScoreFraudAuditor>();
        services.AddCommand<ScoreFraud, FraudScoreResponse, ScoreFraudHandler>(CommandDescriptor.For("clm.Fraud.score"));
        services.AddScoped<IValidator<ConcludeSiu>, ConcludeSiuValidator>();
        services.AddCommandAuditor<ConcludeSiu, SiuConcludeResponse, ConcludeSiuAuditor>();
        services.AddCommand<ConcludeSiu, SiuConcludeResponse, ConcludeSiuHandler>(CommandDescriptor.For("clm.Siu.conclude"));
        services.AddScoped<IValidator<ReopenClaim>, ReopenClaimValidator>();
        services.AddCommandAuditor<ReopenClaim, ClaimReopenResponse, ReopenClaimAuditor>();
        services.AddCommand<ReopenClaim, ClaimReopenResponse, ReopenClaimHandler>(CommandDescriptor.For("clm.Claim.reopen") with { SupportsDryRun = true });
        services.AddScoped<IValidator<MergeClaims>, MergeClaimsValidator>();
        services.AddCommandAuditor<MergeClaims, ClaimMergeResponse, MergeClaimsAuditor>();
        services.AddCommand<MergeClaims, ClaimMergeResponse, MergeClaimsHandler>(CommandDescriptor.For("clm.Claim.merge"));
        services.AddScoped<IValidator<SaveFnolDraft>, SaveFnolDraftValidator>();
        services.AddCommandAuditor<SaveFnolDraft, FnolSaveDraftResponse, SaveFnolDraftAuditor>();
        services.AddCommand<SaveFnolDraft, FnolSaveDraftResponse, SaveFnolDraftHandler>(CommandDescriptor.For("clm.Fnol.saveDraft") with { SupportsDryRun = true });
        services.AddScoped<FnolDraftReader>();
        services.AddScoped<ClaimTrackingReader>();
        services.AddScoped<CatEventReader>();
        services.AddScoped<Commands.Conversations.ConversationSupport>();
        services.AddScoped<Commands.Conversations.DiarySupport>();
        services.AddScoped<Commands.Conversations.ConversationReader>();
        services.AddScoped<IValidator<Commands.Conversations.SendConversation>, Commands.Conversations.SendConversationValidator>();
        services.AddCommandAuditor<Commands.Conversations.SendConversation, ConversationSendResponse, Commands.Conversations.SendConversationAuditor>();
        services.AddCommand<Commands.Conversations.SendConversation, ConversationSendResponse, Commands.Conversations.SendConversationHandler>(CommandDescriptor.For("clm.Conversation.send"));
        services.AddScoped<IValidator<Commands.Conversations.ScheduleConversation>, Commands.Conversations.ScheduleConversationValidator>();
        services.AddCommandAuditor<Commands.Conversations.ScheduleConversation, ConversationScheduleResponse, Commands.Conversations.ScheduleConversationAuditor>();
        services.AddCommand<Commands.Conversations.ScheduleConversation, ConversationScheduleResponse, Commands.Conversations.ScheduleConversationHandler>(CommandDescriptor.For("clm.Conversation.schedule"));
        services.AddCommand<Commands.Conversations.DeliverScheduledConversation, string, Commands.Conversations.DeliverScheduledConversationHandler>(
            CommandDescriptor.For("clm.Conversation.deliverScheduled") with { RequiresIdempotencyKey = false, Idempotent = false });
        services.AddSingleton<ConversationSweepRunner>();
        if (string.Equals(configuration["APP_ROLE"], "worker", StringComparison.OrdinalIgnoreCase))
        {
            services.AddHostedService<ConversationSweeper>();
        }

        services.AddScoped<IValidator<Commands.Conversations.CreateDiaryEntry>, Commands.Conversations.CreateDiaryEntryValidator>();
        services.AddCommandAuditor<Commands.Conversations.CreateDiaryEntry, DiaryCreateResponse, Commands.Conversations.CreateDiaryEntryAuditor>();
        services.AddCommand<Commands.Conversations.CreateDiaryEntry, DiaryCreateResponse, Commands.Conversations.CreateDiaryEntryHandler>(CommandDescriptor.For("clm.Diary.create"));
        services.AddCommandAuditor<Commands.Conversations.CompleteDiaryEntry, DiaryCompleteResponse, Commands.Conversations.CompleteDiaryEntryAuditor>();
        services.AddCommand<Commands.Conversations.CompleteDiaryEntry, DiaryCompleteResponse, Commands.Conversations.CompleteDiaryEntryHandler>(CommandDescriptor.For("clm.Diary.complete"));
        services.AddScoped<Commands.Vendors.ServiceSupport>();
        services.AddScoped<IValidator<Commands.Vendors.RequestService>, Commands.Vendors.RequestServiceValidator>();
        services.AddCommandAuditor<Commands.Vendors.RequestService, ServiceRequestResponse, Commands.Vendors.RequestServiceAuditor>();
        services.AddCommand<Commands.Vendors.RequestService, ServiceRequestResponse, Commands.Vendors.RequestServiceHandler>(CommandDescriptor.For("clm.Service.request"));
        services.AddScoped<IValidator<Commands.Vendors.UpdateService>, Commands.Vendors.UpdateServiceValidator>();
        services.AddCommandAuditor<Commands.Vendors.UpdateService, ServiceUpdateResponse, Commands.Vendors.UpdateServiceAuditor>();
        services.AddCommand<Commands.Vendors.UpdateService, ServiceUpdateResponse, Commands.Vendors.UpdateServiceHandler>(CommandDescriptor.For("clm.Service.update"));
        services.AddScoped<IValidator<Commands.Vendors.CancelService>, Commands.Vendors.CancelServiceValidator>();
        services.AddCommandAuditor<Commands.Vendors.CancelService, ServiceCancelResponse, Commands.Vendors.CancelServiceAuditor>();
        services.AddCommand<Commands.Vendors.CancelService, ServiceCancelResponse, Commands.Vendors.CancelServiceHandler>(CommandDescriptor.For("clm.Service.cancel"));
        services.AddScoped<IValidator<Commands.Vendors.SubmitVendorInvoice>, Commands.Vendors.SubmitVendorInvoiceValidator>();
        services.AddCommandAuditor<Commands.Vendors.SubmitVendorInvoice, VendorInvoiceSubmitResponse, Commands.Vendors.SubmitVendorInvoiceAuditor>();
        services.AddCommand<Commands.Vendors.SubmitVendorInvoice, VendorInvoiceSubmitResponse, Commands.Vendors.SubmitVendorInvoiceHandler>(CommandDescriptor.For("clm.VendorInvoice.submit"));
        services.AddScoped<IValidator<Commands.Vendors.DecideVendorInvoice>, Commands.Vendors.DecideVendorInvoiceValidator>();
        services.AddCommandAuditor<Commands.Vendors.DecideVendorInvoice, VendorInvoiceDecideResponse, Commands.Vendors.DecideVendorInvoiceAuditor>();
        services.AddCommand<Commands.Vendors.DecideVendorInvoice, VendorInvoiceDecideResponse, Commands.Vendors.DecideVendorInvoiceHandler>(CommandDescriptor.For("clm.VendorInvoice.decide"));
        services.AddScoped<Commands.Certificates.CertificateSupport>();
        services.AddScoped<IValidator<Commands.Certificates.RequestCertificate>, Commands.Certificates.RequestCertificateValidator>();
        services.AddCommandAuditor<Commands.Certificates.RequestCertificate, CertificateRequestResponse, Commands.Certificates.RequestCertificateAuditor>();
        services.AddCommand<Commands.Certificates.RequestCertificate, CertificateRequestResponse, Commands.Certificates.RequestCertificateHandler>(CommandDescriptor.For("clm.Certificate.request"));
        services.AddCommandAuditor<Commands.Certificates.AssembleCertificate, CertificateAssembleResponse, Commands.Certificates.AssembleCertificateAuditor>();
        services.AddCommand<Commands.Certificates.AssembleCertificate, CertificateAssembleResponse, Commands.Certificates.AssembleCertificateHandler>(CommandDescriptor.For("clm.Certificate.assemble"));
        services.AddCommandAuditor<Commands.Certificates.IssueCertificate, CertificateIssueResponse, Commands.Certificates.IssueCertificateAuditor>();
        services.AddCommand<Commands.Certificates.IssueCertificate, CertificateIssueResponse, Commands.Certificates.IssueCertificateHandler>(CommandDescriptor.For("clm.Certificate.issue"));
        services.AddScoped<IValidator<Commands.StatutoryOffers.IssueStatutoryOffer>, Commands.StatutoryOffers.IssueStatutoryOfferValidator>();
        services.AddCommandAuditor<Commands.StatutoryOffers.IssueStatutoryOffer, StatutoryOfferIssueResponse, Commands.StatutoryOffers.IssueStatutoryOfferAuditor>();
        services.AddCommand<Commands.StatutoryOffers.IssueStatutoryOffer, StatutoryOfferIssueResponse, Commands.StatutoryOffers.IssueStatutoryOfferHandler>(CommandDescriptor.For("clm.StatutoryOffer.issue"));
        services.AddCommandAuditor<Commands.StatutoryOffers.RecordOfferAcceptance, StatutoryOfferRecordAcceptanceResponse, Commands.StatutoryOffers.RecordOfferAcceptanceAuditor>();
        services.AddCommand<Commands.StatutoryOffers.RecordOfferAcceptance, StatutoryOfferRecordAcceptanceResponse, Commands.StatutoryOffers.RecordOfferAcceptanceHandler>(CommandDescriptor.For("clm.StatutoryOffer.recordAcceptance"));
        services.AddCommandAuditor<Commands.StatutoryOffers.RecordRepairAgreement, StatutoryOfferRecordRepairAgreementResponse, Commands.StatutoryOffers.RecordRepairAgreementAuditor>();
        services.AddCommand<Commands.StatutoryOffers.RecordRepairAgreement, StatutoryOfferRecordRepairAgreementResponse, Commands.StatutoryOffers.RecordRepairAgreementHandler>(CommandDescriptor.For("clm.StatutoryOffer.recordRepairAgreement"));
        services.AddScoped<IValidator<DeclareCatEvent>, DeclareCatEventValidator>();
        services.AddCommandAuditor<DeclareCatEvent, CatEventDeclareResponse, DeclareCatEventAuditor>();
        services.AddCommand<DeclareCatEvent, CatEventDeclareResponse, DeclareCatEventHandler>(CommandDescriptor.For("clm.CatEvent.declare"));
        services.AddScoped<IValidator<CloseCatEvent>, CloseCatEventValidator>();
        services.AddCommandAuditor<CloseCatEvent, CatEventCloseResponse, CloseCatEventAuditor>();
        services.AddCommand<CloseCatEvent, CatEventCloseResponse, CloseCatEventHandler>(CommandDescriptor.For("clm.CatEvent.close"));
        services.AddScoped<ExposureLifecycleSupport>();
        services.AddScoped<ExposureClocks>();
        services.AddScoped<IValidator<UpdateExposure>, UpdateExposureValidator>();
        services.AddCommandAuditor<UpdateExposure, ExposureUpdateResponse, UpdateExposureAuditor>();
        services.AddCommand<UpdateExposure, ExposureUpdateResponse, UpdateExposureHandler>(CommandDescriptor.For("clm.Exposure.update") with { SupportsDryRun = true });
        services.AddScoped<IValidator<CloseExposure>, CloseExposureValidator>();
        services.AddCommandAuditor<CloseExposure, ExposureCloseResponse, CloseExposureAuditor>();
        services.AddCommand<CloseExposure, ExposureCloseResponse, CloseExposureHandler>(CommandDescriptor.For("clm.Exposure.close") with { SupportsDryRun = true });
        services.AddScoped<IValidator<ReopenExposure>, ReopenExposureValidator>();
        services.AddCommandAuditor<ReopenExposure, ExposureReopenResponse, ReopenExposureAuditor>();
        services.AddCommand<ReopenExposure, ExposureReopenResponse, ReopenExposureHandler>(CommandDescriptor.For("clm.Exposure.reopen") with { SupportsDryRun = true });

        // Friendly Settlement case (SL4-CLM-FS-CASE, REQ-CLM-155..158): capability-gated, SPI-backed; the statement WP adds its own commands.
        services.AddScoped<FsGate>();
        services.AddScoped<FsCaseReader>();
        services.AddScoped<IValidator<EvaluateFriendlySettlement>, EvaluateFriendlySettlementValidator>();
        services.AddCommandAuditor<EvaluateFriendlySettlement, FsEvaluateResponse, EvaluateFriendlySettlementAuditor>();
        services.AddCommand<EvaluateFriendlySettlement, FsEvaluateResponse, EvaluateFriendlySettlementHandler>(CommandDescriptor.For("clm.FriendlySettlement.evaluate"));
        services.AddScoped<IValidator<OpenOwnSettlement>, OpenOwnSettlementValidator>();
        services.AddCommandAuditor<OpenOwnSettlement, FsOpenOwnSettlementResponse, OpenOwnSettlementAuditor>();
        services.AddCommand<OpenOwnSettlement, FsOpenOwnSettlementResponse, OpenOwnSettlementHandler>(CommandDescriptor.For("clm.FriendlySettlement.openOwnSettlement"));
        services.AddScoped<IValidator<SubmitFriendlySettlement>, SubmitFriendlySettlementValidator>();
        services.AddCommandAuditor<SubmitFriendlySettlement, FsSubmitResponse, SubmitFriendlySettlementAuditor>();
        services.AddCommand<SubmitFriendlySettlement, FsSubmitResponse, SubmitFriendlySettlementHandler>(CommandDescriptor.For("clm.FriendlySettlement.submit"));
        // Inbound clearing notification (dev endpoint only in slice 4); idempotent on the clearing reference, so no idempotency key.
        services.AddCommandAuditor<ReceiveFsNotification, FsNotificationReceived, ReceiveFsNotificationAuditor>();
        services.AddCommand<ReceiveFsNotification, FsNotificationReceived, ReceiveFsNotificationHandler>(
            CommandDescriptor.For("clm.FriendlySettlement.receiveNotification") with { RequiresIdempotencyKey = false, Idempotent = false });
        // Clearing statement (SL4-CLM-FS-STATEMENT, REQ-CLM-160/-264): import + match, net per counterparty, approval, hand-over to BIL, outcome.
        services.AddScoped<FsStatementReader>();
        services.AddScoped<FsStatementMatcher>();
        services.AddScoped<FsNetHandOver>();
        services.AddScoped<FsNetSettler>();
        services.AddScoped<IValidator<ImportFsStatement>, ImportFsStatementValidator>();
        services.AddCommandAuditor<ImportFsStatement, FsImportStatementResponse, ImportFsStatementAuditor>();
        services.AddCommand<ImportFsStatement, FsImportStatementResponse, ImportFsStatementHandler>(CommandDescriptor.For("clm.FriendlySettlement.importStatement"));
        services.AddScoped<IValidator<ApproveFsNet>, ApproveFsNetValidator>();
        services.AddCommandAuditor<ApproveFsNet, FsApproveNetResponse, ApproveFsNetAuditor>();
        services.AddCommand<ApproveFsNet, FsApproveNetResponse, ApproveFsNetHandler>(CommandDescriptor.For("clm.FriendlySettlement.approveNet") with { SupportsDryRun = true });
        services.AddEventHandler<ApprovalDecidedV1, FsNetApprovalDecidedHandler>(EventDescriptor.From(ApprovalDecidedV1.Descriptor), FsNetApprovalDecidedHandler.Name, ModuleCode.CLM);
        services.AddEventHandler<DisbursementClearedV1, FsDisbursementClearedHandler>(EventDescriptor.From(DisbursementClearedV1.Descriptor), FsDisbursementClearedHandler.Name, ModuleCode.CLM);
        services.AddEventHandler<DisbursementRejectedV1, FsDisbursementRejectedHandler>(EventDescriptor.From(DisbursementRejectedV1.Descriptor), FsDisbursementRejectedHandler.Name, ModuleCode.CLM);
        services.AddEventHandler<DisbursementStoppedV1, FsDisbursementStoppedHandler>(EventDescriptor.From(DisbursementStoppedV1.Descriptor), FsDisbursementStoppedHandler.Name, ModuleCode.CLM);
        services.AddEventHandler<CashAllocatedV1, FsReceivableCollectedHandler>(EventDescriptor.From(CashAllocatedV1.Descriptor), FsReceivableCollectedHandler.Name, ModuleCode.CLM);
        // Recoveries (SL4-CLM-RECOVERY-OPS): cases, milestones, BIL demand, write-off; cash only from BIL evidence.
        services.AddScoped<RecoveryReader>();
        services.AddScoped<IValidator<CreateRecovery>, CreateRecoveryValidator>();
        services.AddCommandAuditor<CreateRecovery, RecoveryCreateResponse, CreateRecoveryAuditor>();
        services.AddCommand<CreateRecovery, RecoveryCreateResponse, CreateRecoveryHandler>(CommandDescriptor.For("clm.Recovery.create") with { SupportsDryRun = true });
        services.AddScoped<IValidator<RecordRecoveryMilestone>, RecordRecoveryMilestoneValidator>();
        services.AddCommandAuditor<RecordRecoveryMilestone, RecoveryRecordMilestoneResponse, RecordRecoveryMilestoneAuditor>();
        services.AddCommand<RecordRecoveryMilestone, RecoveryRecordMilestoneResponse, RecordRecoveryMilestoneHandler>(
            CommandDescriptor.For("clm.Recovery.recordMilestone") with { SupportsDryRun = true });
        services.AddScoped<IValidator<DemandRecovery>, DemandRecoveryValidator>();
        services.AddCommandAuditor<DemandRecovery, RecoveryDemandResponse, DemandRecoveryAuditor>();
        services.AddCommand<DemandRecovery, RecoveryDemandResponse, DemandRecoveryHandler>(CommandDescriptor.For("clm.Recovery.demand") with { SupportsDryRun = true });
        services.AddScoped<IValidator<WriteOffRecovery>, WriteOffRecoveryValidator>();
        services.AddCommandAuditor<WriteOffRecovery, RecoveryWriteOffResponse, WriteOffRecoveryAuditor>();
        services.AddCommand<WriteOffRecovery, RecoveryWriteOffResponse, WriteOffRecoveryHandler>(CommandDescriptor.For("clm.Recovery.writeOff") with { SupportsDryRun = true });
        services.AddEventHandler<CashAllocatedV1, CashAllocatedHandler>(EventDescriptor.From(CashAllocatedV1.Descriptor), CashAllocatedHandler.Name, ModuleCode.CLM);

        // Liability facts (D-SL4-17).
        services.AddScoped<IValidator<UpdateClaim>, UpdateClaimValidator>();
        services.AddCommandAuditor<UpdateClaim, ClaimUpdateResponse, UpdateClaimAuditor>();
        services.AddCommand<UpdateClaim, ClaimUpdateResponse, UpdateClaimHandler>(CommandDescriptor.For("clm.Claim.update") with { SupportsDryRun = true });

        // In-process contracts other modules call (D-ARC-16).
        services.AddScoped<IClaimsFnolService, ClaimsFnolService>();
        services.AddScoped<IClaimsClaimService, ClaimsClaimService>();
        services.AddScoped<IClaimsClaimTrackingService, ClaimsClaimTrackingService>();
        services.AddScoped<IClaimsFinancialsService, ClaimsFinancialsService>();
        services.AddScoped<IClaimsServiceService, ClaimsServiceService>();
        services.AddScoped<IClaimsVendorInvoiceService, ClaimsVendorInvoiceService>();
        services.AddScoped<IClaimsTransactionSetService, ClaimsTransactionSetService>();

        services.AddCommand<ImportClaim, ImportClaimResponse, ImportClaimHandler>(CommandDescriptor.For("clm.Import.claim") with { SupportsDryRun = true });
        services.AddCommand<ImportFinancialHistory, ImportFinancialHistoryResponse, ImportFinancialHistoryHandler>(CommandDescriptor.For("clm.Import.financialHistory") with { SupportsDryRun = true });
        services.AddCommand<ImportConvertCurrency, ImportConvertCurrencyResponse, ImportConvertCurrencyHandler>(CommandDescriptor.For("clm.Import.convertCurrency") with { SupportsDryRun = true });
        services.AddCommand<ImportReverse, ImportReverseResponse, ImportReverseHandler>(CommandDescriptor.For("clm.Import.reverse") with { SupportsDryRun = true });
        services.AddCommand<DsarExport, DsarExportResponse, DsarExportHandler>(CommandDescriptor.For("clm.Dsar.export") with { RequiresIdempotencyKey = false, Idempotent = false });
        services.AddCommand<DsarRectify, DsarRectifyResponse, DsarRectifyHandler>(CommandDescriptor.For("clm.Dsar.rectify"));
        services.AddCommand<DsarRestrict, DsarRestrictResponse, DsarRestrictHandler>(CommandDescriptor.For("clm.Dsar.restrict"));
        services.AddCommand<DsarPurge, DsarPurgeResponse, DsarPurgeHandler>(CommandDescriptor.For("clm.Dsar.purge"));
        services.AddErrorDefinitions(Errors);
        return services;
    }

    /// <summary>Status, bilingual title and description of every CLM-ERR code the module raises (RFC 9457, D-API-15).</summary>
    internal static ErrorDefinition[] Errors { get; } =
    [
        ErrorDefinition.For(ModuleCode.CLM, "FNOL-001", 422, "Λείπει υποχρεωτικό στοιχείο της αναγγελίας", "A mandatory FNOL field is missing")
            .Describe("Συμπληρώστε το πεδίο που αναφέρεται στο errors[] και υποβάλετε ξανά.", "Fill in the field named in errors[] and submit again."),
        ErrorDefinition.For(ModuleCode.CLM, "LOSS-DATE", 422, "Μη αποδεκτή ημερομηνία ζημίας ή αναγγελίας", "The loss or notice date is not acceptable")
            .Describe("Η ζημία δεν μπορεί να είναι μελλοντική ούτε μεταγενέστερη της αναγγελίας.", "The loss cannot be in the future or after the notice date."),
        ErrorDefinition.For(ModuleCode.CLM, "POLICY-UNVERIFIED", 422, "Το ασφαλιστήριο δεν επαληθεύτηκε", "The policy could not be verified")
            .Describe("Το ασφαλιστήριο δεν βρέθηκε ή δεν δόθηκε στιγμιότυπο κατά την ημερομηνία ζημίας.", "The policy was not found or no snapshot exists at the loss date."),
        ErrorDefinition.For(ModuleCode.CLM, "DUPLICATE-CANDIDATES", 409, "Υπάρχουν πιθανές διπλές ζημίες", "Probable duplicate claims exist")
            .Describe("Συνδέστε με υπάρχουσα ζημία ή συνεχίστε δίνοντας αιτιολογία (duplicateDecision).", "Link to an existing claim or override with a reason (duplicateDecision)."),
        ErrorDefinition.For(ModuleCode.CLM, "DEPENDENCY-UNAVAILABLE", 503, "Μια απαραίτητη υπηρεσία δεν είναι διαθέσιμη", "A required service is not available", retryable: true)
            .Describe("Η υπηρεσία ασφαλιστηρίων δεν απάντησε. Δοκιμάστε ξανά σε λίγο.", "The policy service did not answer. Try again shortly."),
        ErrorDefinition.For(ModuleCode.CLM, "NOT-FOUND", 404, "Δεν βρέθηκε", "Not found")
            .Describe("Η εγγραφή δεν υπάρχει στη νομική σας οντότητα.", "The record does not exist in your legal entity."),
        ErrorDefinition.For(ModuleCode.CLM, "STALE", 409, "Η ζημία άλλαξε στο μεταξύ", "The claim changed meanwhile", retryable: true)
            .Describe("Κάποιος άλλος άλλαξε τη ζημία. Φορτώστε τη νεότερη έκδοση και επαναλάβετε.", "Someone else changed the claim. Load the newer version and try again."),
        ErrorDefinition.For(ModuleCode.CLM, "ILLEGAL-TRANSITION", 422, "Η ενέργεια δεν επιτρέπεται σε αυτή την κατάσταση", "The action is not allowed in this state")
            .Describe("Η κατάσταση της ζημίας δεν επιτρέπει αυτή την ενέργεια.", "The claim's state does not allow this action."),
        ErrorDefinition.For(ModuleCode.CLM, "CLOSE-GUARD", 422, "Η ζημία δεν μπορεί να κλείσει ακόμη", "The claim cannot close yet")
            .Describe("Υπάρχει ανοιχτό απόθεμα ή εκκρεμής πληρωμή σε έκθεση· αποδεσμεύστε ή τακτοποιήστε πρώτα.", "An exposure has an open reserve or a pending payment; release or settle it first."),
        ErrorDefinition.For(ModuleCode.CLM, "CAT-EVENT", 422, "Μη έγκυρο συμβάν καταστροφής", "The CAT event request is not valid")
            .Describe("Το συμβάν υπάρχει ήδη, είναι κλειστό ή η ημερομηνία ζημίας είναι εκτός του παραθύρου του.", "The event exists already, is closed, or the loss date is outside its window."),
        ErrorDefinition.For(ModuleCode.CLM, "CERT-REQUESTER", 422, "Μη έγκυρο αίτημα βεβαίωσης ιστορικού", "The claims-history request is not valid")
            .Describe("Ο αιτών, τα ασφαλιστήρια ή η περίοδος δεν είναι αποδεκτά· η περίοδος δεν ξεπερνά το διάστημα αναδρομής.", "The requester, policies or period are not acceptable; the period stays inside the look-back."),
        ErrorDefinition.For(ModuleCode.CLM, "CERT-STATE", 422, "Η βεβαίωση ιστορικού δεν μπορεί να προχωρήσει", "The claims-history certificate cannot proceed")
            .Describe("Συγκεντρώστε πρώτα τη βεβαίωση· σε παραγωγή απαιτείται επιβεβαιωμένο διάστημα αναδρομής.", "Assemble the certificate first; in Production the look-back must be confirmed."),
        ErrorDefinition.For(ModuleCode.CLM, "OFFER-CONTENT", 422, "Μη έγκυρη νόμιμη προσφορά", "The statutory offer is not valid")
            .Describe("Η προσφορά χρειάζεται θετικό ποσό σε EUR και αιτιολόγηση· η απάντηση δεν έχει ποσό.", "An offer needs a positive EUR amount and reasoning; a reply has no amount."),
        ErrorDefinition.For(ModuleCode.CLM, "OFFER-DELIVERY", 422, "Μη έγκυρη ημερομηνία επίδοσης", "The delivery date is not valid")
            .Describe("Η επίδοση δεν μπορεί να προηγείται της έκδοσης ούτε να είναι μελλοντική.", "The delivery cannot be before the issue or in the future."),
        ErrorDefinition.For(ModuleCode.CLM, "OFFER-STATE", 422, "Η νόμιμη προσφορά δεν μπορεί να προχωρήσει", "The statutory offer cannot proceed")
            .Describe("Η ενέργεια δεν επιτρέπεται στην τρέχουσα κατάσταση της προσφοράς ή της έκθεσης.", "The step is not allowed in the current state of the offer or exposure."),
        ErrorDefinition.For(ModuleCode.CLM, "SERVICE-VENDOR", 422, "Μη έγκυρος προμηθευτής", "The vendor is not acceptable")
            .Describe("Ο προμηθευτής πρέπει να είναι οργανισμός με ρόλο VENDOR στο μητρώο μερών.", "The vendor must be an organisation party holding the VENDOR role."),
        ErrorDefinition.For(ModuleCode.CLM, "SERVICE-STATE", 422, "Το αίτημα υπηρεσίας δεν μπορεί να προχωρήσει", "The service request cannot proceed")
            .Describe("Το αίτημα δεν επιτρέπει αυτό το βήμα στην τρέχουσα κατάστασή του (π.χ. ακύρωση μετά την ολοκλήρωση).", "The request does not allow that step in its state (for example cancel after completion)."),
        ErrorDefinition.For(ModuleCode.CLM, "CONTACT-PROHIBITED", 422, "Η επικοινωνία δεν επιτρέπεται", "Contact is not permitted")
            .Describe("Ο φάκελος ζημίας ή ο παραλήπτης βρίσκεται υπό περιορισμό υποκειμένου δεδομένων· δεν στάλθηκε τίποτα.", "The claim file or the recipient is under a data-subject restriction; nothing was sent."),
        ErrorDefinition.For(ModuleCode.CLM, "NO-CONSENT", 422, "Ο παραλήπτης δεν επιθυμεί μηνύματα", "The recipient does not want messages")
            .Describe("Ο παραλήπτης ανακάλεσε ή αντιτάχθηκε στα μηνύματα σε αυτό το κανάλι.", "The recipient withdrew or objected to messages on this channel."),
        ErrorDefinition.For(ModuleCode.CLM, "CONVERSATION-RECIPIENT", 422, "Μη έγκυρος παραλήπτης ή χρόνος αποστολής", "The recipient or the send time is not acceptable")
            .Describe("Ο παραλήπτης πρέπει να είναι μέρος της ζημίας και ο χρόνος αποστολής μελλοντικός.", "The recipient must be a party of the claim and the send time in the future."),
        ErrorDefinition.For(ModuleCode.CLM, "DIARY-STATE", 422, "Η εγγραφή ημερολογίου δεν μπορεί να προχωρήσει", "The diary entry cannot proceed")
            .Describe("Η ημερομηνία λήξης δεν μπορεί να είναι παρελθοντική ή η εγγραφή άλλαξε στο μεταξύ.", "The due date cannot be in the past, or the entry changed meanwhile."),
        ErrorDefinition.For(ModuleCode.CLM, "INVOICE-DUPLICATE", 409, "Το τιμολόγιο έχει ήδη υποβληθεί", "The invoice was already submitted")
            .Describe("Ο προμηθευτής έχει ήδη υποβάλει τιμολόγιο με αυτόν τον αριθμό.", "The vendor already invoiced that invoice number."),
        ErrorDefinition.For(ModuleCode.CLM, "SERVICE-PAYEE", 422, "Μη έγκυρος λογαριασμός πληρωμής προμηθευτή", "The vendor payee account is not acceptable")
            .Describe("Ο λογαριασμός πρέπει να ανήκει στον προμηθευτή και να είναι λογαριασμός πληρωμής αποζημιώσεων.", "The account must belong to the vendor and be a claim-payment account."),
        ErrorDefinition.For(ModuleCode.CLM, "MERGE-NOT-DUPLICATE", 422, "Οι ζημίες δεν μπορούν να συγχωνευθούν", "The claims cannot be merged")
            .Describe("Μόνο δύο ανοιχτές ζημίες του ίδιου ασφαλιστηρίου και της ίδιας ημερομηνίας ζημίας συγχωνεύονται.", "Only two open claims of the same policy and loss date can be merged."),
        ErrorDefinition.For(ModuleCode.CLM, "MERGE-FINANCIALS", 422, "Η διπλή ζημία έχει οικονομική κίνηση", "The duplicate claim has financial activity")
            .Describe("Η διπλή ζημία έχει κινήσεις, πληρωμές ή ανακτήσεις· τακτοποιήστε τις πρώτα (δείτε το errors[]).", "The duplicate has transactions, payments or recoveries; settle them first (see errors[])."),
        ErrorDefinition.For(ModuleCode.CLM, "EXPOSURE-DUPLICATE", 409, "Υπάρχει ήδη ανοιχτή έκθεση ζημίας", "An open exposure already exists")
            .Describe("Ίδια κάλυψη, αιτών και συμβάν· δώστε αιτιολογία για δεύτερη έκθεση.", "Same coverage, claimant and incident; give a reason to add a second exposure."),
        ErrorDefinition.For(ModuleCode.CLM, "SEARCH-CRITERIA", 422, "Ανεπαρκή κριτήρια αναζήτησης", "Insufficient search criteria")
            .Describe("Δώστε αριθμό ζημίας, αριθμό ασφαλιστηρίου ή ασφαλισμένο.", "Give a claim number, a policy number or an insured party."),
        ErrorDefinition.For(ModuleCode.CLM, "RESERVE-REASON", 422, "Λείπει η αιτιολογία της μεταβολής αποθέματος", "A reserve change needs a reason")
            .Describe("Δώστε κωδικό αιτιολογίας για κάθε χειροκίνητη μεταβολή αποθέματος.", "Give a reason code for every manual reserve change."),
        ErrorDefinition.For(ModuleCode.CLM, "NOT-PAYABLE", 422, "Η πληρωμή δεν επιτρέπεται", "The payment is not allowed")
            .Describe("Δείτε τους λόγους (reasons): ασφαλιστήριο, κάλυψη έκθεσης, λογαριασμός δικαιούχου.", "See the reasons: policy, exposure cover, payee account."),
        ErrorDefinition.For(ModuleCode.CLM, "DUPLICATE-PAYMENT", 409, "Υπάρχει ήδη ίδια πληρωμή", "The same payment exists already")
            .Describe("Ίδιο ποσό στον ίδιο λογαριασμό στην ίδια ζημιά.", "Same amount to the same account on the same claim."),
        ErrorDefinition.For(ModuleCode.CLM, "PAYMENT-EXCEEDS-RESERVE", 422, "Η πληρωμή υπερβαίνει το ανοικτό απόθεμα", "The payment exceeds the open reserve")
            .Describe("Αυξήστε πρώτα το απόθεμα της γραμμής.", "Increase the line's reserve first."),
        ErrorDefinition.For(ModuleCode.CLM, "SET-STALE", 409, "Το σύνολο κινήσεων δεν είναι πλέον έγκυρο", "The transaction set is stale", retryable: true)
            .Describe("Κάτι άλλαξε από τη δημιουργία του· δημιουργήστε το ξανά.", "Something changed since it was built; build it again."),
        ErrorDefinition.For(ModuleCode.CLM, "AUTHORITY", 403, "Εκτός ορίων εξουσιοδότησης", "Outside your authority")
            .Describe("Μια κίνηση υπερβαίνει κάθε διαθέσιμο όριο εξουσιοδότησης.", "A transaction exceeds every available authority limit."),
        ErrorDefinition.For(ModuleCode.CLM, "PAYEE-NOT-ON-CLAIM", 422, "Ο δικαιούχος δεν συμμετέχει στη ζημιά", "The payee is not on the claim")
            .Describe("Ο δικαιούχος πρέπει να είναι ο ασφαλισμένος ή αιτών της ζημιάς.", "The payee must be the insured or a claimant of the claim."),
        ErrorDefinition.For(ModuleCode.CLM, "SNAPSHOT-MISMATCH", 409, "Το στιγμιότυπο του ασφαλιστηρίου άλλαξε ξανά", "The policy snapshot changed again", retryable: true)
            .Describe("Το νέο στιγμιότυπο δεν είναι πλέον ο διάδοχος του στιγμιοτύπου της ζημίας· φορτώστε ξανά τη ζημία και αποφασίστε με το τρέχον.", "The new snapshot is no longer the successor of the claim's snapshot; reload the claim and decide against the current one."),
        ErrorDefinition.For(ModuleCode.CLM, "COVERAGE-IN-QUESTION", 422, "Η κάλυψη της έκθεσης αμφισβητείται", "The exposure's cover is in question")
            .Describe("Το νέο στιγμιότυπο που υιοθετήθηκε δεν καλύπτει την έκθεση· δεν επιτρέπονται νέες πληρωμές μέχρι απόφαση κάλυψης.", "The adopted snapshot no longer covers the exposure; no new payments until a coverage decision."),
        ErrorDefinition.For(ModuleCode.CLM, "COVERAGE-DENIED", 422, "Η κάλυψη της έκθεσης έχει απορριφθεί", "Cover for the exposure was denied")
            .Describe("Απόφαση κάλυψης απέρριψε την έκθεση· δεν επιτρέπονται νέες πληρωμές.", "A coverage decision denied the exposure; no new payments."),
        ErrorDefinition.For(ModuleCode.CLM, "SIU-HOLD", 422, "Η ζημία τελεί υπό κράτηση ΥΕΔ", "The claim is on SIU hold")
            .Describe("Ανοιχτή υπόθεση της Υπηρεσίας Ερευνών Απάτης κρατά τη ζημία· δεν επιτρέπονται νέες πληρωμές μέχρι την άρση.", "An open SIU case holds the claim; no new payments until it is released."),
        ErrorDefinition.For(ModuleCode.CLM, "SIU-NOT-OPEN", 422, "Η υπόθεση ΥΕΔ δεν είναι ανοιχτή", "The SIU case is not open")
            .Describe("Η υπόθεση έχει ήδη ολοκληρωθεί ή δεν ανήκει στη ζημία.", "The case is already concluded or does not belong to the claim."),
        ErrorDefinition.For(ModuleCode.CLM, "SIU-ACCESS", 403, "Δεν έχετε πρόσβαση στην υπόθεση ΥΕΔ", "No access to the SIU case")
            .Describe("Η υπόθεση ΥΕΔ είναι περιορισμένη στο προσωπικό της υπηρεσίας.", "The SIU case is restricted to SIU staff."),
        ErrorDefinition.For(ModuleCode.CLM, "FS-DISABLED", 422, "Ο Φιλικός Διακανονισμός δεν είναι διαθέσιμος", "Friendly Settlement is not available")
            .Describe("Η δυνατότητα είναι ανενεργή για τη δικαιοδοσία ή δεν υπάρχει προσαρμογέας εκκαθάρισης.", "The capability is off for the jurisdiction or no clearing adapter is bound."),
        ErrorDefinition.For(ModuleCode.CLM, "RECOVERY-STATE", 422, "Η ενέργεια δεν επιτρέπεται στην τρέχουσα κατάσταση της ανάκτησης", "The action is not allowed in the recovery state")
            .Describe("Δείτε το διάγραμμα καταστάσεων της ανάκτησης (Ανοιχτή, Αξιωθείσα, Αμφισβητούμενη, Συμφωνημένη, Κλειστή).", "See the recovery state model (Open, Demanded, Disputed, Agreed, Closed, Written off)."),
        ErrorDefinition.For(ModuleCode.CLM, "ALLOCATION", 422, "Μη έγκυρη κατανομή ανάκτησης", "The recovery allocation is invalid")
            .Describe("Η κατανομή πρέπει να αθροίζει στο ποσό και να αναφέρεται σε εκθέσεις της ζημίας.", "The allocation must sum to the amount and name exposures of the claim."),
        ErrorDefinition.For(ModuleCode.CLM, "MTPL-CLOCKS-REQUIRED", 422, "Οι νόμιμες προθεσμίες ΑΠΟ δεν έχουν επιβεβαιωθεί", "MTPL statutory clocks are not confirmed")
            .Describe("Στην παραγωγή δεν δημιουργούνται εκθέσεις αστικής ευθύνης τρίτων μέχρι να επιβεβαιωθούν νομικά οι τιμές των προθεσμιών.", "Production does not create third-party MTPL exposures until the statutory clock values are Verified or from a secondary source (OQ-008)."),
        ErrorDefinition.For(ModuleCode.CLM, "NOT-STOPPABLE", 422, "Η πληρωμή δεν μπορεί πλέον να σταματήσει", "The payment can no longer be stopped")
            .Describe("Η εντολή έχει ήδη εκτελεστεί ή εκκαθαριστεί στην τράπεζα· δεν ακυρώνεται. Αναμείνατε επιστροφή ή ξεκινήστε ανάκτηση.", "The disbursement has been executed or cleared; it cannot be stopped. Wait for a return or start a recovery."),
        ErrorDefinition.For(ModuleCode.CLM, "NOT-AVAILABLE", 501, "Η λειτουργία δεν είναι ακόμη διαθέσιμη", "The operation is not available yet")
            .Describe("Η λειτουργία ανήκει σε επόμενο πακέτο εργασιών.", "The operation belongs to a later work package."),
        ErrorDefinition.For(ModuleCode.CLM, "IMPORT-VALIDATION", 422, "Μη έγκυρη εισαγωγή από το παλιό σύστημα", "The legacy import is not valid")
            .Describe("Η εγγραφή του παλιού συστήματος δεν περνά τους ίδιους ελέγχους με τη ζωντανή καταχώριση.", "The legacy record fails the same checks as a live entry; see the detail."),
        ErrorDefinition.For(ModuleCode.CLM, "REVERSE-LIVE-ACTIVITY", 422, "Η αναίρεση της δέσμης μπλοκάρεται από δραστηριότητα", "Live activity blocks the batch reversal")
            .Describe("Μια εισαγμένη ζημία έχει κίνηση από την εισαγωγή· δεν αφαιρείται τίποτα.", "An imported claim has activity since the import; nothing is removed."),
    ];
}
