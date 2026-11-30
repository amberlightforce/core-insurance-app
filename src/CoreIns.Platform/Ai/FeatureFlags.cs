using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CoreIns.Platform.Approvals;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts.Api;
using CoreIns.Platform.Contracts.Events;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Events;
using CoreIns.Platform.Persistence;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using FluentValidation;
using Microsoft.Extensions.Hosting;
using Npgsql;
using NpgsqlTypes;

namespace CoreIns.Platform.Ai;

/// <summary>Names and scopes of the feature flag table (<c>plt.feature_flag</c>).</summary>
internal static class FeatureFlagScopes
{
    /// <summary>The wildcard stored for "every legal entity" or "every role".</summary>
    public const string Any = "*";

    public const string NotFlaggable = "CONTROL-NOT-FLAGGABLE";

    public static readonly Regex KeyPattern = new("^[A-Za-z][A-Za-z0-9._-]{0,127}$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
}

/// <summary>
/// Reads the flag table: the most specific row wins (legal entity and role, then legal entity, then role, then global).
/// Returns null when no row applies; a read failure is thrown to the caller, which fails closed.
/// </summary>
internal sealed class FeatureFlagStore(NpgsqlDataSource dataSource)
{
    public async Task<bool?> ResolveAsync(string flag, string? legalEntity, string? role, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            "SELECT value FROM plt.feature_flag WHERE flag_key = @f AND legal_entity IN (@le, '*') AND role IN (@r, '*') "
            + "ORDER BY (legal_entity <> '*') DESC, (role <> '*') DESC LIMIT 1", connection);
        command.Parameters.AddWithValue("f", flag);
        command.Parameters.Add(new NpgsqlParameter("le", NpgsqlDbType.Text) { Value = (object?)legalEntity ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("r", NpgsqlDbType.Text) { Value = (object?)role ?? DBNull.Value });
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as bool?;
    }
}

/// <summary>plt.FeatureFlag.set: upserts a flag value for a legal entity and/or role; an unchanged value writes and publishes nothing.</summary>
internal sealed record SetFeatureFlag(FeatureFlagSetRequest Request) : ICommand<FeatureFlagSetResponse>;

internal sealed class SetFeatureFlagValidator : AbstractValidator<SetFeatureFlag>
{
    public SetFeatureFlagValidator()
    {
        RuleFor(c => c.Request.Flag).Must(f => FeatureFlagScopes.KeyPattern.IsMatch(f ?? string.Empty)).WithMessage("flag must start with a letter and use letters, digits, '.', '_' or '-'.");
        RuleFor(c => c.Request.LegalEntity).Must(l => l is null || LegalEntityCode.TryParse(l, out _)).WithMessage("legalEntity must be a legal entity code (for example GR-TEST).");
        RuleFor(c => c.Request.Role).Must(r => r is null || FeatureFlagScopes.KeyPattern.IsMatch(r)).WithMessage("role must be a role name.");
    }
}

internal sealed class SetFeatureFlagHandler(DbSession session, RequestContext context, IClock clock, IEventPublisher events, IHostEnvironment environment)
    : ICommandHandler<SetFeatureFlag, FeatureFlagSetResponse>
{
    public async Task<Result<FeatureFlagSetResponse>> HandleAsync(SetFeatureFlag command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (AiScopes.IsFeature(request.Flag))
        {
            return DomainError.Of(ModuleCode.PLT, FeatureFlagScopes.NotFlaggable, "AI features are switched with plt.AiToggle.set, not with a feature flag.");
        }

        var transaction = session.Transaction ?? throw new InvalidOperationException("Setting a feature flag writes inside a transaction.");
        var legalEntity = request.LegalEntity ?? FeatureFlagScopes.Any;
        var role = request.Role ?? FeatureFlagScopes.Any;
        var actor = context.Actor;
        var now = clock.Now.ToUtcDateTime();

        bool? current = null;
        long version = 0;
        await using (var read = new NpgsqlCommand(
            "SELECT value, version FROM plt.feature_flag WHERE flag_key = @f AND legal_entity = @le AND role = @r FOR UPDATE", session.Connection, transaction))
        {
            read.Parameters.AddWithValue("f", request.Flag);
            read.Parameters.AddWithValue("le", legalEntity);
            read.Parameters.AddWithValue("r", role);
            await using var reader = await read.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                current = reader.GetBoolean(0);
                version = reader.GetInt64(1);
            }
        }

        var changed = current != request.Value;
        if (changed)
        {
            version++;
            await using var upsert = new NpgsqlCommand(
                "INSERT INTO plt.feature_flag (flag_key, legal_entity, role, value, version, reason, updated_by_kind, updated_by_id, updated_at) "
                + "VALUES (@f, @le, @r, @v, @ver, @reason, @k, @a, @now) "
                + "ON CONFLICT (flag_key, legal_entity, role) DO UPDATE SET value = @v, version = @ver, reason = @reason, updated_by_kind = @k, updated_by_id = @a, updated_at = @now",
                session.Connection, transaction);
            upsert.Parameters.AddWithValue("f", request.Flag);
            upsert.Parameters.AddWithValue("le", legalEntity);
            upsert.Parameters.AddWithValue("r", role);
            upsert.Parameters.AddWithValue("v", request.Value);
            upsert.Parameters.AddWithValue("ver", version);
            upsert.Parameters.Add(new NpgsqlParameter("reason", NpgsqlDbType.Text) { Value = (object?)request.Reason ?? DBNull.Value });
            upsert.Parameters.AddWithValue("k", actor.KindCode);
            upsert.Parameters.AddWithValue("a", actor.Id);
            upsert.Parameters.AddWithValue("now", now);
            await upsert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            events.Publish(new OutgoingEvent(
                EventDescriptor.From(FeatureFlagChangedV1.Descriptor), "FeatureFlag", request.Flag,
                new FeatureFlagChangedV1
                {
                    FlagKey = request.Flag,
                    Environment = environment.EnvironmentName.ToLowerInvariant(),
                    OldState = State(current),
                    NewState = State(request.Value),
                    Actor = ApprovalStore.ToActor(actor),
                },
                BusinessKeys.Empty.With("flagKey", request.Flag)));
        }

        return new FeatureFlagSetResponse
        {
            Flag = request.Flag,
            LegalEntity = request.LegalEntity,
            Role = request.Role,
            Value = request.Value,
            Version = checked((int)version),
            Changed = changed,
        };
    }

    private static string State(bool? value) => value is null ? "UNSET" : value.Value ? "ON" : "OFF";
}

internal sealed class SetFeatureFlagAuditor : ICommandAuditor<SetFeatureFlag, FeatureFlagSetResponse>
{
    public CommandAuditFacts Describe(SetFeatureFlag command, Result<FeatureFlagSetResponse>? result)
    {
        var request = command.Request;
        return new CommandAuditFacts
        {
            ObjectRef = new ObjectRef(ModuleCode.PLT, "FeatureFlag", request.Flag),
            Changes = result is { IsSuccess: true } ? [new AuditChange(Scope(request), null, JsonValue.Create(request.Value))] : [],
            BusinessKeys = BusinessKeys.Empty.With("flagKey", request.Flag),
        };
    }

    private static string Scope(FeatureFlagSetRequest request) =>
        $"value[legalEntity={request.LegalEntity ?? FeatureFlagScopes.Any},role={request.Role ?? FeatureFlagScopes.Any}]";
}
