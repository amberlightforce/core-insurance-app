using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CoreIns.Modules.Compliance.Contracts;
using CoreIns.Modules.Compliance.Contracts.Api;
using CoreIns.Modules.Work.Commands;
using CoreIns.Modules.Work.Contracts.Events;
using CoreIns.Modules.Work.Domain;
using CoreIns.Modules.Work.Notes;
using CoreIns.Modules.Work.Persistence;
using CoreIns.Modules.Work.Queries;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Contracts.Common;
using CoreIns.Platform.Contracts.Events;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Events;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Json;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Modules.Work.Requests;

/// <summary>Submit body: <c>objectRef</c> is <c>MOD/Type/id</c> of the business object the request is about.</summary>
internal sealed record RequestSubmitBody(
    string? RequestType, string? ObjectRef, string? Subject, string? Body, string? RequesterRealm, string? RequesterRef, string? Channel);

/// <summary>Reply, request-info, close and withdraw body: the request id and a text (the reason for close and withdraw).</summary>
internal sealed record RequestTextBody(Guid? Id, string? Text, string? Outcome = null, int? RecordVersion = null);

/// <summary>Convert body: the complaint text defaults to the request text.</summary>
internal sealed record RequestToComplaintBody(Guid? Id, string? Description, bool? Vulnerable);

/// <summary>A request as the staff UI sees it.</summary>
internal sealed record RequestView(
    Guid Id, string Number, string RequestType, string RequesterRealm, string RequesterRef, string Channel, string ObjectRef, string Subject, string Body,
    string Status, Guid ActivityId, string ActivityNumber, string Queue, string SlaPolicy, Instant TargetAt, string SlaStatus, Instant? AnsweredAt,
    Instant? ClosedAt, string? FinalStatus, string? CloseReason, Guid? ComplaintId, string? ComplaintNumber, string CreatedBy, Instant CreatedAt,
    Instant UpdatedAt, int RecordVersion, IReadOnlyList<RequestMessageView>? Messages)
{
    public JsonElement ToElement() => JsonSerializer.SerializeToElement(this, SharedKernelJson.Options);
}

/// <summary>One message of a request thread.</summary>
internal sealed record RequestMessageView(string Kind, string Body, string Author, Instant At);

/// <summary>A page of requests.</summary>
internal sealed record RequestPage(IReadOnlyList<RequestView> Items, string? NextCursor, int Limit);

/// <summary>
/// The back-office request rules (BO-WRK-09): a request is a thread (submission, information requests, replies) about a business object. Each one
/// opens a <c>WRK-REQ-HANDLE</c> activity in the REQUESTS queue, which carries the SLA; an answer completes it, a withdrawal cancels it.
/// Mutations run in the command pipeline's transaction.
/// TODO(hardening): requests types are free codes (no catalogue); the SLA is not paused while information is requested; the complaint conversion
/// is two steps (CMP, then WRK) and relies on the idempotency key of the CMP call for a retry.
/// </summary>
internal sealed partial class RequestService(
    WorkDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock, IEventPublisher events, ActivityEngine engine,
    WorkCatalogue catalogue, IServiceProvider services)
{
    public const string Pattern = "WRK-REQ-HANDLE";
    public const int MaxBodyLength = 4000;
    public const int DefaultLimit = 25;
    public const int MaxLimit = 200;

    [GeneratedRegex("^[A-Z][A-Z0-9_]{1,63}$")]
    private static partial Regex CodeRegex();

    private static readonly string[] Realms = ["STAFF", "AGENT", "BROKER", "CUSTOMER", "PARTNER"];

    private LegalEntityId LegalEntity =>
        legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));

    public async Task<Result<RequestRow>> SubmitAsync(RequestSubmitBody request, CancellationToken cancellationToken)
    {
        var obj = NoteService.ParseObject(request.ObjectRef);
        if (obj.IsFailure)
        {
            return obj.Error!;
        }

        var type = request.RequestType?.Trim().ToUpperInvariant();
        var subject = request.Subject?.Trim();
        var body = Clean(request.Body);
        var actor = await catalogue.ActorAsync(cancellationToken).ConfigureAwait(false);
        var realm = (request.RequesterRealm ?? "STAFF").Trim().ToUpperInvariant();
        var channel = (request.Channel ?? "UI").Trim().ToUpperInvariant();
        var requesterRef = request.RequesterRef?.Trim() is { Length: > 0 } r ? r : actor.Actor.Id;
        if (type is null || !CodeRegex().IsMatch(type) || subject is not { Length: > 0 and <= 200 } || subject.Any(char.IsControl) || body is null
            || !Realms.Contains(realm) || !CodeRegex().IsMatch(channel) || channel.Length > 32 || requesterRef.Length > 200 || requesterRef.Any(char.IsControl))
        {
            return WorkErrors.Invalid(
                $"requestType is an upper-case code, subject is 1..200 and body 1..{MaxBodyLength} characters, requesterRealm is {string.Join(", ", Realms)}, channel a code of at most 32 characters.");
        }

        var id = Guid.CreateVersion7();
        var now = clock.Now;
        var created = await engine.CreateAsync(
            new CreateActivityInput(Pattern, new ObjectRef(ModuleCode.WRK, "Request", id.ToString("D")), [obj.Value], ModuleCode.WRK, $"request:{id:D}"),
            returnExistingOnDuplicate: false, cancellationToken).ConfigureAwait(false);
        if (created.IsFailure)
        {
            return created.Error!;
        }

        var activity = created.Value;
        var row = new RequestRow
        {
            RequestId = id,
            LegalEntityId = LegalEntity,
            Number = $"REQ-{now.UtcDate.Value:yyyyMMdd}-{id.ToString("N", CultureInfo.InvariantCulture)[^8..].ToUpperInvariant()}",
            RequestType = type,
            RequesterRealm = realm,
            RequesterRef = requesterRef,
            Channel = channel,
            ObjectModule = obj.Value.Module.ToString(),
            ObjectType = obj.Value.Type,
            ObjectId = obj.Value.Id,
            Subject = subject,
            Body = body,
            Status = RequestRow.Open,
            ActivityId = activity.ActivityId,
            ActivityNumber = activity.Number,
            QueueCode = activity.QueueCode,
            SlaPolicy = activity.SlaPolicy,
            TargetAt = activity.TargetAt ?? now,
            CreatedBy = actor.Actor.Id,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Requests.Add(row);
        db.RequestMessages.Add(Message(row, RequestMessageRow.Submitted, body, row.CreatedBy, now));
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        events.Publish(Out(RequestReceivedV1.Descriptor, row, new RequestReceivedV1 { RequestType = type, RequesterRealm = realm, ObjectRef = obj.Value, Channel = channel }));
        return row;
    }

    /// <summary>A reply: staff answer the request (completing its activity); the requester answers a request for information (reopening it).</summary>
    public async Task<Result<RequestRow>> ReplyAsync(RequestTextBody request, CancellationToken cancellationToken)
    {
        var (row, actor, failure) = await LoadAsync(request.Id, cancellationToken).ConfigureAwait(false);
        var text = Clean(request.Text);
        if (failure is not null)
        {
            return failure;
        }

        if (text is null)
        {
            return WorkErrors.Invalid($"text is 1..{MaxBodyLength} characters.");
        }

        if (row!.Status is not (RequestRow.Open or RequestRow.InfoRequested))
        {
            return InvalidState("Only an open request can be replied to.");
        }

        var now = clock.Now;
        var mine = row.CreatedBy == actor!.Actor.Id;
        if (mine && row.Status == RequestRow.InfoRequested)
        {
            db.RequestMessages.Add(Message(row, RequestMessageRow.InfoProvided, text, actor.Actor.Id, now));
            row.Status = RequestRow.Open;
            Touch(row, now);
            return await SaveAsync(row, cancellationToken).ConfigureAwait(false);
        }

        if (mine)
        {
            return WorkErrors.Of(WorkErrors.Permission, "The requester cannot answer their own request.");
        }

        var closed = await engine.CloseForOwnerAsync(row.ActivityId, ActivityRow.Completed, "ANSWERED", null, cancellationToken).ConfigureAwait(false);
        if (closed.IsFailure)
        {
            return closed.Error!;
        }

        db.RequestMessages.Add(Message(row, RequestMessageRow.Reply, text, actor.Actor.Id, now));
        row.Status = RequestRow.Answered;
        row.AnsweredAt = now;
        Touch(row, now);
        var saved = await SaveAsync(row, cancellationToken).ConfigureAwait(false);
        if (saved.IsSuccess)
        {
            events.Publish(Out(RequestAnsweredV1.Descriptor, row, new RequestAnsweredV1
            {
                RequestNumber = row.Number,
                RequestType = row.RequestType,
                RequesterRealm = row.RequesterRealm,
                RequesterRef = row.RequesterRef,
                ObjectRef = ObjectOf(row),
                AnsweredAt = now,
                SlaStatus = SlaStatus(row, now),
            }));
        }

        return saved;
    }

    public async Task<Result<RequestRow>> RequestInfoAsync(RequestTextBody request, CancellationToken cancellationToken)
    {
        var (row, actor, failure) = await LoadAsync(request.Id, cancellationToken).ConfigureAwait(false);
        var text = Clean(request.Text);
        if (failure is not null)
        {
            return failure;
        }

        if (text is null)
        {
            return WorkErrors.Invalid($"text is 1..{MaxBodyLength} characters.");
        }

        if (row!.Status != RequestRow.Open)
        {
            return InvalidState("Information can only be requested on an open request.");
        }

        if (row.CreatedBy == actor!.Actor.Id)
        {
            return WorkErrors.Of(WorkErrors.Permission, "The requester cannot ask themselves for information.");
        }

        var now = clock.Now;
        db.RequestMessages.Add(Message(row, RequestMessageRow.InfoRequest, text, actor.Actor.Id, now));
        row.Status = RequestRow.InfoRequested;
        Touch(row, now);
        return await SaveAsync(row, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Withdraw: only the requester, and only before it is answered.</summary>
    public async Task<Result<RequestRow>> WithdrawAsync(RequestTextBody request, CancellationToken cancellationToken)
    {
        var (row, actor, failure) = await LoadAsync(request.Id, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        if (row!.CreatedBy != actor!.Actor.Id)
        {
            return WorkErrors.Of(WorkErrors.Permission, "Only the requester may withdraw a request.");
        }

        if (row.Status is not (RequestRow.Open or RequestRow.InfoRequested))
        {
            return InvalidState("Only an unanswered request can be withdrawn; close it instead.");
        }

        var reason = Reason(request.Text);
        if (reason.IsFailure)
        {
            return reason.Error!;
        }

        return await FinishAsync(row, RequestRow.Withdrawn, "WITHDRAWN", reason.Value, ActivityRow.Cancelled, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Close: CLOSED (default) or REJECTED. An unanswered request needs a reason; the requester may only close an answered one.</summary>
    public async Task<Result<RequestRow>> CloseAsync(RequestTextBody request, CancellationToken cancellationToken)
    {
        var (row, actor, failure) = await LoadAsync(request.Id, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var final = (request.Outcome ?? "CLOSED").Trim().ToUpperInvariant();
        var reason = Reason(request.Text);
        if (final is not ("CLOSED" or "REJECTED"))
        {
            return WorkErrors.Invalid("outcome is CLOSED or REJECTED.");
        }

        if (reason.IsFailure)
        {
            return reason.Error!;
        }

        if (row!.Status is not (RequestRow.Open or RequestRow.InfoRequested or RequestRow.Answered))
        {
            return InvalidState("The request is already final.");
        }

        var mine = row.CreatedBy == actor!.Actor.Id;
        if (mine && (row.Status != RequestRow.Answered || final == "REJECTED"))
        {
            return WorkErrors.Of(WorkErrors.Permission, "The requester may only close an answered request; withdraw it otherwise.");
        }

        if ((row.Status != RequestRow.Answered || final == "REJECTED") && reason.Value is null)
        {
            return WorkErrors.Of(WorkErrors.NoteRequired, "Closing an unanswered request, or rejecting one, needs a reason.");
        }

        return await FinishAsync(row, RequestRow.Closed, final, reason.Value, ActivityRow.Completed, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Opens a complaint in CMP from the request (through the compliance contract) and closes the request.</summary>
    public async Task<Result<RequestRow>> ToComplaintAsync(RequestToComplaintBody request, CancellationToken cancellationToken)
    {
        var (row, actor, failure) = await LoadAsync(request.Id, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        if (row!.Status is not (RequestRow.Open or RequestRow.InfoRequested or RequestRow.Answered))
        {
            return InvalidState("The request is already final.");
        }

        var description = Clean(request.Description) ?? row.Body;
        var complaints = services.GetService<IComplianceComplaintService>();
        if (complaints is null)
        {
            return WorkErrors.Of(WorkErrors.CapabilityOff, "The compliance complaint service is not available.");
        }

        var links = new List<ObjectRef> { new(ModuleCode.WRK, "Request", row.RequestId.ToString("D")), ObjectOf(row) };
        var party = ObjectOf(row) is { Module: ModuleCode.PTY } p && string.Equals(p.Type, "Party", StringComparison.OrdinalIgnoreCase) && Guid.TryParse(p.Id, out var partyId) ? partyId : (Guid?)null;
        var key = IdempotencyKey.From(new Guid(SHA256.HashData(Encoding.UTF8.GetBytes("wrk.Request.toComplaint:" + row.RequestId.ToString("D")))[..16]));
        ComplaintCreateResponse created;
        try
        {
            created = await complaints.CreateAsync(
                new ComplaintCreateRequest
                {
                    ComplainantPartyId = party,
                    Channel = row.Channel,
                    Description = description,
                    Vulnerable = request.Vulnerable,
                    Links = links,
                },
                new CommandOptions(key) { DryRun = context.DryRun },
                cancellationToken).ConfigureAwait(false);
        }
        catch (DomainException ex)
        {
            return ex.Error;
        }

        row.ComplaintId = created.Complaint?.ComplaintId?.Value;
        row.ComplaintNumber = created.Number;
        return await FinishAsync(row, RequestRow.Converted, "CLOSED", "CONVERTED_TO_COMPLAINT", ActivityRow.Completed, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Result<RequestView>> GetAsync(string id, CancellationToken cancellationToken)
    {
        var (row, actor, failure) = await LoadAsync(Guid.TryParse(id, out var guid) ? guid : null, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        return await ViewAsync(row!, withMessages: true, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Result<RequestPage>> ListAsync(string? cursor, int? limit, string? status, string? objectRef, CancellationToken cancellationToken)
    {
        var skip = 0;
        if (limit is < 1 or > MaxLimit || (cursor is not null && (!int.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out skip) || skip < 0)))
        {
            return WorkErrors.Invalid($"cursor is malformed or limit is outside 1..{MaxLimit}.");
        }

        var actor = await catalogue.ActorAsync(cancellationToken).ConfigureAwait(false);
        var legalEntity = LegalEntity;
        var user = actor.Actor.Id;
        var queues = actor.VisibleQueues;
        IQueryable<RequestRow> query = db.Requests.AsNoTracking().Where(r => r.LegalEntityId == legalEntity && (r.CreatedBy == user || queues.Contains(r.QueueCode)));
        if (!string.IsNullOrWhiteSpace(status))
        {
            var wanted = status.Trim().ToUpperInvariant();
            query = query.Where(r => r.Status == wanted);
        }

        if (!string.IsNullOrWhiteSpace(objectRef))
        {
            var obj = NoteService.ParseObject(objectRef);
            if (obj.IsFailure)
            {
                return obj.Error!;
            }

            var module = obj.Value.Module.ToString();
            var type = obj.Value.Type;
            var oid = obj.Value.Id;
            query = query.Where(r => r.ObjectModule == module && r.ObjectType == type && r.ObjectId == oid);
        }

        // TODO(hardening): keyset cursor; an offset cursor can skip or repeat rows while requests are added.
        var take = limit ?? DefaultLimit;
        var rows = await query.OrderByDescending(r => r.CreatedAt).ThenBy(r => r.RequestId).Skip(skip).Take(take + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        var now = clock.Now;
        return new RequestPage([.. rows.Take(take).Select(r => View(r, now, null))], rows.Count > take ? (skip + take).ToString(CultureInfo.InvariantCulture) : null, take);
    }

    public async Task<RequestView> ViewAsync(RequestRow row, bool withMessages, CancellationToken cancellationToken)
    {
        IReadOnlyList<RequestMessageView>? messages = null;
        if (withMessages)
        {
            var rows = await db.RequestMessages.AsNoTracking().Where(m => m.RequestId == row.RequestId).OrderBy(m => m.At).ThenBy(m => m.MessageId)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            messages = [.. rows.Select(m => new RequestMessageView(m.Kind, m.Body, m.Author, m.At))];
        }

        return View(row, clock.Now, messages);
    }

    private static RequestView View(RequestRow r, Instant now, IReadOnlyList<RequestMessageView>? messages) => new(
        r.RequestId, r.Number, r.RequestType, r.RequesterRealm, r.RequesterRef, r.Channel, $"{r.ObjectModule}/{r.ObjectType}/{r.ObjectId}", r.Subject, r.Body,
        r.Status, r.ActivityId, r.ActivityNumber, r.QueueCode, r.SlaPolicy, r.TargetAt, SlaStatus(r, now), r.AnsweredAt, r.ClosedAt, r.FinalStatus, r.CloseReason,
        r.ComplaintId, r.ComplaintNumber, r.CreatedBy, r.CreatedAt, r.UpdatedAt, r.RecordVersion, messages);

    private static string SlaStatus(RequestRow r, Instant now) =>
        r.AnsweredAt is { } answered ? (answered <= r.TargetAt ? "MET" : "BREACHED") : (r.ClosedAt is null && now > r.TargetAt ? "BREACHED" : "RUNNING");

    private async Task<Result<RequestRow>> FinishAsync(RequestRow row, string status, string finalStatus, string? reason, string activityState, CancellationToken cancellationToken)
    {
        var now = clock.Now;
        var closed = await engine.CloseForOwnerAsync(
            row.ActivityId, activityState, activityState == ActivityRow.Completed ? finalStatus : null, activityState == ActivityRow.Completed ? null : reason ?? finalStatus,
            cancellationToken).ConfigureAwait(false);
        if (closed.IsFailure)
        {
            return closed.Error!;
        }

        row.Status = status;
        row.FinalStatus = finalStatus;
        row.CloseReason = reason;
        row.ClosedAt = now;
        Touch(row, now);
        var saved = await SaveAsync(row, cancellationToken).ConfigureAwait(false);
        if (saved.IsSuccess)
        {
            events.Publish(Out(RequestClosedV1.Descriptor, row, new RequestClosedV1
            {
                FinalStatus = finalStatus switch
                {
                    "WITHDRAWN" => RequestClosedV1.FinalStatusValue.Withdrawn,
                    "REJECTED" => RequestClosedV1.FinalStatusValue.Rejected,
                    _ => RequestClosedV1.FinalStatusValue.Closed,
                },
                Reason = reason,
            }));
        }

        return saved;
    }

    private async Task<Result<RequestRow>> SaveAsync(RequestRow row, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return WorkErrors.Of(WorkErrors.Stale, "The request changed meanwhile.");
        }

        return row;
    }

    private async Task<(RequestRow? Row, WorkActor? Actor, DomainError? Failure)> LoadAsync(Guid? id, CancellationToken cancellationToken)
    {
        var actor = await catalogue.ActorAsync(cancellationToken).ConfigureAwait(false);
        if (id is null || id == Guid.Empty)
        {
            return (null, actor, NotFound());
        }

        var legalEntity = LegalEntity;
        var row = await db.Requests.SingleOrDefaultAsync(r => r.RequestId == id && r.LegalEntityId == legalEntity, cancellationToken).ConfigureAwait(false);
        // A request the actor neither wrote nor may see through its queue does not exist for them.
        return row is null || !(row.CreatedBy == actor.Actor.Id || actor.CanSee(row.QueueCode)) ? (null, actor, NotFound()) : (row, actor, null);
    }

    private static DomainError NotFound() => DomainError.Of(ModuleCode.WRK, PlatformErrors.NotFound, "The request does not exist.");

    private static DomainError InvalidState(string detail) => DomainError.Of(ModuleCode.WRK, PlatformErrors.InvalidStateTransition, detail);

    private static void Touch(RequestRow row, Instant now)
    {
        row.UpdatedAt = now;
        row.RecordVersion++;
    }

    private static RequestMessageRow Message(RequestRow row, string kind, string body, string author, Instant at) =>
        new() { MessageId = Guid.CreateVersion7(), RequestId = row.RequestId, Kind = kind, Body = body, Author = author, At = at };

    private static ObjectRef ObjectOf(RequestRow row) => new(Enum.Parse<ModuleCode>(row.ObjectModule), row.ObjectType, row.ObjectId);

    private static Result<string?> Reason(string? text)
    {
        var reason = text?.Trim();
        return reason is { Length: > MaxBodyLength } || (reason?.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')) ?? false)
            ? WorkErrors.Invalid($"text is at most {MaxBodyLength} characters without control characters.")
            : Result.Success<string?>(string.IsNullOrEmpty(reason) ? null : reason);
    }

    private static string? Clean(string? body)
    {
        var text = body?.Trim();
        return text is { Length: > 0 and <= MaxBodyLength } && !text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')) ? text : null;
    }

    private static OutgoingEvent Out<T>(EventContract descriptor, RequestRow row, T payload)
        where T : class =>
        new(EventDescriptor.From(descriptor), "Request", row.RequestId.ToString("D"), payload, BusinessKeys.Empty.With("requestId", row.RequestId.ToString("D")));
}
