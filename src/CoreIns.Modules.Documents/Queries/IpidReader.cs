using System.Text.Json;
using CoreIns.Modules.Documents.Persistence;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Documents.Queries;

/// <summary>Finds the archived IPID of a product version, offering, language and template version (BO-DOC-08). IPIDs are archive entries tagged with <c>kind = IPID</c> metadata.</summary>
internal sealed class IpidReader(DocumentsDbContext db)
{
    /// <summary>The jsonb metadata that tags an IPID archive entry.</summary>
    internal static string MetadataFor(string product, string productVersion, string offering, string language, int templateVersion) =>
        JsonSerializer.Serialize(new { kind = "IPID", product, productVersion, offering, language, templateVersion });

    /// <summary>The archive id of the stored IPID, or null.</summary>
    public async Task<Guid?> FindAsync(LegalEntityId legalEntity, string product, string productVersion, string offering, string language, int templateVersion, CancellationToken cancellationToken)
    {
        var tag = MetadataFor(product, productVersion, offering, language, templateVersion);
        return await db.Archives.AsNoTracking()
            .Where(a => a.LegalEntityId == legalEntity && EF.Functions.JsonContains(a.Metadata, tag))
            .OrderBy(a => a.CreatedAt).Select(a => (Guid?)a.ArchiveId)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
    }
}
