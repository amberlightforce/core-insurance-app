using System.Data;
using System.Text.Json;
using CoreIns.Modules.Product.Contracts.Api;
using CoreIns.Platform.Context;
using CoreIns.Platform.Persistence;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Dapper;

namespace CoreIns.Modules.Product.Queries;

/// <summary>
/// <c>pfc.ReferenceTable.get</c> and <c>pfc.LegacyXref.get</c> (REQ-PFC-063, -241). Every query is filtered by the caller's legal
/// entity, so another tenant's table or code is "unknown". A table is read by code and either an exact version label or the date
/// (the version whose effective window covers it; the latest start wins).
/// </summary>
internal sealed class ReferenceTableQueries(DbSession session, RequestContext context, ILegalEntityDirectory legalEntities)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public async Task<Result<ReferenceTableGetResponse>> GetTableAsync(string? code, string? version, BusinessDate validAt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return DomainError.Of(ModuleCode.PFC, "INVALID-REQUEST", "The table code is required.");
        }

        var legalEntity = LegalEntity();
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var args = new DynamicParameters(new { le = legalEntity.Value, code, version });
        args.Add("validAt", validAt.Value, DbType.Date);
        var row = await connection.QueryFirstOrDefaultAsync<TableRow>(new CommandDefinition(
            """
            SELECT table_code AS Code, version_label AS Version, content_hash AS Hash, effective_from AS EffectiveFrom,
                   effective_to AS EffectiveTo, rows_json::text AS RowsJson
              FROM pfc.reference_table
             WHERE legal_entity_id = @le AND table_code = @code
               AND (@version::text IS NOT NULL AND version_label = @version::text
                    OR @version::text IS NULL AND effective_from <= @validAt AND (effective_to IS NULL OR @validAt < effective_to))
             ORDER BY effective_from DESC, created_at DESC
             LIMIT 1
            """, args, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        if (row is null)
        {
            return DomainError.Of(ModuleCode.PFC, "UNKNOWN-REFERENCE-TABLE",
                version is null ? $"No version of reference table '{code}' is effective on {validAt}." : $"Reference table '{code}' has no version '{version}'.");
        }

        var rows = JsonSerializer.Deserialize<List<StoredRow>>(row.RowsJson, JsonOptions) ?? [];
        return new ReferenceTableGetResponse
        {
            Code = row.Code,
            Version = row.Version,
            Hash = Sha256Hash.Parse(row.Hash),
            EffectiveFrom = new BusinessDate(DateOnly.FromDateTime(row.EffectiveFrom)),
            EffectiveTo = row.EffectiveTo is { } to ? new BusinessDate(DateOnly.FromDateTime(to)) : null,
            Rows = [.. rows.Select(r => new ReferenceTableRow { Key = r.Key, Values = r.Values })],
        };
    }

    public async Task<Result<LegacyXrefGetResponse>> GetXrefAsync(string? scheme, string? code, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(scheme) || string.IsNullOrWhiteSpace(code))
        {
            return DomainError.Of(ModuleCode.PFC, "INVALID-REQUEST", "The legacy scheme and the legacy code are required.");
        }

        var legalEntity = LegalEntity();
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var row = await connection.QueryFirstOrDefaultAsync<XrefRow>(new CommandDefinition(
            "SELECT product_code AS ProductCode, coverage_code AS CoverageCode FROM pfc.legacy_xref WHERE legal_entity_id = @le AND legacy_scheme = @scheme AND legacy_code = @code",
            new { le = legalEntity.Value, scheme, code }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return row is null
            ? DomainError.Of(ModuleCode.PFC, "UNKNOWN-XREF", $"No core code is mapped to legacy code '{code}' of scheme '{scheme}'.")
            : new LegacyXrefGetResponse
            {
                LegacyScheme = scheme,
                LegacyCode = code,
                CoreCodes = new LegacyXrefGetResponse.CoreCodesDetail { ProductCode = row.ProductCode, CoverageCode = row.CoverageCode },
            };
    }

    private LegalEntityId LegalEntity() =>
        legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));

    private sealed class TableRow
    {
        public string Code { get; set; } = string.Empty;

        public string Version { get; set; } = string.Empty;

        public string Hash { get; set; } = string.Empty;

        public DateTime EffectiveFrom { get; set; }

        public DateTime? EffectiveTo { get; set; }

        public string RowsJson { get; set; } = "[]";
    }

    private sealed class StoredRow
    {
        public string Key { get; set; } = string.Empty;

        public Dictionary<string, string> Values { get; set; } = [];
    }

    private sealed class XrefRow
    {
        public string ProductCode { get; set; } = string.Empty;

        public string? CoverageCode { get; set; }
    }
}
