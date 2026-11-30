using CoreIns.Modules.Underwriting.Authority;
using CoreIns.Modules.Underwriting.Commands;
using CoreIns.Modules.Underwriting.Contracts;
using CoreIns.Modules.Underwriting.Contracts.Api;
using CoreIns.Modules.Underwriting.Domain;
using CoreIns.Modules.Underwriting.Persistence;
using CoreIns.Modules.Underwriting.Queries;
using CoreIns.Modules.Underwriting.Services;
using CoreIns.Platform;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Persistence;
using CoreIns.SharedKernel.Identifiers;
using FluentValidation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Modules.Underwriting;

/// <summary>
/// Composition entry point of the Underwriting module (PRD-04). SL-RAT-UW slice: the evaluation runtime on the shared
/// rule engine (illustrative rule set), the decision record and the issue lifecycle with decisions (uw.Issue.decide under
/// UW.ISSUE_APPROVAL authority; an approval holds while the fingerprint of the risk facts is unchanged). Referral routing,
/// conditions, declines with refusal documents and authoring screens are later work packages.
/// </summary>
public static class UnderwritingModule
{
    /// <summary>PostgreSQL schema owned by this module. No other module reads it.</summary>
    public const string Schema = "uw";

    /// <summary>All PostgreSQL schemas owned by this module, created by the migrate job.</summary>
    public static IReadOnlyList<string> Schemas { get; } = [Schema];

    /// <summary>The module database for the migrate job: EF Core migrations of <c>uw</c>, then SELECT/INSERT/UPDATE for the app role (no DELETE).</summary>
    public static IReadOnlyList<ModuleDatabaseDefinition> Databases { get; } =
        [ModuleDbContextRegistration.Define<UnderwritingDbContext>(ModuleCode.UW, Schema)];

    /// <summary>Registers the module's services: DbContext, store, command, in-process contracts, error definitions.</summary>
    public static IServiceCollection AddUnderwritingModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<UnderwritingOptions>().Bind(configuration.GetSection(UnderwritingOptions.Section));
        services.AddModuleDbContext<UnderwritingDbContext>(Schema);
        services.AddScoped<UnderwritingStore>();

        services.AddScoped<IValidator<EvaluateRules>, EvaluateRulesValidator>();
        services.AddCommandAuditor<EvaluateRules, RulesEvaluateResponse, EvaluateRulesAuditor>();
        services.AddCommand<EvaluateRules, RulesEvaluateResponse, EvaluateRulesHandler>(CommandDescriptor.For("uw.Rules.evaluate") with { SupportsDryRun = true });

        services.AddScoped<RuleSetAuthoringStore>();
        services.AddScoped<RuleSetAuthoringSupport>();
        services.AddScoped<RuleSetAuthoringQueries>();
        services.AddScoped<IValidator<CreateRuleSet>, CreateRuleSetValidator>();
        services.AddScoped<IValidator<DraftRuleSet>, DraftRuleSetValidator>();
        services.AddScoped<IValidator<EditRuleSet>, EditRuleSetValidator>();
        services.AddScoped<IValidator<ImportRuleSet>, ImportRuleSetValidator>();
        services.AddCommandAuditor<CreateRuleSet, RuleSetAuthoringResponse, RuleSetAuthoringAuditor<CreateRuleSet>>();
        services.AddCommandAuditor<DraftRuleSet, RuleSetAuthoringResponse, RuleSetAuthoringAuditor<DraftRuleSet>>();
        services.AddCommandAuditor<EditRuleSet, RuleSetAuthoringResponse, RuleSetAuthoringAuditor<EditRuleSet>>();
        services.AddCommandAuditor<ImportRuleSet, RuleSetAuthoringResponse, RuleSetAuthoringAuditor<ImportRuleSet>>();
        services.AddCommand<CreateRuleSet, RuleSetAuthoringResponse, CreateRuleSetHandler>(CommandDescriptor.For("uw.RuleSet.create"));
        services.AddCommand<DraftRuleSet, RuleSetAuthoringResponse, DraftRuleSetHandler>(CommandDescriptor.For("uw.RuleSet.draft"));
        services.AddCommand<EditRuleSet, RuleSetAuthoringResponse, EditRuleSetHandler>(CommandDescriptor.For("uw.RuleSet.edit"));
        services.AddCommand<ImportRuleSet, RuleSetAuthoringResponse, ImportRuleSetHandler>(CommandDescriptor.For("uw.RuleSet.import"));

        services.AddScoped<RuleSetReleaseSupport>();
        services.AddScoped<IValidator<SubmitRuleSet>, SubmitRuleSetValidator>();
        services.AddScoped<IValidator<ApproveRuleSet>, ApproveRuleSetValidator>();
        services.AddScoped<IValidator<ScheduleRuleSet>, ScheduleRuleSetValidator>();
        services.AddCommandAuditor<SubmitRuleSet, RuleSetReleaseResponse, RuleSetReleaseAuditor<SubmitRuleSet>>();
        services.AddCommandAuditor<ApproveRuleSet, RuleSetReleaseResponse, RuleSetReleaseAuditor<ApproveRuleSet>>();
        services.AddCommandAuditor<ScheduleRuleSet, RuleSetReleaseResponse, RuleSetReleaseAuditor<ScheduleRuleSet>>();
        services.AddCommand<SubmitRuleSet, RuleSetReleaseResponse, SubmitRuleSetHandler>(CommandDescriptor.For("uw.RuleSet.submit"));
        services.AddCommand<ApproveRuleSet, RuleSetReleaseResponse, ApproveRuleSetHandler>(CommandDescriptor.For("uw.RuleSet.approve"));
        services.AddCommand<ScheduleRuleSet, RuleSetReleaseResponse, ScheduleRuleSetHandler>(CommandDescriptor.For("uw.RuleSet.schedule"));

        services.AddScoped<IssueTypeStore>();
        services.AddScoped<IssueTypeQueries>();
        services.AddScoped<IValidator<UpsertIssueType>, UpsertIssueTypeValidator>();
        services.AddCommandAuditor<UpsertIssueType, IssueTypeItem, UpsertIssueTypeAuditor>();
        services.AddCommand<UpsertIssueType, IssueTypeItem, UpsertIssueTypeHandler>(CommandDescriptor.For("uw.IssueType.upsert"));

        services.AddUnderwritingAuthorityTypes();
        services.AddScoped<IValidator<DecideIssues>, DecideIssuesValidator>();
        services.AddCommandAuditor<DecideIssues, IssueDecideResponse, DecideIssuesAuditor>();
        services.AddCommand<DecideIssues, IssueDecideResponse, DecideIssuesHandler>(CommandDescriptor.For("uw.Issue.decide") with { SupportsDryRun = true });
        services.AddScoped<UnderwritingIssueQueries>();

        // BO-UW-04: issue lifecycle (reopen, manual issues, close).
        services.AddScoped<IssueLifecycleStore>();
        services.AddScoped<IssueLifecycleSupport>();
        services.AddScoped<IValidator<ReopenIssue>, ReopenIssueValidator>();
        services.AddScoped<IValidator<AddManualIssue>, AddManualIssueValidator>();
        services.AddScoped<IValidator<CloseIssue>, CloseIssueValidator>();
        services.AddCommandAuditor<ReopenIssue, IssueReopenResponse, IssueLifecycleAuditor<ReopenIssue, IssueReopenResponse>>();
        services.AddCommandAuditor<AddManualIssue, IssueAddManualResponse, IssueLifecycleAuditor<AddManualIssue, IssueAddManualResponse>>();
        services.AddCommandAuditor<CloseIssue, IssueCloseResponse, IssueLifecycleAuditor<CloseIssue, IssueCloseResponse>>();
        services.AddCommand<ReopenIssue, IssueReopenResponse, ReopenIssueHandler>(CommandDescriptor.For("uw.Issue.reopen"));
        services.AddCommand<AddManualIssue, IssueAddManualResponse, AddManualIssueHandler>(CommandDescriptor.For("uw.Issue.addManual"));
        services.AddCommand<CloseIssue, IssueCloseResponse, CloseIssueHandler>(CommandDescriptor.For("uw.Issue.close"));

        // BO-UW-03: batch evaluation (no effect on jobs) and the issue reads.
        services.AddScoped<IValidator<EvaluateRulesBatch>, EvaluateRulesBatchValidator>();
        services.AddCommandAuditor<EvaluateRulesBatch, RulesEvaluateBatchResponse, EvaluateRulesBatchAuditor>();
        services.AddCommand<EvaluateRulesBatch, RulesEvaluateBatchResponse, EvaluateRulesBatchHandler>(CommandDescriptor.For("uw.Rules.evaluateBatch") with { SupportsDryRun = true });
        services.AddScoped<IssueReads>();
        services.AddScoped<IssueReadQueries>();
        services.AddScoped<DecisionEligibility>();
        services.AddScoped<ReferralReads>();

        // BO-UW-05: referral commands and the review lock.
        services.AddScoped<ReferralStateStore>();
        services.AddScoped<ReferralSupport>();
        services.AddScoped<ReferralAuditNotes>();
        services.AddScoped<UwWorkTasks>();
        services.AddScoped<IValidator<RequestReferral>, RequestReferralValidator>();
        services.AddScoped<IValidator<WithdrawReferral>, WithdrawReferralValidator>();
        services.AddScoped<IValidator<ReferReferralUp>, ReferReferralUpValidator>();
        services.AddScoped<IValidator<RequestReferralInformation>, RequestReferralInformationValidator>();
        services.AddCommandAuditor<RequestReferral, ReferralRequestResponse, ReferralAuditor<RequestReferral, ReferralRequestResponse>>();
        services.AddCommandAuditor<WithdrawReferral, ReferralWithdrawResponse, ReferralAuditor<WithdrawReferral, ReferralWithdrawResponse>>();
        services.AddCommandAuditor<ReferReferralUp, ReferralReferUpResponse, ReferralAuditor<ReferReferralUp, ReferralReferUpResponse>>();
        services.AddCommandAuditor<RequestReferralInformation, ReferralRequestInformationResponse, ReferralAuditor<RequestReferralInformation, ReferralRequestInformationResponse>>();
        services.AddCommandAuditor<LockReview, ReviewLockResponse, ReferralAuditor<LockReview, ReviewLockResponse>>();
        services.AddCommandAuditor<ReleaseReview, ReviewReleaseResponse, ReferralAuditor<ReleaseReview, ReviewReleaseResponse>>();
        services.AddCommand<RequestReferral, ReferralRequestResponse, RequestReferralHandler>(CommandDescriptor.For("uw.Referral.request"));
        services.AddCommand<WithdrawReferral, ReferralWithdrawResponse, WithdrawReferralHandler>(CommandDescriptor.For("uw.Referral.withdraw"));
        services.AddCommand<ReferReferralUp, ReferralReferUpResponse, ReferReferralUpHandler>(CommandDescriptor.For("uw.Referral.referUp"));
        services.AddCommand<RequestReferralInformation, ReferralRequestInformationResponse, RequestReferralInformationHandler>(CommandDescriptor.For("uw.Referral.requestInformation"));
        services.AddCommand<LockReview, ReviewLockResponse, LockReviewHandler>(CommandDescriptor.For("uw.Review.lock"));
        services.AddCommand<ReleaseReview, ReviewReleaseResponse, ReleaseReviewHandler>(CommandDescriptor.For("uw.Review.release"));
        services.AddScoped<ReferralQueries>();

        // BO-UW-07: declines, review of automated declines, refusal register.
        services.AddScoped<DeclineStore>();
        services.AddScoped<DeclineSupport>();
        services.AddScoped<DeclineQueries>();
        services.AddScoped<IValidator<CreateDecline>, CreateDeclineValidator>();
        services.AddScoped<IValidator<RequestDeclineReview>, RequestDeclineReviewValidator>();
        services.AddScoped<IValidator<DecideDeclineReview>, DecideDeclineReviewValidator>();
        services.AddScoped<IValidator<ExportRefusalRegister>, ExportRefusalRegisterValidator>();
        services.AddCommandAuditor<CreateDecline, DeclineCreateResponse, DeclineAuditor<CreateDecline, DeclineCreateResponse>>();
        services.AddCommandAuditor<RequestDeclineReview, DeclineRequestReviewResponse, DeclineAuditor<RequestDeclineReview, DeclineRequestReviewResponse>>();
        services.AddCommandAuditor<DecideDeclineReview, DeclineDecideReviewResponse, DeclineAuditor<DecideDeclineReview, DeclineDecideReviewResponse>>();
        services.AddCommandAuditor<ExportRefusalRegister, RefusalRegisterExportResponse, ExportRefusalRegisterAuditor>();
        services.AddCommand<CreateDecline, DeclineCreateResponse, CreateDeclineHandler>(CommandDescriptor.For("uw.Decline.create") with { SupportsDryRun = true });
        services.AddCommand<RequestDeclineReview, DeclineRequestReviewResponse, RequestDeclineReviewHandler>(CommandDescriptor.For("uw.Decline.requestReview"));
        services.AddCommand<DecideDeclineReview, DeclineDecideReviewResponse, DecideDeclineReviewHandler>(CommandDescriptor.For("uw.Decline.decideReview"));
        services.AddCommand<ExportRefusalRegister, RefusalRegisterExportResponse, ExportRefusalRegisterHandler>(CommandDescriptor.For("uw.RefusalRegister.export"));

        // BO-UW-08: contingencies (conditions on a term, due-date job, blocking-status gate).
        services.AddScoped<ContingencyStore>();
        services.AddScoped<ContingencySupport>();
        services.AddScoped<ContingencyQueries>();
        services.AddSingleton<ContingencySweepRunner>();
        services.AddHostedService<BuiltInRuleSetSeeder>();
        if (string.Equals(configuration["APP_ROLE"], "worker", StringComparison.OrdinalIgnoreCase) && configuration.GetValue("Underwriting:ContingencySweepEnabled", true))
        {
            services.AddHostedService<ContingencySweeper>();
        }

        services.AddScoped<IValidator<CreateContingency>, CreateContingencyValidator>();
        services.AddScoped<IValidator<UpdateContingency>, UpdateContingencyValidator>();
        services.AddScoped<IValidator<SatisfyContingency>, SatisfyContingencyValidator>();
        services.AddScoped<IValidator<WaiveContingency>, WaiveContingencyValidator>();
        services.AddScoped<IValidator<ExtendContingency>, ExtendContingencyValidator>();
        services.AddScoped<IValidator<ApplyContingencyConsequence>, ApplyContingencyConsequenceValidator>();
        services.AddCommandAuditor<CreateContingency, ContingencyCreateResponse, ContingencyAuditor<CreateContingency, ContingencyCreateResponse>>();
        services.AddCommandAuditor<UpdateContingency, ContingencyUpdateResponse, ContingencyAuditor<UpdateContingency, ContingencyUpdateResponse>>();
        services.AddCommandAuditor<SatisfyContingency, ContingencySatisfyResponse, ContingencyAuditor<SatisfyContingency, ContingencySatisfyResponse>>();
        services.AddCommandAuditor<WaiveContingency, ContingencyWaiveResponse, ContingencyAuditor<WaiveContingency, ContingencyWaiveResponse>>();
        services.AddCommandAuditor<ExtendContingency, ContingencyExtendResponse, ContingencyAuditor<ExtendContingency, ContingencyExtendResponse>>();
        services.AddCommandAuditor<ApplyContingencyConsequence, ContingencyApplyConsequenceResponse, ContingencyAuditor<ApplyContingencyConsequence, ContingencyApplyConsequenceResponse>>();
        services.AddCommand<CreateContingency, ContingencyCreateResponse, CreateContingencyHandler>(CommandDescriptor.For("uw.Contingency.create") with { SupportsDryRun = true });
        services.AddCommand<UpdateContingency, ContingencyUpdateResponse, UpdateContingencyHandler>(CommandDescriptor.For("uw.Contingency.update"));
        services.AddCommand<SatisfyContingency, ContingencySatisfyResponse, SatisfyContingencyHandler>(CommandDescriptor.For("uw.Contingency.satisfy"));
        services.AddCommand<WaiveContingency, ContingencyWaiveResponse, WaiveContingencyHandler>(CommandDescriptor.For("uw.Contingency.waive"));
        services.AddCommand<ExtendContingency, ContingencyExtendResponse, ExtendContingencyHandler>(CommandDescriptor.For("uw.Contingency.extend"));
        services.AddCommand<ApplyContingencyConsequence, ContingencyApplyConsequenceResponse, ApplyContingencyConsequenceHandler>(
            CommandDescriptor.For("uw.Contingency.applyConsequence") with { SupportsDryRun = true });
        services.AddCommand<SweepContingencies, int, SweepContingenciesHandler>(CommandDescriptor.For("uw.Contingency.sweep") with { RequiresIdempotencyKey = false, Idempotent = false });
        services.AddScoped<IUnderwritingContingencyService, UnderwritingContingencyService>();

        // BO-UW-09: policy holds (Draft, Active, Released), their impact on in-force business and the accumulation check.
        services.AddScoped<PolicyHoldStore>();
        services.AddScoped<PolicyHoldSupport>();
        services.AddScoped<PolicyHoldQueries>();
        services.AddScoped<HoldGate>();
        services.AddScoped<IValidator<CreatePolicyHold>, CreatePolicyHoldValidator>();
        services.AddScoped<IValidator<UpdatePolicyHold>, UpdatePolicyHoldValidator>();
        services.AddScoped<IValidator<CopyPolicyHold>, CopyPolicyHoldValidator>();
        services.AddScoped<IValidator<ActivatePolicyHold>, ActivatePolicyHoldValidator>();
        services.AddScoped<IValidator<ReleasePolicyHold>, ReleasePolicyHoldValidator>();
        services.AddCommandAuditor<CreatePolicyHold, PolicyHoldCreateResponse, PolicyHoldAuditor<CreatePolicyHold, PolicyHoldCreateResponse>>();
        services.AddCommandAuditor<UpdatePolicyHold, PolicyHoldUpdateResponse, PolicyHoldAuditor<UpdatePolicyHold, PolicyHoldUpdateResponse>>();
        services.AddCommandAuditor<CopyPolicyHold, PolicyHoldCopyResponse, PolicyHoldAuditor<CopyPolicyHold, PolicyHoldCopyResponse>>();
        services.AddCommandAuditor<ActivatePolicyHold, PolicyHoldActivateResponse, PolicyHoldAuditor<ActivatePolicyHold, PolicyHoldActivateResponse>>();
        services.AddCommandAuditor<ReleasePolicyHold, PolicyHoldReleaseResponse, PolicyHoldAuditor<ReleasePolicyHold, PolicyHoldReleaseResponse>>();
        services.AddCommand<CreatePolicyHold, PolicyHoldCreateResponse, CreatePolicyHoldHandler>(CommandDescriptor.For("uw.PolicyHold.create"));
        services.AddCommand<UpdatePolicyHold, PolicyHoldUpdateResponse, UpdatePolicyHoldHandler>(CommandDescriptor.For("uw.PolicyHold.update"));
        services.AddCommand<CopyPolicyHold, PolicyHoldCopyResponse, CopyPolicyHoldHandler>(CommandDescriptor.For("uw.PolicyHold.copy"));
        services.AddCommand<ActivatePolicyHold, PolicyHoldActivateResponse, ActivatePolicyHoldHandler>(CommandDescriptor.For("uw.PolicyHold.activate"));
        services.AddCommand<ReleasePolicyHold, PolicyHoldReleaseResponse, ReleasePolicyHoldHandler>(CommandDescriptor.For("uw.PolicyHold.release"));
        services.AddScoped<IUnderwritingPolicyHoldService, UnderwritingPolicyHoldService>();
        services.AddScoped<IUnderwritingAccumulationService, UnderwritingAccumulationService>();

        // BO-UW-13: renewal directions (renew, renew with conditions, non-renew) and disclosure findings.
        services.AddScoped<RenewalDirectionStore>();
        services.AddScoped<RenewalDirectionSupport>();
        services.AddScoped<RenewalDirectionQueries>();
        services.AddScoped<DisclosureFindingStore>();
        services.AddScoped<DisclosureFindingSupport>();
        services.AddScoped<DisclosureFindingQueries>();
        services.AddScoped<IValidator<SetRenewalDirection>, SetRenewalDirectionValidator>();
        services.AddScoped<IValidator<BulkSetRenewalDirection>, BulkSetRenewalDirectionValidator>();
        services.AddScoped<IValidator<RecordDisclosureFinding>, RecordDisclosureFindingValidator>();
        services.AddScoped<IValidator<DecideDisclosureFinding>, DecideDisclosureFindingValidator>();
        services.AddCommandAuditor<SetRenewalDirection, RenewalDirectionSetResponse, RenewalDirectionAuditor<SetRenewalDirection, RenewalDirectionSetResponse>>();
        services.AddCommandAuditor<BulkSetRenewalDirection, RenewalDirectionBulkSetResponse, RenewalDirectionAuditor<BulkSetRenewalDirection, RenewalDirectionBulkSetResponse>>();
        services.AddCommandAuditor<RecordDisclosureFinding, DisclosureFindingRecordResponse, DisclosureFindingAuditor<RecordDisclosureFinding, DisclosureFindingRecordResponse>>();
        services.AddCommandAuditor<DecideDisclosureFinding, DisclosureFindingDecideResponse, DisclosureFindingAuditor<DecideDisclosureFinding, DisclosureFindingDecideResponse>>();
        services.AddCommand<SetRenewalDirection, RenewalDirectionSetResponse, SetRenewalDirectionHandler>(CommandDescriptor.For("uw.RenewalDirection.set") with { SupportsDryRun = true });
        services.AddCommand<BulkSetRenewalDirection, RenewalDirectionBulkSetResponse, BulkSetRenewalDirectionHandler>(CommandDescriptor.For("uw.RenewalDirection.bulkSet") with { SupportsDryRun = true });
        services.AddCommand<RecordDisclosureFinding, DisclosureFindingRecordResponse, RecordDisclosureFindingHandler>(CommandDescriptor.For("uw.DisclosureFinding.record"));
        services.AddCommand<DecideDisclosureFinding, DisclosureFindingDecideResponse, DecideDisclosureFindingHandler>(CommandDescriptor.For("uw.DisclosureFinding.decide") with { SupportsDryRun = true });
        services.AddScoped<IUnderwritingRenewalDirectionService, UnderwritingRenewalDirectionService>();
        services.AddScoped<IUnderwritingDisclosureFindingService, UnderwritingDisclosureFindingService>();

        // BO-UW-10: external reports (provider connectors), inspections and valuation from the PFC reference tables.
        services.AddScoped<ExternalReportStore>();
        services.AddScoped<ExternalReportSupport>();
        services.AddScoped<ExternalReportQueries>();
        services.AddSingleton<IExternalReportProvider, RecordedFixtureReportProvider>();
        services.AddScoped<IValidator<OrderExternalReport>, OrderExternalReportValidator>();
        services.AddScoped<IValidator<ReorderExternalReport>, ReorderExternalReportValidator>();
        services.AddScoped<IValidator<CancelExternalReport>, CancelExternalReportValidator>();
        services.AddCommandAuditor<OrderExternalReport, ExternalReportOrderResponse, ExternalReportAuditor<OrderExternalReport, ExternalReportOrderResponse>>();
        services.AddCommandAuditor<ReorderExternalReport, ExternalReportReorderResponse, ExternalReportAuditor<ReorderExternalReport, ExternalReportReorderResponse>>();
        services.AddCommandAuditor<CancelExternalReport, ExternalReportCancelResponse, ExternalReportAuditor<CancelExternalReport, ExternalReportCancelResponse>>();
        services.AddCommand<OrderExternalReport, ExternalReportOrderResponse, OrderExternalReportHandler>(CommandDescriptor.For("uw.ExternalReport.order"));
        services.AddCommand<ReorderExternalReport, ExternalReportReorderResponse, ReorderExternalReportHandler>(CommandDescriptor.For("uw.ExternalReport.reorder"));
        services.AddCommand<CancelExternalReport, ExternalReportCancelResponse, CancelExternalReportHandler>(CommandDescriptor.For("uw.ExternalReport.cancel"));
        services.AddScoped<IUnderwritingExternalReportService, UnderwritingExternalReportService>();
        services.AddScoped<InspectionStore>();
        services.AddScoped<InspectionSupport>();
        services.AddScoped<InspectionQueries>();
        services.AddScoped<IValidator<OrderInspection>, OrderInspectionValidator>();
        services.AddScoped<IValidator<SubmitInspectionResult>, SubmitInspectionResultValidator>();
        services.AddScoped<IValidator<CompleteInspection>, CompleteInspectionValidator>();
        services.AddCommandAuditor<OrderInspection, InspectionOrderResponse, InspectionAuditor<OrderInspection, InspectionOrderResponse>>();
        services.AddCommandAuditor<SubmitInspectionResult, InspectionSubmitResultResponse, InspectionAuditor<SubmitInspectionResult, InspectionSubmitResultResponse>>();
        services.AddCommandAuditor<CompleteInspection, InspectionCompleteResponse, InspectionAuditor<CompleteInspection, InspectionCompleteResponse>>();
        services.AddCommand<OrderInspection, InspectionOrderResponse, OrderInspectionHandler>(CommandDescriptor.For("uw.Inspection.order"));
        services.AddCommand<SubmitInspectionResult, InspectionSubmitResultResponse, SubmitInspectionResultHandler>(CommandDescriptor.For("uw.Inspection.submitResult"));
        services.AddCommand<CompleteInspection, InspectionCompleteResponse, CompleteInspectionHandler>(CommandDescriptor.For("uw.Inspection.complete"));
        services.AddScoped<IValidator<ComputeValuation>, ComputeValuationValidator>();
        services.AddCommandAuditor<ComputeValuation, ValuationComputeResponse, ValuationAuditor>();
        services.AddCommand<ComputeValuation, ValuationComputeResponse, ComputeValuationHandler>(CommandDescriptor.For("uw.Valuation.compute"));

        services.AddScoped<IUnderwritingRulesService, UnderwritingRulesService>();
        services.AddScoped<IUnderwritingIssueService, UnderwritingIssueService>();

        services.AddSingleton<CoreIns.SharedKernel.Dsar.IDsarParticipant, CoreIns.Modules.Underwriting.Services.Dsar.UnderwritingDsarParticipant>();
        services.AddErrorDefinitions(Errors);
        return services;
    }

    /// <summary>Status, bilingual title and description of every UW-ERR code the module raises (RFC 9457, D-API-15).</summary>
    internal static ErrorDefinition[] Errors { get; } =
    [
        ErrorDefinition.For(ModuleCode.UW, "RULESET-UNRESOLVED", 422, "Δεν βρέθηκε ενεργό σύνολο κανόνων αναδοχής", "No underwriting rule set is active")
            .Describe("Δεν υπάρχει ενεργό σύνολο κανόνων για το προϊόν και την ημερομηνία.", "There is no active rule set for the product and date."),
        ErrorDefinition.For(ModuleCode.UW, "SNAPSHOT", 422, "Το στιγμιότυπο κινδύνου δεν είναι έγκυρο", "The risk snapshot is not valid")
            .Describe("Λείπουν στοιχεία κινδύνου ή έχουν λάθος μορφή.", "Risk data is missing or malformed."),
        ErrorDefinition.For(ModuleCode.UW, "EVAL-UNAVAILABLE", 503, "Η αξιολόγηση κανόνων δεν είναι διαθέσιμη", "Rule evaluation is unavailable", retryable: true)
            .Describe("Ο υπολογισμός των κανόνων απέτυχε· δοκιμάστε ξανά.", "Rule evaluation failed; try again."),
        ErrorDefinition.For(ModuleCode.UW, "NOT-AVAILABLE", 501, "Η λειτουργία δεν είναι ακόμη διαθέσιμη", "The operation is not available yet")
            .Describe("Η λειτουργία ανήκει σε επόμενο πακέτο εργασιών.", "The operation belongs to a later work package."),
        ErrorDefinition.For(ModuleCode.UW, "HUMAN-DECISION-REQUIRED", 422, "Την απόφαση πρέπει να την πάρει άνθρωπος", "A person must take this decision")
            .Describe("Ζητήματα ανάληψης αποφασίζονται μόνο από χρήστη, ποτέ από υπηρεσία ή AI.", "Underwriting issues are decided only by a person, never by a service or AI."),
        ErrorDefinition.For(ModuleCode.UW, "SOD", 403, "Δεν μπορείτε να αποφασίσετε για εργασία που χειριστήκατε", "You cannot decide on a job you handled")
            .Describe(
                "Όποιος έκανε την προσφορά ή τη σύναψη της εργασίας δεν αποφασίζει για τα ζητήματά της· ζητήστε την από άλλο ανάδοχο με εξουσιοδότηση.",
                "Whoever quoted or bound the job may not decide its issues; ask another underwriter with authority."),
        ErrorDefinition.For(ModuleCode.UW, "AUTHORITY-REFER", 403, "Απαιτείται υψηλότερη εξουσιοδότηση", "Higher authority is needed")
            .Describe("Η απόφαση υπερβαίνει την εξουσιοδότησή σας· παραπέμψτε τη στον ρόλο που αναφέρεται.", "The decision is above your authority; refer it to the role named."),
        ErrorDefinition.For(ModuleCode.UW, "ISSUE-TRANSITION", 422, "Το ζήτημα δεν μπορεί να αλλάξει έτσι", "The issue cannot change this way")
            .Describe("Μόνο ανοιχτό ζήτημα μπορεί να εγκριθεί ή να απορριφθεί.", "Only an Open issue can be approved or rejected."),
        ErrorDefinition.For(ModuleCode.UW, "RULESET-NOT-FOUND", 404, "Δεν βρέθηκε το σύνολο κανόνων", "The rule set was not found")
            .Describe("Δεν υπάρχει σύνολο κανόνων με αυτόν τον κωδικό και αυτή την έκδοση.", "There is no rule set with this code and version."),
        ErrorDefinition.For(ModuleCode.UW, "RULESET-STATE", 409, "Η έκδοση δεν είναι πρόχειρη", "The version is not a draft")
            .Describe("Μόνο πρόχειρη έκδοση μπορεί να τροποποιηθεί.", "Only a draft version can be edited."),
        ErrorDefinition.For(ModuleCode.UW, "RULESET-EXISTS", 409, "Το σύνολο κανόνων υπάρχει ήδη", "The rule set already exists")
            .Describe("Υπάρχει ήδη σύνολο κανόνων με αυτόν τον κωδικό και αυτή την έκδοση.", "A rule set with this code and version already exists."),
        ErrorDefinition.For(ModuleCode.UW, "RULE-UNTESTED", 422, "Υπάρχει κανόνας χωρίς δοκιμή", "A rule has no test case")
            .Describe("Κάθε κανόνας πρέπει να αναμένεται να ενεργοποιείται σε τουλάχιστον μία δοκιμαστική περίπτωση που περνά.", "Every rule must be expected to hit in at least one passing test case."),
        ErrorDefinition.For(ModuleCode.UW, "DUPLICATE", 409, "Ο τύπος ζητήματος υπάρχει ήδη", "The issue type already exists")
            .Describe("Στείλτε την τρέχουσα έκδοση εγγραφής για να τον αλλάξετε.", "Send the current record version to change it."),
        ErrorDefinition.For(ModuleCode.UW, "NOT-REFERRABLE", 422, "Η εργασία δεν μπορεί να παραπεμφθεί", "The job cannot be referred")
            .Describe("Η εργασία δεν έχει ανοιχτό ζήτημα ανάληψης ή η παραπομπή έχει αποσυρθεί.", "The job has no Open underwriting issue, or the referral was withdrawn."),
        ErrorDefinition.For(ModuleCode.UW, "LOCKED-BY-OTHER", 409, "Η παραπομπή εξετάζεται από άλλον αναδόχο", "Another underwriter is reviewing the referral", retryable: true)
            .Describe("Άλλος ανάδοχος κρατά το κλείδωμα εξέτασης· περιμένετε να λήξει ή ζητήστε από διευθυντή να το άρει.", "Another underwriter holds the review lock; wait for it to expire or ask a manager to break it."),
        ErrorDefinition.For(ModuleCode.UW, "REASON-REQUIRED", 422, "Απαιτείται αιτιολογία", "A reason is required")
            .Describe("Η άρση του κλειδώματος άλλου αναδόχου απαιτεί αιτιολογία.", "Breaking another underwriter's lock needs a reason."),
        ErrorDefinition.For(ModuleCode.UW, "AUTHORITY-DENIED", 403, "Δεν έχετε εξουσιοδότηση για την ενέργεια", "You are not authorised for this action")
            .Describe("Η ενέργεια επιτρέπεται μόνο στον αιτούντα ή σε διευθυντή ανάληψης.", "Only the requester or an underwriting manager may do this."),
        ErrorDefinition.For(ModuleCode.UW, "LIMIT-EXCEEDED", 422, "Η παρτίδα είναι πολύ μεγάλη", "The batch is too large")
            .Describe("Μια παρτίδα αξιολογεί έως 200 κινδύνους· χωρίστε την σε περισσότερα αιτήματα.", "A batch evaluates at most 200 risks; split it into several requests."),
        ErrorDefinition.For(ModuleCode.UW, "ISSUE-NOT-FOUND", 404, "Δεν βρέθηκε το ζήτημα", "The issue was not found")
            .Describe("Δεν υπάρχει ζήτημα με αυτό το αναγνωριστικό στη νομική οντότητά σας.", "There is no issue with this id in your legal entity."),
        ErrorDefinition.For(ModuleCode.UW, "DECLINE-NOT-FOUND", 404, "Δεν βρέθηκε η άρνηση", "The decline was not found")
            .Describe("Δεν υπάρχει άρνηση με αυτό το αναγνωριστικό στη νομική οντότητά σας.", "There is no decline with this id in your legal entity."),
        ErrorDefinition.For(ModuleCode.UW, "DECLINE-EXISTS", 409, "Υπάρχει ήδη άρνηση", "A decline already stands")
            .Describe("Η εργασία ή η αίτηση έχει ήδη ισχύουσα άρνηση· ανατρέψτε την πρώτα.", "The job or intake already has a standing decline; overturn it first."),
        ErrorDefinition.For(ModuleCode.UW, "DECLINE-STATE", 422, "Η άρνηση δεν μπορεί να αλλάξει έτσι", "The decline cannot change this way")
            .Describe("Η επανεξέταση αφορά αυτόματη άρνηση που δεν έχει ήδη επανεξεταστεί.", "A review applies to an automated decline that has not been reviewed yet."),
        ErrorDefinition.For(ModuleCode.UW, "CONTINGENCY-NOT-FOUND", 404, "Δεν βρέθηκε η αίρεση", "The contingency was not found")
            .Describe("Δεν υπάρχει αίρεση με αυτό το αναγνωριστικό στη νομική οντότητά σας.", "There is no contingency with this id in your legal entity."),
        ErrorDefinition.For(ModuleCode.UW, "CONTINGENCY-STATE", 422, "Η αίρεση δεν μπορεί να αλλάξει έτσι", "The contingency cannot change this way")
            .Describe("Μόνο ανοιχτή αίρεση αλλάζει· οι συνέπειες εφαρμόζονται μόνο σε εκπρόθεσμη αίρεση που έχει συνέπεια.", "Only an Open contingency changes; a consequence applies only to an overdue contingency that has one."),
        ErrorDefinition.For(ModuleCode.UW, "HOLD-NOT-FOUND", 404, "Δεν βρέθηκε η αναστολή", "The policy hold was not found")
            .Describe("Δεν υπάρχει αναστολή με αυτό το αναγνωριστικό στη νομική οντότητά σας.", "There is no policy hold with this id in your legal entity."),
        ErrorDefinition.For(ModuleCode.UW, "HOLD-STATE", 422, "Η αναστολή δεν μπορεί να αλλάξει έτσι", "The policy hold cannot change this way")
            .Describe("Αλλάζει μόνο πρόχειρη αναστολή· ενεργοποιείται μόνο πρόχειρη και αποδεσμεύεται μόνο ενεργή.", "Only a Draft hold changes; only a Draft hold is activated and only an Active one released."),
        ErrorDefinition.For(ModuleCode.UW, "CODE-DUPLICATE", 409, "Ο κωδικός υπάρχει ήδη", "The code exists already")
            .Describe("Υπάρχει ήδη αναστολή με αυτόν τον κωδικό.", "A policy hold with this code exists already."),
        ErrorDefinition.For(ModuleCode.UW, "RI-UNAVAILABLE", 503, "Τα δεδομένα συσσώρευσης δεν είναι διαθέσιμα", "Accumulation data is unavailable", retryable: true)
            .Describe("Δεν έχει οριστεί χωρητικότητα συσσώρευσης για τον κίνδυνο.", "No accumulation capacity is configured for the peril."),
        ErrorDefinition.For(ModuleCode.UW, "RENEWAL-DIRECTION-NOT-FOUND", 404, "Δεν βρέθηκε οδηγία ανανέωσης", "No renewal direction is set")
            .Describe("Δεν έχει οριστεί οδηγία ανανέωσης για την ασφαλιστική περίοδο.", "No renewal direction has been set for the term."),
        ErrorDefinition.For(ModuleCode.UW, "NOTICE-DEADLINE-PASSED", 422, "Η προθεσμία ειδοποίησης έχει παρέλθει", "The notice deadline has passed")
            .Describe("Η μη ανανέωση απαιτεί προειδοποίηση πριν τη λήξη· επιβεβαιώστε την καθυστέρηση για να συνεχίσετε.", "A non-renewal needs notice before the term ends; acknowledge the late notice to go on."),
        ErrorDefinition.For(ModuleCode.UW, "FINDING-NOT-FOUND", 404, "Δεν βρέθηκε το εύρημα", "The disclosure finding was not found")
            .Describe("Δεν υπάρχει εύρημα γνωστοποίησης με αυτό το αναγνωριστικό στη νομική οντότητά σας.", "There is no disclosure finding with this id in your legal entity."),
        ErrorDefinition.For(ModuleCode.UW, "FINDING-STATE", 422, "Το εύρημα έχει ήδη κριθεί", "The finding was decided already")
            .Describe("Μόνο εύρημα που έχει καταγραφεί μπορεί να κριθεί.", "Only a Recorded finding can be decided."),
        ErrorDefinition.For(ModuleCode.UW, "CONSENT-MISSING", 422, "Λείπει η συγκατάθεση του πελάτη", "The customer's consent is missing")
            .Describe("Μια εξωτερική αναφορά παραγγέλνεται μόνο με την αναφορά της συγκατάθεσης του πελάτη στην έρευνα.", "An external report is ordered only with the reference of the customer's consent to the enquiry."),
        ErrorDefinition.For(ModuleCode.UW, "PROVIDER-INACTIVE", 422, "Ο πάροχος αναφορών δεν είναι διαθέσιμος", "The report provider is not available")
            .Describe("Ο πάροχος δεν υπάρχει ή έχει απενεργοποιηθεί· επιλέξτε άλλον.", "The provider does not exist or has been switched off; choose another."),
        ErrorDefinition.For(ModuleCode.UW, "REPORT-NOT-FOUND", 404, "Δεν βρέθηκε η αναφορά", "The external report was not found")
            .Describe("Δεν υπάρχει εξωτερική αναφορά με αυτό το αναγνωριστικό στη νομική οντότητά σας.", "There is no external report with this id in your legal entity."),
        ErrorDefinition.For(ModuleCode.UW, "INSPECTION-NOT-FOUND", 404, "Δεν βρέθηκε η επιθεώρηση", "The inspection was not found")
            .Describe("Δεν υπάρχει επιθεώρηση με αυτό το αναγνωριστικό στη νομική οντότητά σας.", "There is no inspection with this id in your legal entity."),
        ErrorDefinition.For(ModuleCode.UW, "STATE", 422, "Η ενέργεια δεν επιτρέπεται στην τρέχουσα κατάσταση", "The action is not allowed in the current state")
            .Describe("Αναπαραγγελία γίνεται μόνο για αποτυχημένη αναφορά, ακύρωση μόνο πριν την παράδοση· το αποτέλεσμα επιθεώρησης υποβάλλεται μία φορά και ολοκληρώνεται μετά.", "A report is ordered again only after a failure and cancelled only before delivery; an inspection result is submitted once and completed after."),
        ErrorDefinition.For(ModuleCode.UW, "TABLE-UNRESOLVED", 422, "Δεν βρέθηκε πίνακας αναφοράς για την αποτίμηση", "No reference table resolves the valuation")
            .Describe("Ο πίνακας ομάδων μάρκας ή αξιών ομάδας δεν υπάρχει για την ημερομηνία, ή η μάρκα δεν περιλαμβάνεται.", "The make-group or group-value table does not exist for the date, or the make is not in it."),
        ErrorDefinition.For(ModuleCode.UW, "STALE", 409, "Το ζήτημα άλλαξε στο μεταξύ", "The issue changed meanwhile")
            .Describe("Φορτώστε ξανά το ζήτημα και αποφασίστε πάλι.", "Reload the issue and decide again."),
    ];
}
