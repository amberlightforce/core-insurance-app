using CoreIns.Modules.Work.Contracts.Api;
using CoreIns.Modules.Work.Search;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Http;
using CoreIns.SharedKernel.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Work.Api;

/// <summary>REST facade of the desktop, global search, palette and recent items (BO-WRK-14; contracts/openapi/wrk.yaml).</summary>
[ApiController]
[Route("api/wrk/v1")]
internal sealed class SearchController : ControllerBase
{
    public const string DesktopPermission = "wrk.Desktop.get";
    public const string SearchPermission = "wrk.Search.global";
    public const string PalettePermission = "wrk.Palette.query";
    public const string RecentListPermission = "wrk.RecentItem.list";
    public const string RecentRecordPermission = "wrk.RecentItem.record";

    /// <summary>wrk.Desktop.get: my counters, due soon and recent items.</summary>
    [HttpGet("desktop/get")]
    [Authorize(Policy = DesktopPermission)]
    public async Task<IResult> DesktopAsync([FromServices] DesktopService desktop, CancellationToken cancellationToken) =>
        Result.Success(await desktop.GetAsync(cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>wrk.Search.global (POST so the text never travels in a URL; a read, no Idempotency-Key).</summary>
    [HttpPost("search/global")]
    [SkipIdempotency]
    [Authorize(Policy = SearchPermission)]
    public async Task<IResult> GlobalAsync([FromBody] GlobalSearchBody body, [FromServices] GlobalSearchService search, CancellationToken cancellationToken) =>
        (await search.SearchAsync(body, cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>wrk.Palette.query.</summary>
    [HttpGet("palette/query")]
    [Authorize(Policy = PalettePermission)]
    public IResult Palette([FromQuery] string? q, [FromQuery] string? cursor, [FromQuery] int? limit, [FromServices] PaletteService palette) =>
        palette.Query(q, cursor, limit).ToHttpResult(HttpContext);

    /// <summary>wrk.RecentItem.list.</summary>
    [HttpGet("recent-items")]
    [Authorize(Policy = RecentListPermission)]
    public async Task<IResult> RecentAsync([FromServices] RecentItemService recent, CancellationToken cancellationToken)
    {
        var items = await recent.ListAsync(RecentItemService.ListSize, cancellationToken).ConfigureAwait(false);
        return Result.Success(new RecentItemListResponse
        {
            GroupedResults = System.Text.Json.JsonSerializer.SerializeToElement(
                items.Select(i => new { objectRef = i.ObjectRef, label = i.Label, viewedAt = i.ViewedAt }).ToList(), CoreIns.SharedKernel.Json.SharedKernelJson.Options),
        }).ToHttpResult(HttpContext);
    }

    /// <summary>wrk.RecentItem.record: remembers that the caller opened an object.</summary>
    [HttpPost("recent-items/record")]
    [Authorize(Policy = RecentRecordPermission)]
    public async Task<IResult> RecordAsync([FromBody] RecentRecordBody body, [FromServices] RecentItemService recent, CancellationToken cancellationToken) =>
        (await recent.RecordAsync(body.ObjectRef, body.Label, cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}

/// <summary>Body of <c>wrk.RecentItem.record</c>.</summary>
internal sealed record RecentRecordBody(string? ObjectRef, string? Label);
