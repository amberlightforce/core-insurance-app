using CoreIns.Modules.Migration.Commands;
using CoreIns.Modules.Migration.Services.Archive;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Modules.Migration.Api;

/// <summary>REST facade of the legacy archive load and verification (BO-MIG-15; contracts/openapi/mig.yaml mig.Archive.load, mig.Archive.verify).</summary>
[ApiController]
[Route("api/mig/v1/archives")]
internal sealed class ArchiveLoadController : ControllerBase
{
    [HttpPost("load")]
    [Authorize(Policy = "mig.Archive.load")]
    public async Task<IResult> LoadAsync([FromBody] ArchiveLoadBody body, [FromServices] ICommandHandler<LoadArchive, ArchiveLoadView> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new LoadArchive(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpPost("verify")]
    [Authorize(Policy = "mig.Archive.verify")]
    public async Task<IResult> VerifyAsync([FromBody] ArchiveVerifyBody body, [FromServices] ICommandHandler<VerifyArchive, ArchiveVerifyView> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new VerifyArchive(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}
