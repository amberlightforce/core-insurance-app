using CoreIns.Modules.Product.Queries;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Product.Api;

/// <summary>REST facade of <c>pfc.ReferenceTable.get</c> (versioned lookup tables, effective-dated by <c>validAt</c>).</summary>
[ApiController]
[Route("api/pfc/v1/reference-tables")]
internal sealed class ReferenceTablesController : ControllerBase
{
    /// <summary>pfc.ReferenceTable.get: the rows of table <c>code</c> in an exact <c>version</c>, or the version effective on <c>validAt</c> (default today).</summary>
    [HttpGet("get")]
    [Authorize(Policy = ProductPermissions.ReferenceTableGet)]
    public async Task<IResult> GetAsync(
        [FromQuery] string? code, [FromQuery] string? version, [FromQuery] string? validAt,
        [FromServices] ReferenceTableQueries queries, [FromServices] IClock clock, CancellationToken cancellationToken)
    {
        if (!ProductVersionsController.TryTime(clock, validAt, null, out var valid, out _))
        {
            return this.ProblemOf(DomainError.Of(ModuleCode.PFC, "INVALID-REQUEST", "validAt must be a date or instant."));
        }

        return this.Respond(await queries.GetTableAsync(code, version, valid, cancellationToken).ConfigureAwait(false));
    }
}

/// <summary>REST facade of <c>pfc.LegacyXref.get</c> (legacy code to product and coverage code).</summary>
[ApiController]
[Route("api/pfc/v1/legacy-xrefs")]
internal sealed class LegacyXrefsController : ControllerBase
{
    /// <summary>pfc.LegacyXref.get: the core product (and coverage) code of a legacy scheme and code.</summary>
    [HttpGet("get")]
    [Authorize(Policy = ProductPermissions.LegacyXrefGet)]
    public async Task<IResult> GetAsync(
        [FromQuery] string? legacyScheme, [FromQuery] string? legacyCode, [FromServices] ReferenceTableQueries queries, CancellationToken cancellationToken) =>
        this.Respond(await queries.GetXrefAsync(legacyScheme, legacyCode, cancellationToken).ConfigureAwait(false));
}
