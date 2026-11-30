using CoreIns.Modules.Product.Commands;
using CoreIns.Modules.Product.Contracts.Api;
using CoreIns.Modules.Product.Queries;
using CoreIns.Platform.Commands;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Product.Api;

/// <summary>REST facade of the product-governance (POG) record, BO-PFC-06a: get, patch, record a review, record a test.</summary>
[ApiController]
[Route("api/pfc/v1/pogs")]
internal sealed class PogsController : ControllerBase
{
    /// <summary>pfc.Pog.get: the POG of a product with its testing summary and review status.</summary>
    [HttpGet("get")]
    [Authorize(Policy = ProductPermissions.PogGet)]
    public async Task<IResult> GetAsync(
        [FromQuery] string? product, [FromQuery] string? version, [FromQuery] string? includeDistributorPack,
        [FromServices] PogQueries queries, CancellationToken cancellationToken) =>
        this.Respond(await queries.GetPogAsync(product, includeDistributorPack, cancellationToken).ConfigureAwait(false));

    /// <summary>pfc.Pog.update: merge patch, <c>recordVersion</c> checked.</summary>
    [HttpPatch("{id:guid}")]
    [Authorize(Policy = ProductPermissions.PogUpdate)]
    public async Task<IResult> UpdateAsync(
        Guid id, [FromBody] PogUpdateRequest request,
        [FromServices] ICommandHandler<UpdatePog, PogUpdateResponse> handler, CancellationToken cancellationToken) =>
        this.Respond(await handler.HandleAsync(new UpdatePog(id, request), cancellationToken).ConfigureAwait(false));

    /// <summary>pfc.Pog.recordReview: appends a review and moves the next review date.</summary>
    [HttpPost("record-review")]
    [Authorize(Policy = ProductPermissions.PogRecordReview)]
    public async Task<IResult> RecordReviewAsync(
        [FromBody] PogRecordReviewRequest request,
        [FromServices] ICommandHandler<RecordPogReview, PogRecordReviewResponse> handler, CancellationToken cancellationToken) =>
        this.Respond(await handler.HandleAsync(new RecordPogReview(request), cancellationToken).ConfigureAwait(false));

    /// <summary>pfc.Pog.recordTest: appends a test result.</summary>
    [HttpPost("record-test")]
    [Authorize(Policy = ProductPermissions.PogRecordTest)]
    public async Task<IResult> RecordTestAsync(
        [FromBody] PogRecordTestRequest request,
        [FromServices] ICommandHandler<RecordPogTest, PogRecordTestResponse> handler, CancellationToken cancellationToken) =>
        this.Respond(await handler.HandleAsync(new RecordPogTest(request), cancellationToken).ConfigureAwait(false));
}

/// <summary>REST facade of <c>pfc.RegulatoryMapping.get</c>: the regulatory codes of the product behind an artefact hash.</summary>
[ApiController]
[Route("api/pfc/v1/regulatory-mappings")]
internal sealed class RegulatoryMappingsController : ControllerBase
{
    /// <summary>pfc.RegulatoryMapping.get: <c>id</c> is the artefact hash; coverage, regime and taxonomyVersion narrow the result.</summary>
    [HttpGet("{id}")]
    [Authorize(Policy = ProductPermissions.RegulatoryMappingGet)]
    public async Task<IResult> GetAsync(
        string id, [FromQuery] string? coverage, [FromQuery] string? regime, [FromQuery] string? taxonomyVersion,
        [FromServices] PogQueries queries, CancellationToken cancellationToken) =>
        this.Respond(await queries.GetMappingAsync(id, coverage, regime, taxonomyVersion, cancellationToken).ConfigureAwait(false));
}
