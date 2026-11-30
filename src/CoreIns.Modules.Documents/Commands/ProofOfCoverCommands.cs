using System.Globalization;
using CoreIns.Modules.Documents.Contracts;
using CoreIns.Modules.Documents.Domain;
using CoreIns.Modules.Policy.Contracts;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.Extensions.Options;

namespace CoreIns.Modules.Documents.Commands;

/// <summary>
/// <c>doc.ProofOfCover.issue</c> (BO-DOC-08): the cover note of a bound policy transaction. The payload comes from POL through
/// <see cref="IPolicyCoverReader"/>; the letter goes to the policyholder. <paramref name="OnBehalfOfParty"/> is the party asking (a customer or
/// broker client); when it is set it must be the policyholder.
/// </summary>
internal sealed record IssueProofOfCover(PolicyTransactionId TransactionId, PartyId? OnBehalfOfParty = null) : ICommand<DocumentRequestOutcome>;

internal sealed class IssueProofOfCoverHandler(
    IPolicyCoverReader policies,
    ICommandHandler<RequestDocument, DocumentRequestOutcome> requests,
    RequestContext context,
    IClock clock,
    IOptions<DocumentsOptions> options) : ICommandHandler<IssueProofOfCover, DocumentRequestOutcome>
{
    /// <summary>Terms that carry cover: scheduled (not started yet), in force, or in force with a pending cancellation.</summary>
    private static readonly HashSet<string> CoveringStates = new(StringComparer.OrdinalIgnoreCase) { "SCHEDULED", "IN_FORCE", "PENDING_CANCELLATION" };

    public async Task<Result<DocumentRequestOutcome>> HandleAsync(IssueProofOfCover command, CancellationToken cancellationToken)
    {
        var cover = await policies.GetBoundAsync(command.TransactionId, cancellationToken).ConfigureAwait(false);
        if (cover is null)
        {
            return DomainError.Of(ModuleCode.DOC, "NOT-BOUND", "The transaction does not exist or is not bound; a cover note is issued only for a bound transaction.");
        }

        if (command.OnBehalfOfParty is { } requester && requester != cover.PolicyholderPartyId)
        {
            return DomainError.Of(ModuleCode.DOC, "FORBIDDEN", "Only the policyholder can obtain the cover note of the policy.");
        }

        if (!CoveringStates.Contains(cover.TermState))
        {
            return DomainError.Of(ModuleCode.DOC, "NOT-BOUND", "The policy term no longer carries cover; no cover note is issued.");
        }

        var zone = options.Value.Zone;
        var language = context.Language.ToString().ToLowerInvariant();
        language = Templates.IsLanguage(language) ? language : "el";
        var placeholders = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["policyNumber"] = cover.PolicyNumber,
            ["productCode"] = cover.ProductCode,
            ["productVersion"] = cover.ProductVersion,
            ["termNumber"] = cover.TermNumber.ToString(CultureInfo.InvariantCulture),
            ["termFrom"] = Date(cover.TermFrom, zone),
            ["termTo"] = Date(cover.TermTo, zone),
            ["effectiveOn"] = Date(cover.EffectiveAt, zone),
            ["currency"] = cover.Currency,
            ["total"] = cover.Total.ToString("0.00", CultureInfo.InvariantCulture),
            ["issuedOn"] = Date(clock.Now, zone),
        };

        // One cover note per policy and term: a later transaction of the same term returns the note already issued (TODO(hardening): reissue on a change of cover).
        var requestNo = $"POC-{cover.PolicyId.Value:N}-T{cover.TermNumber}";
        var subject = new ObjectRef(ModuleCode.POL, "Policy", cover.PolicyId.Value.ToString("D"));
        var spec = new DocumentRequestSpec(Templates.ProofOfCover, requestNo, subject, cover.PolicyholderPartyId, language, placeholders);
        return await requests.HandleAsync(new RequestDocument(spec), cancellationToken).ConfigureAwait(false);
    }

    private static string Date(Instant instant, TimeZoneInfo zone) => instant.ToBusinessDate(zone).Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
