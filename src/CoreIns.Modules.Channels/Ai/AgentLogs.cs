using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CoreIns.Modules.Channels.Contracts.Api;
using CoreIns.Modules.Channels.Persistence;
using CoreIns.Platform.Context;
using CoreIns.Platform.Http;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Channels.Ai;

/// <summary>
/// The oversight log of AI agents (REQ-CHN-271, -279; BO-CHN-11): every state-changing tool call an agent raised is a ticket, so the tickets are the
/// log. Entries show the arguments by name only: their values may carry personal data and stay with the ticket (<c>chn.Ticket.get</c>).
/// Filters (JSON object): <c>tool</c>, <c>status</c> (PENDING, APPROVED, REJECTED), <c>requestedBy</c>, <c>from</c>, <c>to</c> (ISO instants, to exclusive).
/// </summary>
internal sealed class AgentLogReader(ChannelsDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, IClock clock)
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 200;
    public const int MaxExport = 5000;

    internal sealed record Filters(string? Tool, string? Status, string? RequestedBy, Instant? From, Instant? To);

    /// <summary>Parses the filter value (a JSON object, or a string holding one); null is "no filter"; a malformed filter is an error message.</summary>
    public static (Filters? Filters, string? Error) ParseFilters(JsonElement? raw)
    {
        if (raw is null or { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            return (new Filters(null, null, null, null, null), null);
        }

        var element = raw.Value;
        if (element.ValueKind == JsonValueKind.String)
        {
            var text = element.GetString();
            if (string.IsNullOrWhiteSpace(text))
            {
                return (new Filters(null, null, null, null, null), null);
            }

            try
            {
                using var doc = JsonDocument.Parse(text);
                element = doc.RootElement.Clone();
            }
            catch (JsonException)
            {
                return (null, "filters must be a JSON object.");
            }
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            return (null, "filters must be a JSON object.");
        }

        var values = element;
        string? Text(string name) => values.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var status = Text("status")?.ToUpperInvariant();
        if (status is not null && !TicketStatuses.All.Contains(status, StringComparer.Ordinal))
        {
            return (null, "status must be PENDING, APPROVED or REJECTED.");
        }

        Instant? from = null;
        Instant? to = null;
        if (Text("from") is { } f)
        {
            if (!Instant.TryParse(f, out var i))
            {
                return (null, "from is not an ISO instant.");
            }

            from = i;
        }

        if (Text("to") is { } t)
        {
            if (!Instant.TryParse(t, out var i))
            {
                return (null, "to is not an ISO instant.");
            }

            to = i;
        }

        return (new Filters(Text("tool"), status, Text("requestedBy"), from, to), null);
    }

    public async Task<AgentLogQueryPage> QueryAsync(Filters filters, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        var size = Math.Clamp(limit ?? DefaultLimit, 1, MaxLimit);
        var offset = int.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var o) ? o : 0;
        var rows = await Filtered(filters).OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.TicketId).Skip(offset).Take(size + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new AgentLogQueryPage
        {
            Items = [.. rows.Take(size).Select(ToItem)],
            NextCursor = rows.Count > size ? (offset + size).ToString(CultureInfo.InvariantCulture) : null,
            Limit = size,
        };
    }

    /// <summary>The matching entries (newest first, at most <see cref="MaxExport"/>) and an evidence pack that fixes them: count, time span and a SHA-256 over the entries.</summary>
    public async Task<AgentLogExportResponse> ExportAsync(Filters filters, CancellationToken cancellationToken)
    {
        var rows = await Filtered(filters).OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.TicketId).Take(MaxExport + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        var truncated = rows.Count > MaxExport;
        var items = rows.Take(MaxExport).Select(ToItem).ToList();
        var entries = JsonSerializer.SerializeToElement(items);
        var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(entries.GetRawText())));
        var pack = JsonSerializer.SerializeToElement(new
        {
            generatedAt = clock.Now.ToString(),
            generatedBy = context.Actor.ToString(),
            filters = new { filters.Tool, filters.Status, filters.RequestedBy, from = filters.From?.ToString(), to = filters.To?.ToString() },
            entryCount = items.Count,
            truncated,
            oldest = items.Count > 0 ? items[^1].CreatedAt : null,
            newest = items.Count > 0 ? items[0].CreatedAt : null,
            sha256 = digest,
        });
        return new AgentLogExportResponse { LogEntries = entries, EvidencePack = pack };
    }

    private IQueryable<TicketRow> Filtered(Filters f)
    {
        var entity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var query = db.Tickets.AsNoTracking().Where(t => t.LegalEntityId == entity);
        if (f.Tool is { Length: > 0 } tool)
        {
            query = query.Where(t => t.Tool == tool);
        }

        if (f.Status is { } status)
        {
            query = query.Where(t => t.Status == status);
        }

        if (f.RequestedBy is { Length: > 0 } by)
        {
            query = query.Where(t => t.RequestedBy == by);
        }

        if (f.From is { } from)
        {
            query = query.Where(t => t.CreatedAt >= from);
        }

        if (f.To is { } to)
        {
            query = query.Where(t => t.CreatedAt < to);
        }

        return query;
    }

    private static AgentLogQueryItem ToItem(TicketRow t) => new()
    {
        TicketId = t.TicketId,
        Tool = t.Tool,
        Status = t.Status switch
        {
            TicketStatuses.Approved => AgentLogQueryItem.StatusValue.Approved,
            TicketStatuses.Rejected => AgentLogQueryItem.StatusValue.Rejected,
            _ => AgentLogQueryItem.StatusValue.Pending,
        },
        RequestedBy = t.RequestedBy,
        InteractionId = t.InteractionId?.ToString("D"),
        ArgumentKeys = ArgumentKeys(t.Arguments),
        CreatedAt = t.CreatedAt.ToString(),
        DecidedAt = t.DecidedAt?.ToString(),
        DecidedBy = t.DecidedBy,
        ExecutedCommandRef = t.ExecutedCommandRef,
    };

    private static List<string> ArgumentKeys(string arguments)
    {
        try
        {
            using var doc = JsonDocument.Parse(arguments);
            return doc.RootElement.ValueKind == JsonValueKind.Object ? [.. doc.RootElement.EnumerateObject().Select(p => p.Name)] : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}

/// <summary><c>chn.AgentLog.query</c> and <c>chn.AgentLog.export</c> (REQ-CHN-271, -279): oversight of what AI agents asked to do.</summary>
[ApiController]
[Route("api/chn/v1/agent-logs")]
#pragma warning disable CA1822 // Controller actions are instance methods.
internal sealed class AgentLogsController : ControllerBase
{
    [HttpGet("query")]
    [Authorize(Policy = "chn.AgentLog.query")]
    public async Task<IResult> QueryAsync([FromQuery] string? filters, [FromQuery] string? cursor, [FromQuery] int? limit, [FromServices] AgentLogReader reader, CancellationToken cancellationToken)
    {
        var (parsed, error) = AgentLogReader.ParseFilters(filters is null ? null : JsonSerializer.SerializeToElement(filters));
        return parsed is null ? Invalid(error!) : Results.Ok(await reader.QueryAsync(parsed, cursor, limit, cancellationToken).ConfigureAwait(false));
    }

    [HttpPost("export")]
    [SkipIdempotency]
    [Authorize(Policy = "chn.AgentLog.export")]
    public async Task<IResult> ExportAsync([FromBody] AgentLogExportRequest request, [FromServices] AgentLogReader reader, CancellationToken cancellationToken)
    {
        var (parsed, error) = AgentLogReader.ParseFilters(request.Filters);
        return parsed is null ? Invalid(error!) : Results.Ok(await reader.ExportAsync(parsed, cancellationToken).ConfigureAwait(false));
    }

    private static IResult Invalid(string message) => Results.ValidationProblem(new Dictionary<string, string[]> { ["filters"] = [message] });
}

