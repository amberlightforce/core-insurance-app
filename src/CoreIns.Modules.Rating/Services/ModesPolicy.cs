using CoreIns.Modules.Rating.Contracts.Api;
using CoreIns.Modules.Rating.Contracts.Events;
using CoreIns.Modules.Rating.Domain;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Results;
using Mode = CoreIns.Modules.Rating.Contracts.Api.RateRateRequest.EnvelopeDetail.ModeValue;

namespace CoreIns.Modules.Rating.Services;


/// <summary>
/// The rating modes of <c>rat.Rate.rate</c> and what each one changes (REQ-RAT-038..041, REQ-POL-093, REQ-POL-249 subset):
/// <list type="bullet">
/// <item><b>FULL / QUICK / DRY_RUN</b> (new business): the artefact is the one the caller names, else the one active on the rating basis date. Segments may be short-term (BO-RAT-10).</item>
/// <item><b>ENDORSEMENT</b>: rates under the term's pinned artefact, never the currently active one (REQ-POL-093). The pin is the envelope's <c>pinnedRatingArtefactHash</c>; it is mandatory, and an unknown hash or one that belongs to another product or version is <c>RAT-ERR-INPUT</c>. Segments are the changed part of one annual term (up to a year), not full years.</item>
/// <item><b>RENEWAL</b>: rates under the artefact active at the new term start, as the caller resolved it (<c>ratingArtefactHash</c>), which RAT verifies against the artefact active on the rating basis date (a stale or forged hash is <c>RAT-ERR-INPUT</c>); when none is named it is resolved on that date, which the caller sets to the new term start. Segments are full years like new business. No cap and no change explanation in this slice.</item>
/// </list>
/// ENDORSEMENT and RENEWAL are automated decisions (PRD-03 §6.2) and bindable; QUICK and DRY_RUN never are.
/// </summary>
internal static class RatingModes
{
    public static void EnsureSupported(Mode mode)
    {
        if (!Enum.IsDefined(mode))
        {
            throw Error("ENVELOPE", $"Mode {mode} is not available (FULL, QUICK, DRY_RUN, ENDORSEMENT and RENEWAL are).");
        }
    }

    /// <summary>Bindable ratings: FULL, ENDORSEMENT and RENEWAL.</summary>
    public static bool IsBindable(Mode mode) => mode is Mode.Full or Mode.Endorsement or Mode.Renewal;

    /// <summary>Automated-decision flag (REQ-RAT-036): true for ENDORSEMENT and RENEWAL; FULL keeps its slice-1 value (false).</summary>
    public static bool IsAutomatedDecision(Mode mode) => mode is Mode.Endorsement or Mode.Renewal;

    public static RatingCalculatedV1.ModeValue EventMode(Mode mode) => mode switch
    {
        Mode.Quick => RatingCalculatedV1.ModeValue.Quick,
        Mode.Endorsement => RatingCalculatedV1.ModeValue.Endorsement,
        Mode.Renewal => RatingCalculatedV1.ModeValue.Renewal,
        _ => RatingCalculatedV1.ModeValue.Full,
    };

    /// <summary>
    /// A renewal segment must be one full year. Every other mode (BO-RAT-10) accepts a short-term segment: it starts on the effective date and
    /// may end up to a year later (a term bound on 29 Feb ends on 28 Feb, so the test is the date arithmetic, not 365 days). The rates returned
    /// are always annual; a short term or a changed part of one is prorated by <c>rat.Proration.prorate</c> (BO-RAT-08).
    /// </summary>
    public static bool SegmentPeriodAllowed(Mode mode, DateRange period)
    {
        var end = period.End;
        return mode == Mode.Renewal
            ? end == period.Start.AddYears(1)
            : end is { } e && e > period.Start && e <= period.Start.AddYears(1);
    }

    public static string PeriodMessage(Mode mode, string segmentId) => mode == Mode.Renewal
        ? $"Segment {segmentId} must be one year: a renewal is rated for a full annual term."
        : $"Segment {segmentId} must end after it starts and no later than one year after it starts.";

    /// <summary>
    /// The artefact an ENDORSEMENT rates under: the term's pinned one. Nothing is resolved by date, so a newer activation never
    /// changes the price of a change inside an old term (REQ-POL-093).
    /// </summary>
    public static async Task<CompiledArtefact> ResolvePinnedAsync(
        RatingStore store, RateRateRequest.EnvelopeDetail envelope, string? version, CancellationToken cancellationToken)
    {
        var pinned = envelope.PinnedRatingArtefactHash
            ?? throw Error("INPUT", "ENDORSEMENT rates under the term's pinned rating artefact; send pinnedRatingArtefactHash.");
        if (envelope.RatingArtefactHash is { } other && other != pinned)
        {
            throw Error("INPUT", "ratingArtefactHash and pinnedRatingArtefactHash name different artefacts.");
        }

        var artefact = await store.LoadAsync(pinned.Value, cancellationToken).ConfigureAwait(false)
            ?? throw Error("INPUT", "The pinned rating artefact is unknown.");
        if (!string.Equals(artefact.Definition.ProductCode, envelope.ProductCode, StringComparison.Ordinal)
            || (version is not null && !string.Equals(artefact.Definition.ProductVersion, version, StringComparison.Ordinal)
                && !await store.HasFallbackBindingAsync(envelope.ProductCode, version, pinned.Value, null, cancellationToken).ConfigureAwait(false)))
        {
            throw Error("INPUT", "The pinned rating artefact does not belong to this product version.");
        }

        return artefact;
    }

    private static DomainException Error(string code, string detail) => new(DomainError.Of(ModuleCode.RAT, code, detail));
}
