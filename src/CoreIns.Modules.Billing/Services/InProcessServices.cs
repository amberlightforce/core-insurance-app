using CoreIns.Platform.Telemetry;
using CoreIns.Modules.Billing.Commands;
using CoreIns.Modules.Billing.Contracts;
using CoreIns.Modules.Billing.Contracts.Api;
using CoreIns.Modules.Billing.Queries;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;

namespace CoreIns.Modules.Billing.Services;

/// <summary>Shared plumbing of the in-process contracts: commands run through the pipeline with the caller's options.</summary>
internal static class InProcess
{
    public static async Task<T> RunAsync<TCommand, T>(RequestContext context, ICommandHandler<TCommand, T> handler, TCommand command, CommandOptions options, CancellationToken cancellationToken)
        where TCommand : ICommand<T>
    {
        ArgumentNullException.ThrowIfNull(options);
        using (context.Use(options.IdempotencyKey, options.DryRun))
        {
            var result = await handler.HandleAsync(command, cancellationToken).ConfigureAwait(false);
            return result.IsSuccess ? result.Value : throw new DomainException(result.Error!);
        }
    }

    public static LegalEntityId LegalEntity(RequestContext context, ILegalEntityDirectory directory) =>
        directory.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));

    public static T Found<T>(T? value, string what)
        where T : class => value ?? throw new DomainException(BillingErrors.NotFound(what));

    public static DomainException NotAvailable(string operation) =>
        new(DomainError.Of(ModuleCode.BIL, "NOT-AVAILABLE", $"{operation} is not built yet (SL-BIL builds account get, invoice get/list, payment take and receipt get)."));
}

/// <summary><see cref="IBillingBillingAccountService"/>: <c>get</c> (REQ-BIL-001), attachTerm and moveTerm (BO-BIL-02).</summary>
internal sealed class BillingAccountService(
    RequestContext context, ILegalEntityDirectory legalEntities, BillingReader reader,
    ICommandHandler<AttachTermToAccount, BillingAccountTermMoveResult> attach, ICommandHandler<MoveTerm, BillingAccountTermMoveResult> move) : IBillingBillingAccountService
{
    public async Task<BillingAccountGetResponse> GetAsync(string id, CancellationToken cancellationToken = default) =>
        InProcess.Found(await FindAsync(id, cancellationToken).ConfigureAwait(false), "billing account");

    /// <summary>The id is the account's UUID or its business number (BO-CHN-10).</summary>
    private async Task<BillingAccountGetResponse?> FindAsync(string id, CancellationToken cancellationToken)
    {
        var entity = InProcess.LegalEntity(context, legalEntities);
        BillingAccountId? accountId = Guid.TryParse(id, out var guid) ? new BillingAccountId(guid) : await reader.AccountIdByNumberAsync(entity, id, cancellationToken).ConfigureAwait(false);
        return accountId is { } found ? await reader.AccountAsync(entity, found, cancellationToken).ConfigureAwait(false) : null;
    }

    public Task<BillingAccountTermMoveResult> AttachTermAsync(BillingAccountAttachTermRequest request, CommandOptions options, CancellationToken cancellationToken = default) =>
        InProcess.RunAsync(context, attach, new AttachTermToAccount(request), options, cancellationToken);

    public Task<BillingAccountTermMoveResult> MoveTermAsync(BillingAccountMoveTermRequest request, CommandOptions options, CancellationToken cancellationToken = default) =>
        InProcess.RunAsync(context, move, new MoveTerm(request), options, cancellationToken);
}

/// <summary><see cref="IBillingInvoiceService"/>: <c>get</c> and <c>list</c> (REQ-BIL-086…088).</summary>
internal sealed class InvoiceService(RequestContext context, ILegalEntityDirectory legalEntities, BillingReader reader) : IBillingInvoiceService
{
    public async Task<InvoiceGetResponse> GetAsync(string id, CancellationToken cancellationToken = default) =>
        InProcess.Found(await FindAsync(id, cancellationToken).ConfigureAwait(false), "invoice");

    /// <summary>The id is the invoice's UUID or its business number (BO-CHN-10).</summary>
    private async Task<InvoiceGetResponse?> FindAsync(string id, CancellationToken cancellationToken)
    {
        var entity = InProcess.LegalEntity(context, legalEntities);
        InvoiceId? invoiceId = Guid.TryParse(id, out var guid) ? new InvoiceId(guid) : await reader.InvoiceIdByNumberAsync(entity, id, cancellationToken).ConfigureAwait(false);
        return invoiceId is { } found ? await reader.InvoiceAsync(entity, found, cancellationToken).ConfigureAwait(false) : null;
    }

    public Task<InvoiceListPage> ListAsync(
        string? cursor = null, int? limit = null, BillingAccountId? billingAccountId = null, PolicyId? policyId = null, PolicyTermId? policyTermId = null,
        CancellationToken cancellationToken = default) =>
        reader.InvoicesAsync(InProcess.LegalEntity(context, legalEntities), billingAccountId, policyId, policyTermId, cursor, limit, cancellationToken);
}

/// <summary><see cref="IBillingPaymentService"/>: <c>take</c> (REQ-BIL-004).</summary>
internal sealed class PaymentService(RequestContext context, ICommandHandler<TakePayment, PaymentTakeResponse> take) : IBillingPaymentService
{
    public async Task<PaymentTakeResponse> TakeAsync(PaymentTakeRequest request, CommandOptions options, CancellationToken cancellationToken = default)
    {
        try
        {
            return await InProcess.RunAsync(context, take, new TakePayment(request), options, cancellationToken).ConfigureAwait(false);
        }
        catch (DomainException ex)
        {
            CoreInsMetrics.PaymentFailed("take", ex.Error.Code.ToString());
            throw;
        }
    }
}

/// <summary>
/// <see cref="IBillingPayeeAccountService"/>: <c>create</c> (REQ-BIL-343), <c>get</c> (REQ-BIL-345, masked IBAN) and <c>verify</c>
/// (REQ-BIL-344: re-run VoP on an account, or a pre-check).
/// </summary>
internal sealed class PayeeAccountService(
    RequestContext context,
    ILegalEntityDirectory legalEntities,
    ICommandHandler<CreatePayeeAccount, PayeeAccountCreateResponse> create,
    ICommandHandler<VerifyPayeeAccount, PayeeAccountVerifyResponse> verify,
    DisbursementReader reader,
    Microsoft.Extensions.Options.IOptions<BillingOptions> billingOptions) : IBillingPayeeAccountService
{
    public Task<PayeeAccountCreateResponse> CreateAsync(PayeeAccountCreateRequest request, CommandOptions options, CancellationToken cancellationToken = default) =>
        InProcess.RunAsync(context, create, new CreatePayeeAccount(request), options, cancellationToken);

    public async Task<PayeeAccountGetResponse> GetAsync(string id, ValidAt? validAt = null, string? purpose = null, CancellationToken cancellationToken = default)
    {
        var validOn = validAt is { } at ? at.Date ?? at.Instant!.Value.ToBusinessDate(billingOptions.Value.Zone) : (SharedKernel.BusinessDate?)null;
        var found = Guid.TryParse(id, out var guid)
            ? await reader.PayeeAccountAsync(InProcess.LegalEntity(context, legalEntities), guid, validOn, cancellationToken).ConfigureAwait(false)
            : null;
        return InProcess.Found(found is not null && (purpose is null || found.Purpose == purpose) ? found : null, "payee account");
    }

    public Task<PayeeAccountVerifyResponse> VerifyAsync(PayeeAccountVerifyRequest request, CommandOptions options, CancellationToken cancellationToken = default) =>
        InProcess.RunAsync(context, verify, new VerifyPayeeAccount(request), options, cancellationToken);
}

/// <summary>
/// <see cref="IBillingDisbursementService"/>: <c>request</c> (REQ-BIL-009, source CLM_CLAIM_PAYMENT) and <c>get</c>
/// (REQ-BIL-213); <c>list</c>, <c>stop</c> and <c>void</c> are later packages.
/// </summary>
internal sealed class DisbursementService(
    RequestContext context,
    ILegalEntityDirectory legalEntities,
    ICommandHandler<RequestDisbursement, DisbursementRequestResponse> requestHandler,
    ICommandHandler<ApproveDisbursementRelease, DisbursementApproveReleaseResponse> approveReleaseHandler,
    ICommandHandler<StopDisbursement, DisbursementStopResponse> stopHandler,
    ICommandHandler<VoidDisbursement, DisbursementVoidResponse> voidHandler,
    DisbursementReader reader) : IBillingDisbursementService
{
    public Task<DisbursementRequestResponse> RequestAsync(DisbursementRequestRequest request, CommandOptions options, CancellationToken cancellationToken = default) =>
        InProcess.RunAsync(context, requestHandler, new RequestDisbursement(request), options, cancellationToken);

    public async Task<DisbursementGetResponse> GetAsync(string id, CancellationToken cancellationToken = default)
    {
        var found = Guid.TryParse(id, out var guid)
            ? await reader.DisbursementAsync(InProcess.LegalEntity(context, legalEntities), new DisbursementId(guid), cancellationToken).ConfigureAwait(false)
            : null;
        return new DisbursementGetResponse { Disbursement = InProcess.Found(found, "disbursement") };
    }

    public Task<DisbursementListPage> ListAsync(string? cursor = null, int? limit = null, CancellationToken cancellationToken = default) =>
        reader.ListAsync(InProcess.LegalEntity(context, legalEntities), cursor, limit, cancellationToken);

    public Task<DisbursementStopResponse> StopAsync(DisbursementStopRequest request, CommandOptions options, CancellationToken cancellationToken = default) =>
        InProcess.RunAsync(context, stopHandler, new StopDisbursement(request), options, cancellationToken);

    public Task<DisbursementVoidResponse> VoidAsync(DisbursementVoidRequest request, CommandOptions options, CancellationToken cancellationToken = default) =>
        InProcess.RunAsync(context, voidHandler, new VoidDisbursement(request), options, cancellationToken);

    public Task<DisbursementApproveReleaseResponse> ApproveReleaseAsync(DisbursementApproveReleaseRequest request, CommandOptions options, CancellationToken cancellationToken = default) =>
        InProcess.RunAsync(context, approveReleaseHandler, new ApproveDisbursementRelease(request), options, cancellationToken);
}

/// <summary><see cref="IBillingRefundService"/>: propose, decide, resubmit, get and list refunds (REQ-BIL-007, -181…-191).</summary>
internal sealed class RefundService(
    RequestContext context,
    ILegalEntityDirectory legalEntities,
    ICommandHandler<ProposeRefund, RefundProposeResponse> propose,
    ICommandHandler<DecideRefund, RefundDecideResponse> decide,
    ICommandHandler<ResubmitRefund, RefundResubmitResponse> resubmit,
    RefundReader reader) : IBillingRefundService
{
    public Task<RefundProposeResponse> ProposeAsync(RefundProposeRequest request, CommandOptions options, CancellationToken cancellationToken = default) =>
        InProcess.RunAsync(context, propose, new ProposeRefund(request), options, cancellationToken);

    public Task<RefundDecideResponse> DecideAsync(RefundDecideRequest request, CommandOptions options, CancellationToken cancellationToken = default) =>
        InProcess.RunAsync(context, decide, new DecideRefund(request), options, cancellationToken);

    public Task<RefundResubmitResponse> ResubmitAsync(RefundResubmitRequest request, CommandOptions options, CancellationToken cancellationToken = default) =>
        InProcess.RunAsync(context, resubmit, new ResubmitRefund(request), options, cancellationToken);

    public async Task<RefundGetResponse> GetAsync(string id, CancellationToken cancellationToken = default) =>
        new()
        {
            Refund = InProcess.Found(
                Guid.TryParse(id, out var guid)
                    ? await reader.GetAsync(InProcess.LegalEntity(context, legalEntities), new RefundId(guid), cancellationToken).ConfigureAwait(false)
                    : null,
                "refund"),
        };

    public Task<RefundListPage> ListAsync(
        string? cursor = null, int? limit = null, BillingAccountId? billingAccountId = null, PolicyId? policyId = null, CoreIns.Modules.Billing.Contracts.Api.RefundState? state = null,
        CancellationToken cancellationToken = default) =>
        reader.ListAsync(InProcess.LegalEntity(context, legalEntities), billingAccountId, policyId, state, cursor, limit, cancellationToken);
}

/// <summary><see cref="IBillingReceiptService"/>: <c>get</c> (REQ-BIL-126).</summary>
internal sealed class ReceiptService(RequestContext context, ILegalEntityDirectory legalEntities, BillingReader reader) : IBillingReceiptService
{
    public async Task<ReceiptGetResponse> GetAsync(string id, string? filters = null, CancellationToken cancellationToken = default) =>
        InProcess.Found(
            Guid.TryParse(id, out var guid)
                ? await reader.ReceiptAsync(InProcess.LegalEntity(context, legalEntities), new PaymentId(guid), cancellationToken).ConfigureAwait(false)
                : null,
            "receipt");
}

/// <summary><see cref="IBillingDelinquencyService"/>: <c>get</c> (REQ-BIL-006); cases are opened and moved by events, the API and the sweep.</summary>
internal sealed class DelinquencyService(RequestContext context, ILegalEntityDirectory legalEntities, DelinquencyReader reader) : IBillingDelinquencyService
{
    public async Task<DelinquencyGetResponse> GetAsync(string id, CancellationToken cancellationToken = default) =>
        new()
        {
            Process = (Guid.TryParse(id, out var guid)
                ? await reader.GetAsync(InProcess.LegalEntity(context, legalEntities), guid, cancellationToken).ConfigureAwait(false)
                : null) ?? throw new DomainException(BillingErrors.NotFound("delinquency case")),
        };
}

/// <summary><see cref="IBillingTaxLevyService"/>: the IPT / levy payable accrual totals (REQ-BIL-269..278); all periods of the caller's legal entity.</summary>
internal sealed class TaxLevyService(RequestContext context, ILegalEntityDirectory legalEntities, TaxLevyReader reader) : IBillingTaxLevyService
{
    public Task<TaxLevyDetailResponse> DetailAsync(CancellationToken cancellationToken = default) =>
        reader.DetailAsync(InProcess.LegalEntity(context, legalEntities), null, cancellationToken);

    public Task<TaxLevyPeriodsResponse> PeriodsAsync(CancellationToken cancellationToken = default) =>
        reader.PeriodsAsync(InProcess.LegalEntity(context, legalEntities), null, cancellationToken);
}

/// <summary><see cref="IBillingDownPaymentService"/>: <c>status</c> and <c>initiate</c> (REQ-BIL-003, REQ-BIL-055); the POL bind gate reads the status.</summary>
internal sealed class DownPaymentContractService(
    RequestContext context, ILegalEntityDirectory legalEntities, DownPaymentService service, ICommandHandler<InitiateDownPayment, DownPaymentInitiateResponse> initiate)
    : IBillingDownPaymentService
{
    public Task<DownPaymentInitiateResponse> InitiateAsync(DownPaymentInitiateRequest request, CommandOptions options, CancellationToken cancellationToken = default) =>
        InProcess.RunAsync(context, initiate, new InitiateDownPayment(request), options, cancellationToken);

    public Task<DownPaymentStatusResponse> StatusAsync(QuoteId? quoteId = null, JobId? jobId = null, CancellationToken cancellationToken = default) =>
        jobId is null
            ? throw new DomainException(DomainError.Of(ModuleCode.BIL, "VALIDATION", "Give jobId."))
            : service.StatusAsync(InProcess.LegalEntity(context, legalEntities), jobId.Value.Value, cancellationToken);
}
