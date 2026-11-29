using System.Globalization;
using System.Text.Json.Nodes;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts.Api;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Persistence;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using NpgsqlTypes;

namespace CoreIns.Platform.Numbering;

/// <summary>Permission names of the numbering operations (BO-PLT-09); granted in <c>permissions/plt.json</c>.</summary>
internal static class NumberOperationPermissions
{
    public const string Next = "plt.Number.next";
    public const string Reserve = "plt.Number.reserve";
    public const string Void = "plt.Number.void";
}

/// <summary>Error names of the numbering operations.</summary>
internal static class NumberOperationErrors
{
    public const string Format = "NUMBER-FORMAT";
    public const string InUse = "NUMBER-IN-USE";
    public const string NotIssued = "NUMBER-NOT-ISSUED";
    public const string VoidNotAllowed = "NUMBER-VOID-NOT-ALLOWED";
    public const string AlreadyVoided = "NUMBER-ALREADY-VOIDED";
}

/// <summary>Reads a business number back into its series and sequence (the inverse of the core format: prefix + [year] + zero-padded sequence).</summary>
internal static class NumberParser
{
    /// <summary>
    /// True when <paramref name="number"/> is exactly what the format produces for the series and sequence it names. A pack format
    /// that differs from the core one still passes when the round trip matches; otherwise the number is refused (fail closed).
    /// </summary>
    public static bool TryParse(
        NumberingService numbering, string identifierType, NumberingSchemeOptions scheme, string number, out string series, out long sequence)
    {
        series = string.Empty;
        sequence = 0;
        if (string.IsNullOrEmpty(number) || !number.StartsWith(scheme.Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var rest = number[scheme.Prefix.Length..];
        if (scheme.Reset == ResetRule.Yearly)
        {
            if (rest.Length != 4 + scheme.Width || !rest[..4].All(char.IsAsciiDigit))
            {
                return false;
            }

            series = rest[..4];
            rest = rest[4..];
        }
        else
        {
            if (rest.Length != scheme.Width)
            {
                return false;
            }

            series = CoreNumberFormat.DefaultSeries;
        }

        if (!rest.All(char.IsAsciiDigit) || !long.TryParse(rest, NumberStyles.None, CultureInfo.InvariantCulture, out sequence)
            || sequence < 1 || sequence > NumberingService.MaxSequence(scheme))
        {
            return false;
        }

        return string.Equals(numbering.FormatOf(identifierType, scheme, series, sequence), number, StringComparison.Ordinal);
    }
}

internal static class NumberViews
{
    public static string Sequence(long sequence) => sequence.ToString(CultureInfo.InvariantCulture);

    public static string Text(Instant instant) => instant.ToString();

    public static BusinessDate? ParseDate(string? text) =>
        text is not null && DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? new BusinessDate(date) : null;

    public static bool ValidDate(string? text) => text is null || ParseDate(text) is not null;
}

// ---- plt.Number.next ----

internal sealed record NextNumber(NumberNextRequest Request, string? ValidAt) : ICommand<NumberNextResponse>;

internal sealed class NextNumberValidator : AbstractValidator<NextNumber>
{
    public NextNumberValidator()
    {
        RuleFor(c => c.Request).NotNull();
        RuleFor(c => c.Request.IdentifierType).NotEmpty().MaximumLength(64).When(c => c.Request is not null);
        RuleFor(c => c.ValidAt).Must(NumberViews.ValidDate).WithMessage("validAt must be a date (yyyy-MM-dd).");
    }
}

/// <summary>The REST entry of <see cref="INumberingService"/>: the number is allocated in the command's transaction (gapless series roll back with it).</summary>
internal sealed class NextNumberHandler(INumberingService numbering) : ICommandHandler<NextNumber, NumberNextResponse>
{
    public async Task<Result<NumberNextResponse>> HandleAsync(NextNumber command, CancellationToken cancellationToken)
    {
        var issued = await numbering.NextAsync(new NumberRequest(command.Request.IdentifierType.Trim(), NumberViews.ParseDate(command.ValidAt)), cancellationToken)
            .ConfigureAwait(false);
        return new NumberNextResponse { Number = ToView(issued) };
    }

    public static NumberIssued ToView(IssuedNumber issued) => new()
    {
        Value = issued.Value,
        IdentifierType = issued.IdentifierType,
        SeriesId = issued.SeriesId,
        Sequence = NumberViews.Sequence(issued.Sequence),
    };
}

internal sealed class NextNumberAuditor : ICommandAuditor<NextNumber, NumberNextResponse>
{
    public CommandAuditFacts Describe(NextNumber command, Result<NumberNextResponse>? result) => result is { IsSuccess: true } ok
        ? new CommandAuditFacts
        {
            ObjectRef = new ObjectRef(ModuleCode.PLT, "NumberSeries", $"{ok.Value.Number.IdentifierType}/{ok.Value.Number.SeriesId}"),
            ObjectNumber = ok.Value.Number.Value,
        }
        : new CommandAuditFacts();
}

// ---- plt.Number.reserve ----

internal sealed record ReserveNumbers(NumberReserveRequest Request, string? ValidAt) : ICommand<NumberReserveResponse>
{
    public const int MaxRange = 10_000;
    public const int MaxLegacy = 5_000;
}

internal sealed class ReserveNumbersValidator : AbstractValidator<ReserveNumbers>
{
    public ReserveNumbersValidator()
    {
        RuleFor(c => c.Request).NotNull();
        RuleFor(c => c.Request.IdentifierType).NotEmpty().MaximumLength(64).When(c => c.Request is not null);
        RuleFor(c => c.ValidAt).Must(NumberViews.ValidDate).WithMessage("validAt must be a date (yyyy-MM-dd).");
        RuleFor(c => c.Request).Must(r => (r.Count is not null) ^ (r.LegacyNumbers is not null))
            .WithMessage("Give exactly one of count and legacyNumbers.").When(c => c.Request is not null);
        RuleFor(c => c.Request.Count).InclusiveBetween(1, ReserveNumbers.MaxRange).When(c => c.Request?.Count is not null);
        RuleFor(c => c.Request.LegacyNumbers).Must(n => n!.Count is >= 1 and <= ReserveNumbers.MaxLegacy)
            .WithMessage($"Give between 1 and {ReserveNumbers.MaxLegacy} legacy numbers.").When(c => c.Request?.LegacyNumbers is not null);
        RuleForEach(c => c.Request.LegacyNumbers).NotEmpty().MaximumLength(64).When(c => c.Request?.LegacyNumbers is not null);
    }
}

/// <summary>
/// Reserves a range of numbers or registers legacy numbers as used (REQ-PLT-215). Both move the series counter forward under the row lock
/// in the command's transaction, so the series never issues a reserved or legacy number; a dry run is rolled back by the pipeline.
/// </summary>
internal sealed class ReserveNumbersHandler(NumberingService numbering, DbSession session, RequestContext context, IClock clock)
    : ICommandHandler<ReserveNumbers, NumberReserveResponse>
{
    public async Task<Result<NumberReserveResponse>> HandleAsync(ReserveNumbers command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var type = request.IdentifierType.Trim();
        var validAt = NumberViews.ParseDate(command.ValidAt);
        var scheme = numbering.SchemeOf(type);
        var legalEntity = context.LegalEntity?.Value ?? throw new InvalidOperationException("The request context has no legal entity.");

        string series;
        long first;
        long last;
        int count;
        string kind;
        List<string>? legacy = null;
        if (request.Count is { } n)
        {
            (series, first, last) = await numbering.ReserveRangeAsync(type, validAt, n, cancellationToken).ConfigureAwait(false);
            count = n;
            kind = "Range";
        }
        else
        {
            legacy = [.. request.LegacyNumbers!.Select(x => x.Trim()).Distinct(StringComparer.Ordinal)];
            var parsed = new List<(string Series, long Sequence)>();
            foreach (var number in legacy)
            {
                if (!NumberParser.TryParse(numbering, type, scheme, number, out var s, out var seq))
                {
                    return DomainError.Of(ModuleCode.PLT, NumberOperationErrors.Format, $"'{number}' does not follow the format of series {type}.");
                }

                parsed.Add((s, seq));
            }

            if (parsed.Select(p => p.Series).Distinct(StringComparer.Ordinal).Count() != 1)
            {
                return DomainError.Of(ModuleCode.PLT, NumberOperationErrors.Format, "Legacy numbers must belong to one series (one year of a yearly series) per call.");
            }

            series = parsed[0].Series;
            first = parsed.Min(p => p.Sequence);
            last = parsed.Max(p => p.Sequence);
            count = legacy.Count;
            kind = "Legacy";
            var previous = await numbering.AdvanceCounterAsync(type, series, last + 1, cancellationToken).ConfigureAwait(false);
            if (first < previous)
            {
                // TODO(hardening): a legacy number behind the counter may be genuinely free (skipped by a gap-allowed block); refusing is the safe answer.
                return DomainError.Of(
                    ModuleCode.PLT, NumberOperationErrors.InUse,
                    $"Legacy number {numbering.FormatOf(type, scheme, series, first)} lies behind the counter of series {type}/{series}; it may already be issued.");
            }
        }

        var reservationId = Guid.CreateVersion7();
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (var insert = new NpgsqlCommand(
            """
            INSERT INTO plt.number_reservation (reservation_id, legal_entity, identifier_type, series_id, kind, first_sequence, last_sequence, number_count, legacy_numbers, reserved_by, reserved_at)
            VALUES (@id, @le, @type, @series, @kind, @first, @last, @count, @legacy, @by, @at)
            """, connection, session.Transaction))
        {
            insert.Parameters.Add(new NpgsqlParameter<Guid>("id", reservationId));
            insert.Parameters.Add(new NpgsqlParameter<string>("le", legalEntity));
            insert.Parameters.Add(new NpgsqlParameter<string>("type", type));
            insert.Parameters.Add(new NpgsqlParameter<string>("series", series));
            insert.Parameters.Add(new NpgsqlParameter<string>("kind", kind));
            insert.Parameters.Add(new NpgsqlParameter<long>("first", first));
            insert.Parameters.Add(new NpgsqlParameter<long>("last", last));
            insert.Parameters.Add(new NpgsqlParameter<int>("count", count));
            insert.Parameters.Add(new NpgsqlParameter("legacy", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = legacy is null ? DBNull.Value : legacy.ToArray() });
            insert.Parameters.Add(new NpgsqlParameter<string>("by", context.Actor.Id));
            insert.Parameters.Add(new NpgsqlParameter("at", NpgsqlDbType.TimestampTz) { Value = clock.Now.ToUtcDateTime() });
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        return new NumberReserveResponse
        {
            DryRun = context.DryRun,
            Reservation = new NumberReservation
            {
                ReservationId = reservationId,
                IdentifierType = type,
                SeriesId = series,
                Kind = kind == "Range" ? NumberReservation.KindValue.Range : NumberReservation.KindValue.Legacy,
                Count = count,
                FirstSequence = NumberViews.Sequence(first),
                LastSequence = NumberViews.Sequence(last),
                FirstNumber = numbering.FormatOf(type, scheme, series, first),
                LastNumber = numbering.FormatOf(type, scheme, series, last),
            },
        };
    }
}

internal sealed class ReserveNumbersAuditor : ICommandAuditor<ReserveNumbers, NumberReserveResponse>
{
    public CommandAuditFacts Describe(ReserveNumbers command, Result<NumberReserveResponse>? result) => result is { IsSuccess: true } ok
        ? new CommandAuditFacts
        {
            ObjectRef = new ObjectRef(ModuleCode.PLT, "NumberReservation", ok.Value.Reservation.ReservationId.ToString("D")),
            Changes =
            [
                new Audit.AuditChange("reservation.series", null, JsonValue.Create($"{ok.Value.Reservation.IdentifierType}/{ok.Value.Reservation.SeriesId}")),
                new Audit.AuditChange("reservation.range", null, JsonValue.Create($"{ok.Value.Reservation.FirstNumber}..{ok.Value.Reservation.LastNumber}")),
                new Audit.AuditChange("reservation.kind", null, JsonValue.Create(ok.Value.Reservation.Kind.ToString())),
            ],
        }
        : new CommandAuditFacts();
}

// ---- plt.Number.void ----

internal sealed record VoidNumber(NumberVoidRequest Request) : ICommand<NumberVoidResponse>;

internal sealed class VoidNumberValidator : AbstractValidator<VoidNumber>
{
    public VoidNumberValidator()
    {
        RuleFor(c => c.Request).NotNull();
        RuleFor(c => c.Request.IdentifierType).NotEmpty().MaximumLength(64).When(c => c.Request is not null);
        RuleFor(c => c.Request.Number).NotEmpty().MaximumLength(64).When(c => c.Request is not null);
        RuleFor(c => c.Request.Reason).NotEmpty().MaximumLength(512).When(c => c.Request is not null);
        RuleFor(c => c.Request.Reason).Must(r => !string.IsNullOrWhiteSpace(r)).WithMessage("A reason is required.").When(c => c.Request is not null);
    }
}

/// <summary>Voids an issued number of a gapless series: the number stays in the sequence (no gap) and is recorded as void.</summary>
internal sealed class VoidNumberHandler(NumberingService numbering, DbSession session, RequestContext context, IClock clock) : ICommandHandler<VoidNumber, NumberVoidResponse>
{
    public async Task<Result<NumberVoidResponse>> HandleAsync(VoidNumber command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var type = request.IdentifierType.Trim();
        var number = request.Number.Trim();
        var scheme = numbering.SchemeOf(type);
        var legalEntity = context.LegalEntity?.Value ?? throw new InvalidOperationException("The request context has no legal entity.");

        if (scheme.GapPolicy != GapPolicy.Gapless)
        {
            // TODO(hardening): a gap-allowed series hands numbers out of in-memory blocks; voiding one needs the block cache to skip it.
            return DomainError.Of(ModuleCode.PLT, NumberOperationErrors.VoidNotAllowed, $"Series {type} allows gaps; only gapless series can void a number.");
        }

        if (!NumberParser.TryParse(numbering, type, scheme, number, out var series, out var sequence))
        {
            return DomainError.Of(ModuleCode.PLT, NumberOperationErrors.Format, $"'{number}' does not follow the format of series {type}.");
        }

        var counter = await numbering.CounterAsync(type, series, cancellationToken).ConfigureAwait(false);
        if (counter is not { } next || sequence >= next)
        {
            return DomainError.Of(ModuleCode.PLT, NumberOperationErrors.NotIssued, $"'{number}' has not been issued by series {type}/{series}.");
        }

        var now = clock.Now;
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var insert = new NpgsqlCommand(
            """
            INSERT INTO plt.number_void (legal_entity, identifier_type, series_id, sequence, number_value, reason, voided_by, voided_at)
            VALUES (@le, @type, @series, @seq, @number, @reason, @by, @at)
            ON CONFLICT (legal_entity, identifier_type, series_id, sequence) DO NOTHING
            """, connection, session.Transaction);
        insert.Parameters.Add(new NpgsqlParameter<string>("le", legalEntity));
        insert.Parameters.Add(new NpgsqlParameter<string>("type", type));
        insert.Parameters.Add(new NpgsqlParameter<string>("series", series));
        insert.Parameters.Add(new NpgsqlParameter<long>("seq", sequence));
        insert.Parameters.Add(new NpgsqlParameter<string>("number", number));
        insert.Parameters.Add(new NpgsqlParameter<string>("reason", request.Reason.Trim()));
        insert.Parameters.Add(new NpgsqlParameter<string>("by", context.Actor.Id));
        insert.Parameters.Add(new NpgsqlParameter("at", NpgsqlDbType.TimestampTz) { Value = now.ToUtcDateTime() });
        if (await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 0)
        {
            return DomainError.Of(ModuleCode.PLT, NumberOperationErrors.AlreadyVoided, $"'{number}' is already void.");
        }

        return new NumberVoidResponse
        {
            Number = new NumberIssued { Value = number, IdentifierType = type, SeriesId = series, Sequence = NumberViews.Sequence(sequence) },
            VoidedAt = NumberViews.Text(now),
        };
    }
}

internal sealed class VoidNumberAuditor : ICommandAuditor<VoidNumber, NumberVoidResponse>
{
    public CommandAuditFacts Describe(VoidNumber command, Result<NumberVoidResponse>? result) => result is { IsSuccess: true } ok
        ? new CommandAuditFacts
        {
            ObjectRef = new ObjectRef(ModuleCode.PLT, "NumberSeries", $"{ok.Value.Number.IdentifierType}/{ok.Value.Number.SeriesId}"),
            ObjectNumber = ok.Value.Number.Value,
            Changes = [new Audit.AuditChange("number.void", JsonValue.Create(false), JsonValue.Create(true))],
        }
        : new CommandAuditFacts();
}

/// <summary>REST facade of the numbering service (BO-PLT-09): <c>plt.Number.next</c>, <c>reserve</c> and <c>void</c>. Administrators (reserve also the migration manager).</summary>
[ApiController]
[Route("api/plt/v1")]
internal sealed class NumberController : ControllerBase
{
    /// <summary>plt.Number.next.</summary>
    [HttpPost("numbers/next")]
    [Authorize(Policy = NumberOperationPermissions.Next)]
    public async Task<IResult> NextAsync(
        [FromBody] NumberNextRequest body, [FromQuery] string? validAt, [FromServices] ICommandHandler<NextNumber, NumberNextResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new NextNumber(body, validAt), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>plt.Number.reserve (<c>?dryRun=true</c> supported).</summary>
    [HttpPost("numbers/reserve")]
    [Authorize(Policy = NumberOperationPermissions.Reserve)]
    public async Task<IResult> ReserveAsync(
        [FromBody] NumberReserveRequest body, [FromQuery] string? validAt, [FromServices] ICommandHandler<ReserveNumbers, NumberReserveResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new ReserveNumbers(body, validAt), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);

    /// <summary>plt.Number.void.</summary>
    [HttpPost("numbers/void")]
    [Authorize(Policy = NumberOperationPermissions.Void)]
    public async Task<IResult> VoidAsync(
        [FromBody] NumberVoidRequest body, [FromServices] ICommandHandler<VoidNumber, NumberVoidResponse> handler, CancellationToken cancellationToken) =>
        (await handler.HandleAsync(new VoidNumber(body), cancellationToken).ConfigureAwait(false)).ToHttpResult(HttpContext);
}
