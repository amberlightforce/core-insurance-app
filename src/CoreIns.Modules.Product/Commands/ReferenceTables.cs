using System.Text.Json;
using CoreIns.Modules.Product.Contracts.Events;
using CoreIns.Modules.Product.Persistence;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Events;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Product.Commands;

/// <summary>One row of a reference table to publish: a lookup key and its column values.</summary>
public sealed record ReferenceTableRowInput(string Key, IReadOnlyDictionary<string, string> Values);

/// <summary>A legacy code to core code mapping to load (REQ-PFC-241).</summary>
public sealed record LegacyXrefInput(string LegacyScheme, string LegacyCode, string ProductCode, string? CoverageCode);

/// <summary>
/// Publishes one version of a reference table (REQ-PFC-063) for the caller's legal entity and emits
/// <c>ProductReferenceTablePublishedV1</c>. There is no REST route: tables are loaded as data (the seed, later the authoring path).
/// Versions are write-once: the same code and version label with the same content is a no-op, with other content a conflict.
/// </summary>
internal sealed record PublishReferenceTable(
    string Jurisdiction, string TableCode, string VersionLabel, BusinessDate EffectiveFrom, BusinessDate? EffectiveTo,
    IReadOnlyList<ReferenceTableRowInput> Rows) : ICommand<string>;

internal sealed class PublishReferenceTableHandler(
    ProductDbContext db, RequestContext context, IClock clock, ILegalEntityDirectory legalEntities, IEventPublisher events)
    : ICommandHandler<PublishReferenceTable, string>
{
    public const string Created = "CREATED";
    public const string Unchanged = "UNCHANGED";

    /// <summary>Canonical JSON of the rows (sorted by key, values sorted by column) and its SHA-256.</summary>
    internal static (string Json, Sha256Hash Hash) Canonical(IEnumerable<ReferenceTableRowInput> rows)
    {
        var sorted = rows.OrderBy(r => r.Key, StringComparer.Ordinal)
            .Select(r => new SortedDictionary<string, object>(StringComparer.Ordinal)
            {
                ["key"] = r.Key,
                ["values"] = new SortedDictionary<string, string>(r.Values.ToDictionary(v => v.Key, v => v.Value), StringComparer.Ordinal),
            });
        var json = JsonSerializer.Serialize(sorted);
        return (json, Sha256Hash.ComputeUtf8(json));
    }

    public async Task<Result<string>> HandleAsync(PublishReferenceTable command, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(command.TableCode) || string.IsNullOrWhiteSpace(command.VersionLabel) || command.Rows.Count == 0
            || command.Rows.Select(r => r.Key).Distinct(StringComparer.Ordinal).Count() != command.Rows.Count
            || (command.EffectiveTo is { } to && to <= command.EffectiveFrom))
        {
            return DomainError.Of(ModuleCode.PFC, "INVALID-REQUEST", "A reference table needs a code, a version, unique row keys and a valid effective window.");
        }

        var caller = context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity.");
        var legalEntity = legalEntities.Resolve(caller);
        var (json, hash) = Canonical(command.Rows);

        var existing = await db.ReferenceTables
            .FirstOrDefaultAsync(t => t.LegalEntityId == legalEntity && t.TableCode == command.TableCode && t.VersionLabel == command.VersionLabel, cancellationToken)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            return existing.ContentHash == hash.Value
                ? Unchanged
                : DomainError.Of(ModuleCode.PFC, "VERSION-EXISTS", $"Version {command.VersionLabel} of table {command.TableCode} already exists with other content.");
        }

        // TODO(hardening): reject overlapping effective windows of two versions of one table (resolve is deterministic: latest start wins).
        var row = new ReferenceTableVersionRow
        {
            ReferenceTableId = Guid.CreateVersion7(),
            LegalEntityId = legalEntity,
            Jurisdiction = command.Jurisdiction,
            TableCode = command.TableCode,
            VersionLabel = command.VersionLabel,
            EffectiveFrom = command.EffectiveFrom,
            EffectiveTo = command.EffectiveTo,
            ContentHash = hash.Value,
            RowsJson = json,
            CreatedAt = clock.Now,
            CreatedBy = context.Actor.ToString(),
        };
        db.ReferenceTables.Add(row);

        events.Publish(new OutgoingEvent(
            EventDescriptor.From(ProductReferenceTablePublishedV1.Descriptor),
            "ProductReferenceTable",
            row.ReferenceTableId.ToString(),
            new ProductReferenceTablePublishedV1
            {
                TableCode = row.TableCode,
                Version = row.VersionLabel,
                Hash = hash,
                EffectivePeriod = new DateRange(command.EffectiveFrom, command.EffectiveTo),
            },
            BusinessKeys.Empty.With("tableCode", row.TableCode)));

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Created;
    }
}

/// <summary>Loads legacy code cross-references for the caller's legal entity; an existing (scheme, code) is left as is (idempotent seed).</summary>
internal sealed record LoadLegacyXrefs(string Jurisdiction, IReadOnlyList<LegacyXrefInput> Items) : ICommand<int>;

internal sealed class LoadLegacyXrefsHandler(ProductDbContext db, RequestContext context, IClock clock, ILegalEntityDirectory legalEntities)
    : ICommandHandler<LoadLegacyXrefs, int>
{
    public async Task<Result<int>> HandleAsync(LoadLegacyXrefs command, CancellationToken cancellationToken)
    {
        if (command.Items.Any(i => string.IsNullOrWhiteSpace(i.LegacyScheme) || string.IsNullOrWhiteSpace(i.LegacyCode) || string.IsNullOrWhiteSpace(i.ProductCode)))
        {
            return DomainError.Of(ModuleCode.PFC, "INVALID-REQUEST", "Every cross-reference needs a legacy scheme, a legacy code and a product code.");
        }

        var caller = context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity.");
        var legalEntity = legalEntities.Resolve(caller);
        var known = (await db.LegacyXrefs.Where(x => x.LegalEntityId == legalEntity).Select(x => new { x.LegacyScheme, x.LegacyCode }).ToListAsync(cancellationToken).ConfigureAwait(false))
            .Select(x => (x.LegacyScheme, x.LegacyCode)).ToHashSet();
        var added = 0;
        foreach (var item in command.Items)
        {
            if (!known.Add((item.LegacyScheme, item.LegacyCode)))
            {
                continue;
            }

            db.LegacyXrefs.Add(new LegacyXrefRow
            {
                XrefId = Guid.CreateVersion7(),
                LegalEntityId = legalEntity,
                Jurisdiction = command.Jurisdiction,
                LegacyScheme = item.LegacyScheme,
                LegacyCode = item.LegacyCode,
                ProductCode = item.ProductCode,
                CoverageCode = item.CoverageCode,
                CreatedAt = clock.Now,
                CreatedBy = context.Actor.ToString(),
            });
            added++;
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return added;
    }
}
