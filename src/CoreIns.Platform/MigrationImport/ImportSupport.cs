using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Json;
using CoreIns.SharedKernel.Results;

namespace CoreIns.Platform.MigrationImport;

/// <summary>The per-record outcomes of an import (REQ-MIG-001): Loaded, Rejected, Skipped-duplicate, and PendingApproval while a second approver has not decided.</summary>
internal static class ImportOutcomes
{
    public const string Loaded = "Loaded";
    public const string Rejected = "Rejected";
    public const string SkippedDuplicate = "Skipped-duplicate";
    public const string PendingApproval = "PendingApproval";
}

/// <summary>Error names of the imports (PLT-ERR-*).</summary>
internal static class ImportErrors
{
    public const string Credential = "IMPORT-CREDENTIAL";
    public const string GrantAboveOwn = "GRANT-ABOVE-OWN";
    public const string Record = "IMPORT-RECORD";

    public static string Code(string name) => $"PLT-ERR-{name}";
}

/// <summary>The outcome of one record. <see cref="CoreId"/> is the core object once the record is (or was) loaded or staged.</summary>
internal sealed record RecordOutcome(string LegacyKey, string Outcome, Guid? CoreId = null, string? ErrorCode = null, string? Message = null, Guid? ApprovalRequestId = null)
{
    public static RecordOutcome Rejected(string key, string errorName, string message) => new(key, ImportOutcomes.Rejected, null, ImportErrors.Code(errorName), message);
}

/// <summary>The common shape of the four import commands.</summary>
internal interface IImportCommand
{
    Guid? BatchId { get; }

    int RecordCount { get; }
}

/// <summary>What every import command audits: the batch and how many records it carried. Origin comes from the request context.</summary>
internal sealed class ImportAuditor<TCommand, TResult> : ICommandAuditor<TCommand, TResult>
    where TCommand : IImportCommand
{
    public CommandAuditFacts Describe(TCommand command, Result<TResult>? result) => new()
    {
        BusinessKeys = command.BatchId is { } batch ? BusinessKeys.Empty.With("batchId", batch.ToString("D")) : BusinessKeys.Empty,
        Changes = [new AuditChange("importRecords", null, System.Text.Json.Nodes.JsonValue.Create(command.RecordCount))],
    };
}

/// <summary>Parsing and response helpers shared by the four import handlers.</summary>
internal static class ImportSupport
{
    /// <summary>Largest batch one call takes; bigger loads are split by the migration runner.</summary>
    public const int MaxRecords = 1000;

    public const int MaxKeyLength = 128;

    public static DomainError Invalid(string message) => DomainError.Of(ModuleCode.PLT, PlatformErrors.Validation, message);

    public static string LegalEntityOf(RequestContext context) =>
        context.LegalEntity?.Value ?? throw new InvalidOperationException("The request context has no legal entity.");

    /// <summary>The records of a batch request, or the problem that makes the whole request unusable.</summary>
    public static Result<IReadOnlyList<JsonElement>> Records(Guid? batchId, JsonElement? records)
    {
        if (batchId is not { } id || id == Guid.Empty)
        {
            return Invalid("batchId is required.");
        }

        if (records is not { ValueKind: JsonValueKind.Array } array || array.GetArrayLength() == 0)
        {
            return Invalid("records must be a non-empty array.");
        }

        return array.GetArrayLength() > MaxRecords ? Invalid($"A batch holds at most {MaxRecords} records.") : array.EnumerateArray().ToList();
    }

    public static string? Text(JsonElement record, string name) =>
        record.ValueKind == JsonValueKind.Object && record.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim() : null;

    public static bool TryGuid(JsonElement record, string name, out Guid value)
    {
        value = Guid.Empty;
        return Text(record, name) is { } text && Guid.TryParse(text, out value) && value != Guid.Empty;
    }

    /// <summary>The legacy key of a record, or null when it has none (or an unusable one).</summary>
    public static string? Key(JsonElement record)
    {
        var key = Text(record, "legacyKey");
        return key is { Length: >= 1 and <= MaxKeyLength } && !key.Any(char.IsControl) ? key : null;
    }

    public static bool TryInstant(JsonElement record, string name, out Instant? instant)
    {
        instant = null;
        if (!record.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (value.ValueKind == JsonValueKind.String && Instant.TryParse(value.GetString(), out var parsed))
        {
            instant = parsed;
            return true;
        }

        return false;
    }

    /// <summary>Runs <paramref name="each"/> over every record; a record without a usable key, or one that throws a domain error, is Rejected and the batch goes on.</summary>
    public static async Task<List<RecordOutcome>> RunAsync(IReadOnlyList<JsonElement> records, Func<string, JsonElement, Task<RecordOutcome>> each)
    {
        var outcomes = new List<RecordOutcome>(records.Count);
        for (var index = 0; index < records.Count; index++)
        {
            var key = Key(records[index]);
            if (key is null)
            {
                outcomes.Add(RecordOutcome.Rejected($"#{(index + 1).ToString(CultureInfo.InvariantCulture)}", ImportErrors.Record, "A record needs a legacyKey of 1 to 128 characters."));
                continue;
            }

            try
            {
                outcomes.Add(await each(key, records[index]).ConfigureAwait(false));
            }
            catch (DomainException ex)
            {
                outcomes.Add(RecordOutcome.Rejected(key, ex.Error.Code.Name, ex.Error.Detail ?? ex.Error.Code.Value));
            }
        }

        return outcomes;
    }

    public static JsonElement OutcomesJson(IReadOnlyList<RecordOutcome> outcomes) => JsonSerializer.SerializeToElement(outcomes, SharedKernelJson.Options);

    /// <summary>The legacy cross-reference entries a response carries: every record that has a core object.</summary>
    public static JsonElement XrefJson(string kind, IReadOnlyList<RecordOutcome> outcomes) => JsonSerializer.SerializeToElement(
        outcomes.Where(o => o.CoreId is not null).Select(o => new { kind, legacyKey = o.LegacyKey, coreId = o.CoreId, status = o.Outcome }), SharedKernelJson.Options);

    private static readonly Regex CredentialName = new(
        "pass|pwd|secret|hash|authenticator|totp|otp|passkey|credential|token|mfa|pin$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));

    /// <summary>The name of the first credential-like field of a user record (never migrated, section 14.y), or null.</summary>
    public static string? CredentialField(JsonElement record) =>
        record.EnumerateObject().Select(p => p.Name).FirstOrDefault(name => CredentialName.IsMatch(name));
}
