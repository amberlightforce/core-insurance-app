using CoreIns.Modules.Rating.Contracts.Api;

namespace CoreIns.Modules.Rating.Contracts.Servicing;

/// <summary>
/// <c>rat.Proration.prorate</c> as an in-process service (REQ-RAT-004), over the generated request and response. The contract exposes
/// no generated in-process interface for this operation (exposure: ui), so this port is hand-written. Pure apart from the MKT rounding
/// call and the read of the product artefact's day count. Errors: <c>RAT-ERR-CONVENTION</c>, <c>RAT-ERR-PERIOD</c>, <c>RAT-ERR-INPUT</c>.
/// </summary>
public interface IRatingProrationEngine
{
    /// <summary>Turns annual rates into amounts for the given periods (half-open, whole Athens dates).</summary>
    Task<ProrationProrateResponse> ProrateAsync(ProrationProrateRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// <c>rat.DayCount.yearFraction</c> as an in-process service (REQ-RAT-004, REQ-RAT-155..156, D-SL3-04): the day count and year fraction of
/// periods inside a term, using the same arithmetic as <see cref="IRatingProrationEngine"/> but with no amounts and no rounding.
/// Errors: <c>RAT-ERR-CONVENTION</c>, <c>RAT-ERR-PERIOD</c>, <c>RAT-ERR-INPUT</c>.
/// </summary>
public interface IRatingDayCountService
{
    /// <summary>Day counts and year fractions per period (half-open, whole Athens dates).</summary>
    Task<DayCountYearFractionResponse> YearFractionAsync(DayCountYearFractionRequest request, CancellationToken cancellationToken = default);
}
