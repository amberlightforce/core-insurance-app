using CoreIns.Platform.Search;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;

namespace CoreIns.Modules.Documents.Queries;

/// <summary>Global search over the document library (BO-WRK-14, on the BO-DOC-01 search): document number or request number prefix; hidden documents are left out.</summary>
internal sealed class DocumentGlobalSearchSource(DocumentReader reader) : IGlobalSearchSource
{
    public string Kind => "DOCUMENT";

    public ModuleCode Owner => ModuleCode.DOC;

    public string ReadPermission => "doc.Document.search";

    public async Task<IReadOnlyList<GlobalSearchHit>> SearchAsync(string query, int limit, CancellationToken cancellationToken)
    {
        var filter = new DocumentSearchFilter(null, null, null, null, null, null, null, null, null, query);
        var page = await reader.SearchAsync(filter, null, limit, cancellationToken).ConfigureAwait(false);
        return page is null
            ? []
            : [.. page.Value.Items.Take(limit).Select(d => new GlobalSearchHit(
                d.DocumentId.ToString(), d.DocumentNumber, d.DocumentType, d.Status, new ObjectRef(ModuleCode.DOC, "Document", d.DocumentId.ToString())))];
    }
}
