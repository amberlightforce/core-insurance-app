using System.Globalization;
using CoreIns.Modules.Billing.Contracts;
using CoreIns.Modules.Billing.Contracts.Api;
using CoreIns.Modules.Billing.Persistence;
using CoreIns.Modules.Billing.Services;
using CoreIns.Modules.Party.Contracts;
using CoreIns.Modules.Party.Contracts.Api;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Billing.Commands;

/// <summary><c>bil.IntermediaryCollection.report</c> (BO-BIL-15a): an intermediary reports the premiums it collected.</summary>
internal sealed record ReportIntermediaryCollection(IntermediaryCollectionReportRequest Request) : ICommand<IntermediaryCollectionReportResponse>;

/// <summary><c>bil.IntermediaryCollection.reportFile</c> (BO-BIL-15a): the same report as a CSV file; bad lines are rejected one by one.</summary>
internal sealed record ReportIntermediaryCollectionFile(IntermediaryCollectionReportFileRequest Request) : ICommand<IntermediaryCollectionReportFileResponse>;

internal sealed class ReportIntermediaryCollectionValidator : AbstractValidator<ReportIntermediaryCollection>
{
    public ReportIntermediaryCollectionValidator()
    {
        RuleFor(c => c.Request.ProducerCode).NotEmpty().MaximumLength(128);
        RuleFor(c => c.Request.ReportRef).NotEmpty().MaximumLength(80);
        RuleFor(c => c.Request.Items).NotEmpty().Must(i => i.Count <= IntermediaryCollectionProcessor.MaxLines).WithMessage("A report has at most 2000 lines.");
        RuleFor(c => c.Request.ReceiptData!.BankReference).MaximumLength(100).When(c => c.Request.ReceiptData is not null);
    }
}

internal sealed class ReportIntermediaryCollectionFileValidator : AbstractValidator<ReportIntermediaryCollectionFile>
{
    public ReportIntermediaryCollectionFileValidator()
    {
        RuleFor(c => c.Request.ProducerCode).NotEmpty().MaximumLength(128);
        RuleFor(c => c.Request.ReportRef).NotEmpty().MaximumLength(80);
        RuleFor(c => c.Request.Content).NotEmpty().MaximumLength(1_000_000);
        RuleFor(c => c.Request.ReceiptData!.BankReference).MaximumLength(100).When(c => c.Request.ReceiptData is not null);
    }
}

/// <summary>One line of a report before it is applied; <see cref="ErrorCode"/> is set when the line could not even be read.</summary>
internal sealed record CollectionInputLine(
    int LineNo, string? InvoiceNumber, decimal Amount, string? Currency, BusinessDate? CollectedOn, string? InsuredReference, string? ErrorCode = null, string? Message = null);

/// <summary>Reads the CSV of <c>reportFile</c>: the header is checked (whole file), every data line on its own.</summary>
internal static class CollectionCsv
{
    public static Result<List<CollectionInputLine>> Parse(string text)
    {
        var rows = new List<(int Number, string Line)>();
        var number = 0;
        foreach (var raw in text.Split('\n'))
        {
            number++;
            var line = raw.TrimEnd('\r');
            if (line.Trim().Length > 0)
            {
                rows.Add((number, line));
            }
        }

        if (rows.Count == 0)
        {
            return Invalid("The file is empty.");
        }

        if (!BankStatementParser.TrySplit(rows[0].Line, out var header))
        {
            return Invalid("The header line has an unclosed quote.");
        }

        var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < header.Count; i++)
        {
            index[header[i].Trim()] = i;
        }

        foreach (var required in new[] { "invoiceNumber", "amount", "currency" })
        {
            if (!index.ContainsKey(required))
            {
                return Invalid($"The header has no column {required}.");
            }
        }

        if (rows.Count - 1 > IntermediaryCollectionProcessor.MaxLines)
        {
            return Invalid("The file has more than 2000 lines.");
        }

        string? Cell(List<string> cells, string name) => index.TryGetValue(name, out var i) && i < cells.Count && cells[i].Trim().Length > 0 ? cells[i].Trim() : null;

        var lines = new List<CollectionInputLine>();
        foreach (var (rowNumber, line) in rows.Skip(1))
        {
            var lineNo = lines.Count + 1;
            if (!BankStatementParser.TrySplit(line, out var cells))
            {
                lines.Add(new CollectionInputLine(lineNo, null, 0m, null, null, null, "LINE-INVALID", $"File line {rowNumber}: an opening quote is never closed."));
                continue;
            }

            var invoice = Cell(cells, "invoiceNumber");
            var currency = Cell(cells, "currency");
            var insured = Cell(cells, "insuredReference");
            BusinessDate? collected = null;
            string? problem = null;
            decimal amount = 0m;
            if (invoice is null)
            {
                problem = "the invoice number is missing";
            }
            else if (!BankStatementParser.TryAmount(Cell(cells, "amount"), out amount) || amount <= 0m || amount * 100m % 1m != 0m)
            {
                problem = "the amount is missing, not positive or not in minor units";
                amount = 0m;
            }
            else if (currency is null || currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper))
            {
                problem = "the currency is missing or not a three-letter code";
            }
            else if (Cell(cells, "collectedOn") is { } on)
            {
                if (BankStatementParser.TryDate(on, out var date))
                {
                    collected = date;
                }
                else
                {
                    problem = "collectedOn is not a date (yyyy-MM-dd)";
                }
            }

            lines.Add(problem is null
                ? new CollectionInputLine(lineNo, invoice, amount, currency, collected, insured)
                : new CollectionInputLine(lineNo, invoice, amount, currency, collected, insured, "LINE-INVALID", $"File line {rowNumber}: {problem}."));
        }

        if (lines.Count == 0)
        {
            return Invalid("The file has a header but no lines.");
        }

        return lines;
    }

    private static DomainError Invalid(string message) => DomainError.Of(ModuleCode.BIL, "REPORT-INVALID", message);
}

/// <summary>
/// Applies an intermediary's collection report (BO-BIL-15a, REQ-BIL-234..237). Steps: the producer code must carry the collect-premium
/// authority (PTY, <c>pty.ProducerCode.validate</c>; the appointment by product is not a collection matter); one report per producer
/// code and reference (a second is a duplicate); a stated remittance total must equal the lines; then every line is matched to its invoice by
/// number and recorded as a payment through the ordinary <c>bil.Payment.take</c> logic (so receipt, ledger entry and allocation are those of
/// every other intake). A line whose invoice is unknown goes to the legal entity's suspense account; an amount that is not the open amount waits
/// in suspense on the invoice's account; an unreadable or unrecordable line is rejected and posts nothing.
/// </summary>
internal sealed class IntermediaryCollectionProcessor(
    BillingDbContext db, TakePaymentHandler take, BankReconciler reconciler, IPartyProducerCodeService producerCodes, LedgerWriter ledger, RequestContext context, IClock clock)
{
    public const int MaxLines = 2000;

    public async Task<Result<(IntermediaryCollectionView View, List<IntermediaryCollectionLineOutcome> Lines)>> ApplyAsync(
        string producerCode, string reportRef, BusinessDate? reportDate, string source, string contentHash, List<CollectionInputLine> input,
        IntermediaryCollectionReceiptData? receiptData, CancellationToken cancellationToken)
    {
        var legalEntity = ledger.LegalEntityId;
        producerCode = producerCode.Trim();
        reportRef = reportRef.Trim();

        var producer = await producerCodes.ValidateAsync(
            new ProducerCodeValidateRequest { ProducerCode = producerCode, Product = string.Empty, TransactionType = "PremiumCollection" }, null, cancellationToken).ConfigureAwait(false);
        var blocking = producer.Reasons.Where(r => r != "PRODUCT_NOT_APPOINTED").ToList();
        if (blocking.Count > 0 || producer.Authorities?.CollectPremium != true)
        {
            return DomainError.Of(ModuleCode.BIL, "NO-COLLECT-AUTHORITY", "The producer code is not valid or has no authority to collect premium.");
        }

        var lockKey = "bil.intermediary-collection:" + legalEntity.Value.ToString("D") + ":" + producerCode + ":" + reportRef;
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", cancellationToken).ConfigureAwait(false);
        if (await db.IntermediaryCollections.AsNoTracking().AnyAsync(c => c.LegalEntityId == legalEntity && c.ProducerCode == producerCode && c.ReportRef == reportRef, cancellationToken).ConfigureAwait(false))
        {
            return DomainError.Of(ModuleCode.BIL, "DUPLICATE", $"The report {reportRef} of producer code {producerCode} was reported before.");
        }

        var currency = receiptData?.TotalAmount?.Currency.Code ?? input.FirstOrDefault(l => l.ErrorCode is null)?.Currency ?? "EUR";
        if (receiptData?.TotalAmount is { } total)
        {
            var readable = input.Where(l => l.ErrorCode is null).ToList();
            if (readable.Count == input.Count && readable.All(l => l.Currency == currency) && readable.Sum(l => l.Amount) != total.Amount)
            {
                return DomainError.Of(ModuleCode.BIL, "AMOUNT-MISMATCH", "The total of the receipt data is not the sum of the lines.");
            }
        }

        var now = clock.Now;
        var collection = new IntermediaryCollectionRow
        {
            CollectionId = Guid.CreateVersion7(),
            LegalEntityId = legalEntity,
            ProducerCode = producerCode,
            ReportRef = reportRef,
            Source = source,
            ContentHash = contentHash,
            ReportDate = reportDate ?? ledger.Today,
            Currency = currency,
            ReportedTotal = receiptData?.TotalAmount?.Amount,
            BankReference = receiptData?.BankReference,
            ReportedAt = now,
            ReportedBy = context.Actor.ToString(),
        };
        db.IntermediaryCollections.Add(collection);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        var valueDate = receiptData?.ValueDate;
        var rows = new List<IntermediaryCollectionLineRow>(input.Count);
        foreach (var line in input)
        {
            var row = await ApplyLineAsync(collection, line, valueDate, cancellationToken).ConfigureAwait(false);
            db.IntermediaryCollectionLines.Add(row);
            rows.Add(row);
        }

        collection.LineCount = rows.Count;
        collection.AppliedCount = rows.Count(r => r.Status == CollectionLineStates.Applied);
        collection.SuspenseCount = rows.Count(r => r.Status == CollectionLineStates.Suspense);
        collection.RejectedCount = rows.Count(r => r.Status == CollectionLineStates.Rejected);
        collection.AppliedAmount = rows.Where(r => r.Status == CollectionLineStates.Applied).Sum(r => r.Amount);
        collection.SuspenseAmount = rows.Where(r => r.Status == CollectionLineStates.Suspense).Sum(r => r.Amount);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return (View(collection), [.. rows.Select(Outcome)]);
    }

    private async Task<IntermediaryCollectionLineRow> ApplyLineAsync(IntermediaryCollectionRow collection, CollectionInputLine line, BusinessDate? valueDate, CancellationToken cancellationToken)
    {
        var row = new IntermediaryCollectionLineRow
        {
            LineId = Guid.CreateVersion7(),
            CollectionId = collection.CollectionId,
            LegalEntityId = collection.LegalEntityId,
            LineNo = line.LineNo,
            InvoiceNumber = line.InvoiceNumber is { Length: > 60 } ? line.InvoiceNumber[..60] : line.InvoiceNumber,
            InsuredReference = line.InsuredReference is { Length: > 140 } ? line.InsuredReference[..140] : line.InsuredReference,
            CollectedOn = line.CollectedOn,
            Amount = line.Amount,
            Currency = collection.Currency,
            Status = CollectionLineStates.Rejected,
        };
        if (line.ErrorCode is not null)
        {
            row.ErrorCode = line.ErrorCode;
            row.Message = line.Message;
            return row;
        }

        if (line.Amount <= 0m || line.Amount * 100m % 1m != 0m)
        {
            return Reject(row, "AMOUNT", "The amount must be positive and in minor units.");
        }

        if (line.Currency != collection.Currency)
        {
            return Reject(row, "CURRENCY", $"The line is in {line.Currency}; the report is in {collection.Currency}.");
        }

        var invoice = await db.Invoices.AsNoTracking()
            .Where(i => i.LegalEntityId == collection.LegalEntityId && i.Kind == "INVOICE" && i.InvoiceNumber == line.InvoiceNumber)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        BillingAccountId accountId;
        if (invoice is not null)
        {
            accountId = invoice.BillingAccountId;
        }
        else
        {
            accountId = (await reconciler.SuspenseAccountAsync(collection.LegalEntityId, collection.Currency, cancellationToken).ConfigureAwait(false)).BillingAccountId;
        }

        var request = new PaymentTakeRequest
        {
            BillingAccountId = accountId,
            Amount = new Money(line.Amount, Currency.FromCode(collection.Currency)),
            Method = PaymentTakeRequest.MethodValue.BankTransfer,
            ValueDate = valueDate ?? line.CollectedOn ?? collection.ReportDate,
            InvoiceId = invoice?.InvoiceId,
            BankReference = $"IC:{collection.CollectionId:N}:{line.LineNo}",
        };
        var taken = await take.HandleAsync(new TakePayment(request), cancellationToken).ConfigureAwait(false);
        if (taken.IsFailure)
        {
            return Reject(row, taken.Error!.Code.ToString(), taken.Error.Detail ?? "The payment could not be recorded.");
        }

        var response = taken.Value;
        row.ReceiptId = response.Receipt.ReceiptId;
        if (response.AllocationOutcome == PaymentTakeResponse.AllocationOutcomeValue.Allocated)
        {
            row.Status = CollectionLineStates.Applied;
            return row;
        }

        row.Status = CollectionLineStates.Suspense;
        row.SuspenseItemId = await db.SuspenseItems.AsNoTracking().Where(i => i.ReceiptId == response.Receipt.ReceiptId)
            .Select(i => (Guid?)i.SuspenseItemId).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        row.Message = invoice is null
            ? "No invoice has this number; the cash is unapplied in suspense."
            : "The amount is not the open amount of the invoice; the cash waits in suspense on its account.";
        return row;
    }

    private static IntermediaryCollectionLineRow Reject(IntermediaryCollectionLineRow row, string code, string message)
    {
        row.Status = CollectionLineStates.Rejected;
        row.ErrorCode = code;
        row.Message = message;
        return row;
    }

    internal static IntermediaryCollectionView View(IntermediaryCollectionRow c) => new()
    {
        CollectionId = c.CollectionId,
        ProducerCode = c.ProducerCode,
        ReportRef = c.ReportRef,
        Source = c.Source == "FILE" ? IntermediaryCollectionView.SourceValue.File : IntermediaryCollectionView.SourceValue.Report,
        Status = c.AppliedCount == c.LineCount ? IntermediaryCollectionView.StatusValue.Applied : IntermediaryCollectionView.StatusValue.Partial,
        ReportDate = c.ReportDate,
        Currency = c.Currency,
        LineCount = c.LineCount,
        AppliedCount = c.AppliedCount,
        SuspenseCount = c.SuspenseCount,
        RejectedCount = c.RejectedCount,
        AppliedAmount = new Money(c.AppliedAmount, Currency.FromCode(c.Currency)),
        SuspenseAmount = new Money(c.SuspenseAmount, Currency.FromCode(c.Currency)),
        BankReference = c.BankReference,
        ReportedBy = c.ReportedBy,
        ReportedAt = c.ReportedAt,
    };

    internal static IntermediaryCollectionLineOutcome Outcome(IntermediaryCollectionLineRow r) => new()
    {
        LineNo = r.LineNo,
        InvoiceNumber = r.InvoiceNumber,
        Amount = r.Amount > 0m ? new Money(r.Amount, Currency.FromCode(r.Currency)) : null,
        Status = r.Status switch
        {
            CollectionLineStates.Applied => IntermediaryCollectionLineOutcome.StatusValue.Applied,
            CollectionLineStates.Suspense => IntermediaryCollectionLineOutcome.StatusValue.Suspense,
            _ => IntermediaryCollectionLineOutcome.StatusValue.Rejected,
        },
        ReceiptId = r.ReceiptId,
        SuspenseItemId = r.SuspenseItemId,
        ErrorCode = r.ErrorCode,
        Message = r.Message,
    };
}

internal sealed class ReportIntermediaryCollectionHandler(IntermediaryCollectionProcessor processor)
    : ICommandHandler<ReportIntermediaryCollection, IntermediaryCollectionReportResponse>
{
    public async Task<Result<IntermediaryCollectionReportResponse>> HandleAsync(ReportIntermediaryCollection command, CancellationToken cancellationToken)
    {
        var r = command.Request;
        var lines = new List<CollectionInputLine>(r.Items.Count);
        foreach (var item in r.Items)
        {
            lines.Add(new CollectionInputLine(lines.Count + 1, item.InvoiceNumber?.Trim(), item.Amount.Amount, item.Amount.Currency.Code, item.CollectedOn, item.InsuredReference));
        }

        var hash = Sha256Hash.ComputeUtf8(string.Join('|', lines.Select(l => string.Create(CultureInfo.InvariantCulture, $"{l.InvoiceNumber};{l.Amount};{l.Currency}")))).Value;
        var applied = await processor.ApplyAsync(r.ProducerCode, r.ReportRef, r.ReportDate, "REPORT", hash, lines, r.ReceiptData, cancellationToken).ConfigureAwait(false);
        return applied.IsFailure
            ? applied.Error!
            : new IntermediaryCollectionReportResponse { Collection = applied.Value.View, PerLineOutcome = applied.Value.Lines };
    }
}

internal sealed class ReportIntermediaryCollectionFileHandler(IntermediaryCollectionProcessor processor)
    : ICommandHandler<ReportIntermediaryCollectionFile, IntermediaryCollectionReportFileResponse>
{
    public async Task<Result<IntermediaryCollectionReportFileResponse>> HandleAsync(ReportIntermediaryCollectionFile command, CancellationToken cancellationToken)
    {
        var r = command.Request;
        var parsed = CollectionCsv.Parse(r.Content);
        if (parsed.IsFailure)
        {
            return parsed.Error!;
        }

        var hash = Sha256Hash.ComputeUtf8(r.Content).Value;
        var applied = await processor.ApplyAsync(r.ProducerCode, r.ReportRef, r.ReportDate, "FILE", hash, parsed.Value, r.ReceiptData, cancellationToken).ConfigureAwait(false);
        return applied.IsFailure
            ? applied.Error!
            : new IntermediaryCollectionReportFileResponse { Collection = applied.Value.View, PerLineOutcome = applied.Value.Lines };
    }
}

internal sealed class IntermediaryCollectionAuditor<TCommand, TResponse> : ICommandAuditor<TCommand, TResponse>
    where TCommand : ICommand<TResponse>
{
    public CommandAuditFacts Describe(TCommand command, Result<TResponse>? result)
    {
        IntermediaryCollectionView? view = result is { IsSuccess: true } ok
            ? ok.Value switch { IntermediaryCollectionReportResponse a => a.Collection, IntermediaryCollectionReportFileResponse b => b.Collection, _ => null }
            : null;
        var id = view?.CollectionId.ToString("D") ?? "new";
        return new CommandAuditFacts
        {
            ObjectRef = new ObjectRef(ModuleCode.BIL, "IntermediaryCollection", id),
            BusinessKeys = BusinessKeys.Empty.With("collectionId", id),
            Changes = view is null
                ? []
                : AuditDiff.Compute(null, new { view.ProducerCode, view.ReportRef, view.LineCount, view.AppliedCount, view.SuspenseCount, view.RejectedCount }),
        };
    }
}
