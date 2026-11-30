using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;

namespace CoreIns.Modules.Policy.Persistence;

// Rows of the pol schema (PRD-05 §7.0/§7.1). Every row carries legal_entity_id. Jobs and quote versions are mutable
// working rows (record_version, optimistic concurrency). Policy facts are bitemporal: valid time [valid_from, valid_to)
// as instants (effective time, REQ-POL-041) and record time [recorded_from, recorded_to) (knownAt). Transactions and
// charge lines are append-only (no UPDATE grant, trigger rejects UPDATE/DELETE); a segment is never changed except to
// close its record period when it is superseded (REQ-POL-078).

/// <summary><c>pol.job</c>: a submission job (PRD-05 §7.1 Job).</summary>
internal sealed class JobRow
{
    public JobId JobId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public string Jurisdiction { get; set; } = string.Empty;

    public JobNumber JobNumber { get; set; }

    public string JobType { get; set; } = string.Empty;

    public string State { get; set; } = string.Empty;

    public bool Referred { get; set; }

    /// <summary>Policy id reserved at submission (ordering key of the job's events); the policy row exists once bound.</summary>
    public PolicyId PolicyId { get; set; }

    public PartyId PolicyholderPartyId { get; set; }

    public AccountId? AccountId { get; set; }

    public string ProductCode { get; set; } = string.Empty;

    public string ProductVersion { get; set; } = string.Empty;

    public string ArtefactHash { get; set; } = string.Empty;

    public string? RatingArtefactHash { get; set; }

    public string ResolutionHash { get; set; } = string.Empty;

    /// <summary>The PFC resolution manifest (jsonb).</summary>
    public string ResolutionManifest { get; set; } = "{}";

    public string Channel { get; set; } = string.Empty;

    public string? ProducerCode { get; set; }

    public string QuoteType { get; set; } = string.Empty;

    public Instant EffectiveAt { get; set; }

    public Instant ExpirationAt { get; set; }

    public string Currency { get; set; } = string.Empty;

    public int CurrentVersionNo { get; set; }

    public PolicyTransactionId? BoundTransactionId { get; set; }

    /// <summary>UW decline id when the job was declined (REQ-POL-156).</summary>
    public Guid? DeclineId { get; set; }

    public int RecordVersion { get; set; }

    public Instant CreatedAt { get; set; }

    public string CreatedBy { get; set; } = string.Empty;

    /// <summary>Every actor who created, edited, quoted or bound the job (SOD-UW-02 / BR-UW-013: they may not decide its UW issues).</summary>
    public List<string> Participants { get; set; } = [];

    public Instant UpdatedAt { get; set; }

    /// <summary>Target term of a PolicyChange or Cancellation job (one open job of each type per term).</summary>
    public PolicyTermId? TargetTermId { get; set; }

    /// <summary>Cancellation: the source from the MKT code list (REQ-POL-205).</summary>
    public string? CancellationSource { get; set; }

    /// <summary>Cancellation: Standard or Flat (<see cref="Domain.CancellationKind"/>).</summary>
    public string? CancellationKind { get; set; }

    /// <summary>Cancellation: the refund method resolved from the artefact by source.</summary>
    public string? RefundMethod { get; set; }

    /// <summary>Cancellation: the reason code.</summary>
    public string? ReasonCode { get; set; }

    /// <summary>Change: the head transaction the change was started on (bind refuses when it moved, POL-ERR-PREEMPTED).</summary>
    public PolicyTransactionId? BaseTransactionId { get; set; }

    /// <summary>Change: the risk tree of the term at the effective date as of <see cref="BaseTransactionId"/> (jsonb, contract RiskTree): the "original" of a rebase (BO-POL-04). Null on jobs started before it existed.</summary>
    public string? BaseRiskTree { get; set; }

    /// <summary>Renewal: the expiring term (one open renewal per term).</summary>
    public PolicyTermId? ExpiringTermId { get; set; }

    /// <summary>Renewal: how the customer accepted the offer.</summary>
    public string? AcceptanceChannel { get; set; }

    /// <summary>Renewal: when the offer was accepted.</summary>
    public Instant? AcceptedAt { get; set; }

    /// <summary>Renewal: who recorded the acceptance.</summary>
    public string? AcceptedBy { get; set; }

    /// <summary>Sub-state of the state (<see cref="Domain.JobSubState"/>), e.g. <c>OFFERED</c> under Quoted.</summary>
    public string? SubState { get; set; }
}

/// <summary><c>pol.quote_version</c>: one quote version of a job (PRD-05 §7.1 QuoteVersion, PRD-18 §9.2.1).</summary>
internal sealed class QuoteVersionRow
{
    public QuoteId QuoteId { get; set; }

    public JobId JobId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public int VersionNo { get; set; }

    public string State { get; set; } = string.Empty;

    /// <summary>Incremented on every committed edit (optimistic concurrency of pol.Job.updateDraft).</summary>
    public int DraftVersion { get; set; }

    /// <summary>The draft risk tree (jsonb, contract RiskTree).</summary>
    public string RiskTree { get; set; } = "{}";

    public string? WorksheetId { get; set; }

    public string? WorksheetHash { get; set; }

    public bool? Bindable { get; set; }

    /// <summary>Rounded charge lines of the rating (jsonb, contract ChargeLine[]).</summary>
    public string? Charges { get; set; }

    public decimal? Premium { get; set; }

    public decimal? Taxes { get; set; }

    public decimal? Total { get; set; }

    /// <summary>UW issues of the last evaluation (jsonb, contract UwIssue[]).</summary>
    public string? Issues { get; set; }

    public Guid? UwEvaluationId { get; set; }

    public string? ConfigurationHash { get; set; }

    /// <summary>PACK_ROLLBACK when the version was priced under a rolled-back pack version (D-SL5-10); null otherwise.</summary>
    public string? StaleReason { get; set; }

    public Instant? QuotedAt { get; set; }

    public Instant? ValidUntil { get; set; }

    public int RecordVersion { get; set; }

    public Instant CreatedAt { get; set; }

    public Instant UpdatedAt { get; set; }
}

/// <summary><c>pol.policy</c>: the policy (PRD-05 §7.1 Policy); created by the first bind.</summary>
internal sealed class PolicyRow
{
    public PolicyId PolicyId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public string Jurisdiction { get; set; } = string.Empty;

    public PolicyNumber PolicyNumber { get; set; }

    public string ProductCode { get; set; } = string.Empty;

    public PartyId PolicyholderPartyId { get; set; }

    public AccountId? AccountId { get; set; }

    /// <summary>Transaction time the policy became known.</summary>
    public Instant RecordedAt { get; set; }

    public string CreatedBy { get; set; } = string.Empty;

    public int RecordVersion { get; set; }

    /// <summary>
    /// The policy's record-time watermark (D-SL3-03): the record time of the last command that wrote for this policy. Moves
    /// only forward, only under the row lock (<c>PolicyWriteLock</c>); every record row carries exactly this instant.
    /// </summary>
    public Instant LastRecordedAt { get; set; }
}

/// <summary>
/// <c>pol.policy_term</c>: a term (PRD-05 §7.1 PolicyTerm), bitemporal: valid [valid_from, valid_to) is the term period,
/// recorded [recorded_from, recorded_to) is when this version was known. Pinned columns never change after bind.
/// </summary>
internal sealed class PolicyTermRow
{
    public Guid TermVersionId { get; set; }

    public PolicyTermId TermId { get; set; }

    public PolicyId PolicyId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public int TermNumber { get; set; }

    public Instant ValidFrom { get; set; }

    public Instant ValidTo { get; set; }

    public Instant RecordedFrom { get; set; }

    public Instant? RecordedTo { get; set; }

    /// <summary>State at bind (Scheduled or InForce); Scheduled → InForce is derived on read (REQ-POL-131).</summary>
    public string State { get; set; } = string.Empty;

    public string ProductVersion { get; set; } = string.Empty;

    public string ArtefactHash { get; set; } = string.Empty;

    public string? RatingArtefactHash { get; set; }

    public string ResolutionHash { get; set; } = string.Empty;

    public string ConfigurationHash { get; set; } = string.Empty;

    public string Currency { get; set; } = string.Empty;

    public string? ProducerCode { get; set; }

    public string PaymentPlanRef { get; set; } = string.Empty;

    public BusinessDate WrittenDate { get; set; }

    public PolicyTransactionId HeadTransactionId { get; set; }

    public string CreatedBy { get; set; } = string.Empty;

    /// <summary>Renewal: the term this one follows (term n+1 → term n).</summary>
    public PolicyTermId? PredecessorTermId { get; set; }

    /// <summary>When the cover ended, for a Cancelled version (the effective instant of the cancellation).</summary>
    public Instant? CancelledAt { get; set; }

    /// <summary>
    /// BO-POL-08: set while the term's cover is suspended (REQ-POL-236): the effective instant of the open Suspension transaction. Premium
    /// stops being earned from here until the matching Reactivation (BO-POL-11); suspension is never a term state (D-CON-02).
    /// </summary>
    public Instant? SuspendedFrom { get; set; }
}

/// <summary><c>pol.policy_transaction</c>: an append-only bound transaction (PRD-05 §7.1 PolicyTransaction, REQ-POL-075).</summary>
internal sealed class PolicyTransactionRow
{
    public PolicyTransactionId TransactionId { get; set; }

    public PolicyId PolicyId { get; set; }

    public PolicyTermId TermId { get; set; }

    public JobId JobId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public string Kind { get; set; } = string.Empty;

    /// <summary>Gap-free sequence per policy.</summary>
    public int Sequence { get; set; }

    /// <summary>Valid time (validAt) the transaction takes effect.</summary>
    public Instant EffectiveAt { get; set; }

    /// <summary>Transaction time (knownAt) the transaction was recorded.</summary>
    public Instant RecordedAt { get; set; }

    public string ConfigurationHash { get; set; } = string.Empty;

    public string ArtefactHash { get; set; } = string.Empty;

    public string? RatingArtefactHash { get; set; }

    public string ResolutionHash { get; set; } = string.Empty;

    public string? WorksheetId { get; set; }

    /// <summary>The intent: the bound risk tree and quote reference (jsonb).</summary>
    public string Intent { get; set; } = "{}";

    public decimal Premium { get; set; }

    public decimal Taxes { get; set; }

    public decimal Total { get; set; }

    public string Currency { get; set; } = string.Empty;

    public string Actor { get; set; } = string.Empty;

    public string CorrelationId { get; set; } = string.Empty;

    public string Origin { get; set; } = string.Empty;
}

/// <summary><c>pol.segment</c>: an immutable, bitemporally indexed snapshot of the risk tree (PRD-05 §7.1 Segment, REQ-POL-077/078/080).</summary>
internal sealed class SegmentRow
{
    public SegmentId SegmentId { get; set; }

    public PolicyTermId TermId { get; set; }

    public PolicyId PolicyId { get; set; }

    public PolicyTransactionId TransactionId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public Instant ValidFrom { get; set; }

    public Instant ValidTo { get; set; }

    public Instant RecordedFrom { get; set; }

    public Instant? RecordedTo { get; set; }

    /// <summary>SHA-256 of the RFC 8785 canonical snapshot.</summary>
    public string SnapshotHash { get; set; } = string.Empty;

    /// <summary>The snapshot (jsonb, contract RiskTree).</summary>
    public string Snapshot { get; set; } = "{}";

    public string? WorksheetId { get; set; }
}

/// <summary><c>pol.charge_line</c>: an append-only charge delta frozen on a transaction (PRD-05 §7.1 ChargeDelta, REQ-POL-119).</summary>
internal sealed class ChargeLineRow
{
    public ChargeId ChargeId { get; set; }

    public PolicyTransactionId TransactionId { get; set; }

    public PolicyTermId TermId { get; set; }

    public PolicyId PolicyId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public string ElementLocator { get; set; } = string.Empty;

    public string CoverageCode { get; set; } = string.Empty;

    public string ChargeType { get; set; } = string.Empty;

    public string ChargeCategory { get; set; } = string.Empty;

    public string DeltaKind { get; set; } = string.Empty;

    public decimal AnnualRate { get; set; }

    public decimal Amount { get; set; }

    public string Currency { get; set; } = string.Empty;

    public BusinessDate ValidFrom { get; set; }

    public BusinessDate ValidTo { get; set; }

    public BusinessDate BookingDate { get; set; }

    public string CorrelationKey { get; set; } = string.Empty;

    public int SetIndex { get; set; }

    public int SetSize { get; set; }

    public string? TaxTreatmentRef { get; set; }

    /// <summary>Legal status of the tax or levy value (D-SLC-11).</summary>
    public string? LegalStatus { get; set; }

    /// <summary>The tax or levy value was not Settled.</summary>
    public bool? Provisional { get; set; }

    public Instant RecordedAt { get; set; }

    /// <summary>The MKT transaction kind of the line (<see cref="Domain.TaxTransactionKind"/>); always set.</summary>
    public string TransactionKind { get; set; } = string.Empty;

    /// <summary>The cancellation source for lines of a cancellation or void.</summary>
    public string? CancellationSource { get; set; }

    /// <summary>The MKT treatment rule applied to the line.</summary>
    public string? TreatmentRuleId { get; set; }

    /// <summary>The version of the treatment rule.</summary>
    public string? TreatmentRuleVersion { get; set; }

    /// <summary>True for a migrated opening balance (SL6-MIG-POL-IMPORT): BIL and FIN treat it as an opening balance, not new business.</summary>
    public bool Opening { get; set; }
}

/// <summary>
/// An exception raised when a <c>PackRolledBack</c> event found a bound transaction recorded under a rolled-back pack version
/// (REQ-POL-354 subset, D-SL5-10). Unique per activation and transaction. Nothing on the transaction, term or charges changes.
/// </summary>
internal sealed class PackRollbackExceptionRow
{
    public Guid ExceptionId { get; set; }

    public Guid ActivationId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public string Pack { get; set; } = string.Empty;

    public string FromVersion { get; set; } = string.Empty;

    public string ToVersion { get; set; } = string.Empty;

    public PolicyId PolicyId { get; set; }

    public PolicyTermId TermId { get; set; }

    public PolicyTransactionId TransactionId { get; set; }

    public string TransactionKind { get; set; } = string.Empty;

    public string ConfigurationHash { get; set; } = string.Empty;

    public string ProductVersion { get; set; } = string.Empty;

    public Instant IdentifiedAt { get; set; }

    /// <summary>The event that raised it (consumers are idempotent on event id).</summary>
    public Guid SourceEventId { get; set; }

    /// <summary>OPEN or REVIEWED.</summary>
    public string Status { get; set; } = "OPEN";

    public string? ReviewOutcome { get; set; }

    public string? ReviewReason { get; set; }

    public string? ReviewedBy { get; set; }

    public Instant? ReviewedAt { get; set; }

    public int RecordVersion { get; set; } = 1;
}

/// <summary><c>pol.dsar_restriction</c>: a record class of a data subject restricted by a DSAR (D-SL6-07); one row per (subject, class).</summary>
internal sealed class DsarRestrictionRow
{
    public Guid RestrictionId { get; set; }

    public PartyId PartyId { get; set; }

    public string RecordClass { get; set; } = string.Empty;

    public string LegalBasis { get; set; } = string.Empty;

    /// <summary>ISO date or UNSET_F404.</summary>
    public string RetentionEnd { get; set; } = string.Empty;

    public string Reason { get; set; } = string.Empty;

    public Instant CreatedAt { get; set; }

    public string CreatedBy { get; set; } = string.Empty;
}

/// <summary><c>pol.oos_correction</c>: one out-of-sequence reverse-and-reapply (SL6-POL-OOS): what it reversed and re-applied, how it was booked.</summary>
internal sealed class OosCorrectionRow
{
    public Guid SetId { get; set; }

    public PolicyId PolicyId { get; set; }

    public PolicyTermId TermId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    /// <summary>The out-of-sequence transaction that carries the corrected history.</summary>
    public PolicyTransactionId TransactionId { get; set; }

    public JobId JobId { get; set; }

    /// <summary>NET (default, final for P1-P2) or GROSS.</summary>
    public string Mode { get; set; } = "NET";

    public string Status { get; set; } = "APPLIED";

    /// <summary>The transactions reversed and re-applied, in effective order (jsonb array of uuids).</summary>
    public string OriginalRefs { get; set; } = "[]";

    /// <summary>The transaction the correction delta points at (<c>correctionOf</c>).</summary>
    public Guid CorrectionOf { get; set; }

    /// <summary>The booking date of the correction: the first open finance day (REQ-POL-108).</summary>
    public BusinessDate BookingDate { get; set; }

    /// <summary>True when the day of the record was in a locked finance period and the correction moved to the first open one.</summary>
    public bool PeriodLocked { get; set; }

    public decimal NetPremium { get; set; }

    public Instant CreatedAt { get; set; }
}

/// <summary>
/// A statutory withdrawal or objection that voided a term (SL6-POL-WITHDRAW, REQ-POL-307/308). Unique per policy and channel
/// reference: that is the exactly-once key, and <c>Result</c> is the first response, returned verbatim on a replay.
/// </summary>
internal sealed class WithdrawalRow
{
    public Guid WithdrawalId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public PolicyId PolicyId { get; set; }

    public PolicyTermId TermId { get; set; }

    public JobId JobId { get; set; }

    /// <summary>The caller's channel reference (CHN withdrawal id, message id).</summary>
    public string ChannelRef { get; set; } = string.Empty;

    /// <summary>WITHDRAWAL or OBJECTION.</summary>
    public string Right { get; set; } = string.Empty;

    public Instant ReceivedAt { get; set; }

    public Instant RecordedAt { get; set; }

    public string Actor { get; set; } = string.Empty;

    /// <summary>The first <c>WithdrawalSubmitResponse</c> as JSON.</summary>
    public string Result { get; set; } = string.Empty;
}

/// <summary>
/// <c>pol.migration_import</c>: a policy created by the migration importer (SL6-MIG-POL-IMPORT). The reverser finds its objects by
/// batch here; the legacy number and the import mode (OPENING mid-term, RENEWAL_BASED expiring term) are kept for lineage.
/// </summary>
internal sealed class MigrationImportRow
{
    public PolicyId PolicyId { get; set; }

    public PolicyTermId TermId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public Guid BatchId { get; set; }

    public string LegacyNumber { get; set; } = string.Empty;

    /// <summary>OPENING or RENEWAL_BASED.</summary>
    public string Mode { get; set; } = string.Empty;

    /// <summary>The configuration baseline hash H0 of the batch (null when the batch carries none).</summary>
    public string? BaselineHash { get; set; }

    public Instant ImportedAt { get; set; }
}

/// <summary>
/// <c>pol.nonpay_cancellation</c>: one cancellation for non-payment asked for by BIL (SL6-POL-NONPAY). Unique per policy, term and clock, so a
/// redelivery of the request returns the existing row (POL X-12). Status SCHEDULED (effective in the future), EXECUTED (the cancellation
/// exists), EXCEPTION (a PSR exception decides), RESCINDED (the arrears were cured before it took effect, REQ-POL-211) or HELD (staff decided to hold).
/// </summary>
internal sealed class NonPaymentCancellationRow
{
    public Guid NonPaymentId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public PolicyId PolicyId { get; set; }

    public PolicyTermId TermId { get; set; }

    /// <summary>The BIL clock instance (the exactly-once key with policy and term).</summary>
    public Guid ClockInstanceId { get; set; }

    /// <summary>BIL's request id (= its delinquency case id).</summary>
    public Guid RequestId { get; set; }

    public Guid SourceEventId { get; set; }

    public string Status { get; set; } = "SCHEDULED";

    /// <summary>Start of the day after the clock due date, Europe/Athens (D-SL6-04).</summary>
    public Instant EffectiveAt { get; set; }

    public decimal OverdueAmount { get; set; }

    public string Currency { get; set; } = string.Empty;

    public Guid NoticeDocumentId { get; set; }

    public string ProofRef { get; set; } = string.Empty;

    /// <summary>The cancellation job once EXECUTED.</summary>
    public JobId? JobId { get; set; }

    public Instant CreatedAt { get; set; }

    public Instant UpdatedAt { get; set; }

    public int RecordVersion { get; set; } = 1;
}

/// <summary>
/// <c>pol.scheduled_cancellation</c> (BO-POL-06): a policyholder cancellation with a future effective time. The sweep runs it when it falls due;
/// until then it can be rescinded. <see cref="ScheduledId"/> is the "job id" the schedule and rescind operations return.
/// </summary>
internal sealed class ScheduledCancellationRow
{
    public JobId ScheduledId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public PolicyId PolicyId { get; set; }

    public PolicyTermId TermId { get; set; }

    public string Source { get; set; } = string.Empty;

    public string ReasonCode { get; set; } = string.Empty;

    public Instant EffectiveAt { get; set; }

    public string RefundMethod { get; set; } = string.Empty;

    public string? RequestRef { get; set; }

    /// <summary>The evidence references as a JSON array, or null.</summary>
    public string? EvidenceRefs { get; set; }

    /// <summary>SCHEDULED, EXECUTED, RESCINDED or FAILED.</summary>
    public string Status { get; set; } = "SCHEDULED";

    /// <summary>The cancellation job once EXECUTED.</summary>
    public JobId? ExecutedJobId { get; set; }

    /// <summary>The error code of a permanent refusal (FAILED) or the reason of the rescission.</summary>
    public string? Outcome { get; set; }

    public string CreatedBy { get; set; } = string.Empty;

    public Instant CreatedAt { get; set; }

    public Instant UpdatedAt { get; set; }

    public int RecordVersion { get; set; } = 1;
}

/// <summary><c>pol.psr_exception</c>: the PSR queue entry of a non-payment cancellation that a vulnerable-customer flag or a hold stopped (D-SL6-04).</summary>
internal sealed class PsrExceptionRow
{
    public Guid ExceptionId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public Guid NonPaymentId { get; set; }

    public PolicyId PolicyId { get; set; }

    public PolicyTermId TermId { get; set; }

    /// <summary>VULNERABLE_CUSTOMER or HOLD.</summary>
    public string Reason { get; set; } = string.Empty;

    /// <summary>PENDING, PROCEED, HOLD or RESCINDED.</summary>
    public string Status { get; set; } = "PENDING";

    public Instant RaisedAt { get; set; }

    public string? DecidedBy { get; set; }

    public Instant? DecidedAt { get; set; }

    public string? DecisionNote { get; set; }

    public int RecordVersion { get; set; } = 1;
}

/// <summary>
/// <c>pol.non_renewal</c>: the insurer's decision not to renew a term (BO-POL-09, REQ-POL-009). One per term. NOTICE_REQUESTED once the
/// notice letter was asked of DOC, PSR_REVIEW while a vulnerable or unknown policyholder waits for a person (NX-HD-02).
/// </summary>
internal sealed class NonRenewalRow
{
    public Guid NonRenewalId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public PolicyId PolicyId { get; set; }

    public PolicyTermId TermId { get; set; }

    public string ReasonCode { get; set; } = string.Empty;

    public string? Note { get; set; }

    /// <summary>NOTICE_REQUESTED or PSR_REVIEW.</summary>
    public string Status { get; set; } = "NOTICE_REQUESTED";

    /// <summary>The term end, when the non-renewal takes effect.</summary>
    public Instant EffectiveAt { get; set; }

    public Instant NoticeDeadline { get; set; }

    public int NoticeDays { get; set; }

    /// <summary>Legal status of the notice-period value (Settled, Unverified, PendingOpinion).</summary>
    public string LegalStatus { get; set; } = string.Empty;

    public Guid? NoticeDocumentId { get; set; }

    public string RequestedBy { get; set; } = string.Empty;

    public Instant CreatedAt { get; set; }

    public int RecordVersion { get; set; } = 1;
}

/// <summary>
/// <c>pol.renewal_run</c>: one batch renewal run of a legal entity (BO-POL-10, REQ-POL-247). At most one RUNNING or PAUSED run per legal
/// entity (partial unique index). The worker owns a RUNNING run through <see cref="LeaseUntil"/>; <see cref="Cursor"/> is the last item
/// sequence handled. Dry runs record outcomes without changing any policy.
/// </summary>
internal sealed class RenewalRunRow
{
    public Guid RunId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    /// <summary>RUNNING, PAUSED, COMPLETED or COMPLETED_WITH_ERRORS.</summary>
    public string Status { get; set; } = "RUNNING";

    public bool DryRun { get; set; }

    public string? ProductCode { get; set; }

    public int WindowDays { get; set; }

    /// <summary>The business moment the selection was made.</summary>
    public Instant SelectedAt { get; set; }

    public int Total { get; set; }

    public int Cursor { get; set; }

    public Instant? LeaseUntil { get; set; }

    public string RequestedBy { get; set; } = string.Empty;

    public Instant CreatedAt { get; set; }

    public Instant UpdatedAt { get; set; }

    public Instant? FinishedAt { get; set; }

    public int RecordVersion { get; set; } = 1;
}

/// <summary><c>pol.renewal_run_item</c>: one term of a renewal run and its outcome (unique per run and term).</summary>
internal sealed class RenewalRunItemRow
{
    public Guid ItemId { get; set; }

    public Guid RunId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public int Seq { get; set; }

    public PolicyTermId TermId { get; set; }

    public PolicyId PolicyId { get; set; }

    /// <summary>PENDING, CREATED, WOULD_CREATE, SKIPPED_NON_RENEWED, SKIPPED_VULNERABLE, SKIPPED_EXISTING or FAILED.</summary>
    public string Outcome { get; set; } = "PENDING";

    public string? ErrorCode { get; set; }

    public string? Detail { get; set; }

    public JobId? JobId { get; set; }

    public int Attempts { get; set; }

    public Instant UpdatedAt { get; set; }

    public int RecordVersion { get; set; } = 1;
}

/// <summary>
/// <c>pol.policy_account_move</c>: the history of <c>pol.PolicyMove.execute</c> (BO-POL-15): one row per policy and move, with the old and the new
/// account and the PTY request that asked for it. Append-only.
/// </summary>
internal sealed class PolicyAccountMoveRow
{
    public Guid MoveId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public PolicyId PolicyId { get; set; }

    /// <summary>The account before the move; null for a policy that had none.</summary>
    public AccountId? FromAccountId { get; set; }

    public AccountId ToAccountId { get; set; }

    /// <summary>The PTY restructure request, when the move came from one.</summary>
    public Guid? RequestRef { get; set; }

    public string? Reason { get; set; }

    public Instant MovedAt { get; set; }

    public string MovedBy { get; set; } = string.Empty;
}

/// <summary>
/// <c>pol.job_lease</c>: the edit lease of a job's draft (REQ-POL-055, BO-POL-04). One row per job; taking an expired or released
/// lease overwrites it. A release sets <c>released_at</c> (nothing is deleted).
/// </summary>
internal sealed class JobLeaseRow
{
    public JobId JobId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    /// <summary>The actor that holds the lease.</summary>
    public string Holder { get; set; } = string.Empty;

    public Instant AcquiredAt { get; set; }

    public Instant ExpiresAt { get; set; }

    public Instant? ReleasedAt { get; set; }
}

/// <summary>
/// <c>pol.job_conflict</c>: a conflict raised by <c>pol.Job.rebase</c> (REQ-POL-064, REQ-POL-100): the original, your and their value of
/// one field or element, and who decided it. Rows are never deleted: a later rebase marks the open ones SUPERSEDED.
/// </summary>
internal sealed class JobConflictRow
{
    public Guid ConflictId { get; set; }

    public JobId JobId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    /// <summary>The draft version the conflict belongs to.</summary>
    public int VersionNo { get; set; }

    /// <summary>The head the rebase merged onto.</summary>
    public PolicyTransactionId BaseTransactionId { get; set; }

    /// <summary>vehicles, drivers, coverages or questionSets.</summary>
    public string Section { get; set; } = string.Empty;

    /// <summary>The element's locator, coverage key or question-set code.</summary>
    public string ElementKey { get; set; } = string.Empty;

    /// <summary>The field in conflict; null when the whole element is.</summary>
    public string? Field { get; set; }

    public string Kind { get; set; } = string.Empty;

    /// <summary>JSON text of the value the job started from; null when it had none.</summary>
    public string? Original { get; set; }

    public string? Yours { get; set; }

    public string? Theirs { get; set; }

    public string Rule { get; set; } = string.Empty;

    public string State { get; set; } = string.Empty;

    public string? DecidedBy { get; set; }

    public Instant? DecidedAt { get; set; }

    public Instant CreatedAt { get; set; }

    public string CreatedBy { get; set; } = string.Empty;
}
