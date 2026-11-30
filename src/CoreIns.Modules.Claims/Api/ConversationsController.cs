using CoreIns.Modules.Claims.Commands;
using CoreIns.Modules.Claims.Commands.Conversations;
using CoreIns.Modules.Claims.Contracts.Api;
using CoreIns.Modules.Claims.Persistence;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Http;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Claims.Api;

/// <summary>REST facade of <c>clm.Conversation.*</c> and <c>clm.Diary.*</c> (BO-CLM-12): claim messages and the claim diary.</summary>
[ApiController]
[Route("api/clm/v1")]
internal sealed class ConversationsController : ControllerBase
{
    /// <summary>clm.Conversation.send.</summary>
    [HttpPost("conversations/send")]
    [Authorize(Policy = "clm.Conversation.send")]
    public async Task<IResult> SendAsync(
        [FromBody] ConversationSendRequest request, [FromServices] ICommandHandler<SendConversation, ConversationSendResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new SendConversation(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>clm.Conversation.schedule.</summary>
    [HttpPost("conversations/schedule")]
    [Authorize(Policy = "clm.Conversation.schedule")]
    public async Task<IResult> ScheduleAsync(
        [FromBody] ConversationScheduleRequest request, [FromServices] ICommandHandler<ScheduleConversation, ConversationScheduleResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ScheduleConversation(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>clm.Conversation.list: the messages of one claim, newest first, keyset-paged.</summary>
    [HttpGet("conversations")]
    [Authorize(Policy = "clm.Conversation.list")]
    public async Task<IResult> ListAsync(
        [FromQuery] string? claimId, [FromQuery] string? cursor, [FromQuery] int? limit, [FromServices] ConversationReader reader, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(claimId, out var guid))
        {
            return HttpResults.Problem(ClaimSupport.NotFound("claim"), HttpContext);
        }

        var legalEntity = ClaimsQueryContext.LegalEntity(HttpContext.RequestServices);
        return (await reader.ListAsync(legalEntity, new ClaimId(guid), cursor, limit, cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
    }

    /// <summary>clm.Diary.create.</summary>
    [HttpPost("diary/create")]
    [Authorize(Policy = "clm.Diary.create")]
    public async Task<IResult> CreateDiaryAsync(
        [FromBody] DiaryCreateRequest request, [FromServices] ICommandHandler<CreateDiaryEntry, DiaryCreateResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new CreateDiaryEntry(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>clm.Diary.complete.</summary>
    [HttpPost("diary/complete")]
    [Authorize(Policy = "clm.Diary.complete")]
    public async Task<IResult> CompleteDiaryAsync(
        [FromBody] DiaryCompleteRequest request, [FromServices] ICommandHandler<CompleteDiaryEntry, DiaryCompleteResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new CompleteDiaryEntry(request), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>clm.Diary.list: the entries of one claim by due date; notes are null on a restricted claim.</summary>
    [HttpGet("claims/{id}/diary")]
    [Authorize(Policy = "clm.Diary.list")]
    public async Task<IResult> ListDiaryAsync(string id, [FromServices] ClaimsDbContext db, [FromServices] DiarySupport support, CancellationToken cancellationToken)
    {
        var legalEntity = ClaimsQueryContext.LegalEntity(HttpContext.RequestServices);
        var claimId = Guid.TryParse(id, out var guid) ? new ClaimId(guid) : (ClaimId?)null;
        var insured = claimId is null
            ? null
            : await db.Claims.AsNoTracking().Where(c => c.LegalEntityId == legalEntity && c.ClaimId == claimId.Value)
                .Select(c => (PartyId?)c.InsuredPartyId).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (insured is null)
        {
            return HttpResults.Problem(ClaimSupport.NotFound("claim"), HttpContext);
        }

        var rows = await db.DiaryEntries.AsNoTracking().Where(d => d.LegalEntityId == legalEntity && d.ClaimId == claimId!.Value)
            .OrderBy(d => d.DueDate).ThenBy(d => d.DiaryId).Take(200).ToListAsync(cancellationToken).ConfigureAwait(false);
        var hide = await support.IsRestrictedAsync(insured.Value, cancellationToken).ConfigureAwait(false);
        var items = new List<DiaryEntryView>(rows.Count);
        foreach (var row in rows)
        {
            items.Add(await support.ViewAsync(row, hide, cancellationToken).ConfigureAwait(false));
        }

        return Results.Ok(new DiaryListPage { Items = items, NextCursor = null, Limit = 200 });
    }
}
