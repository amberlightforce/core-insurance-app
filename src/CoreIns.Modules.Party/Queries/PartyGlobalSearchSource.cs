using CoreIns.Platform.Search;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;

namespace CoreIns.Modules.Party.Queries;

/// <summary>
/// Global search over parties (BO-WRK-14): the party number exactly, or the name in any script through the ranked name search. Identifiers
/// are never searched (so an identifier typed in the box finds nothing) and the hit shows the display name and party number only: no
/// masked identifier, birth date or address (P2).
/// </summary>
internal sealed class PartyGlobalSearchSource(PartySearch search) : IGlobalSearchSource
{
    public string Kind => "PARTY";

    public ModuleCode Owner => ModuleCode.PTY;

    public string ReadPermission => "pty.Party.search";

    public async Task<IReadOnlyList<GlobalSearchHit>> SearchAsync(string query, int limit, CancellationToken cancellationToken)
    {
        var numberLike = query.Any(char.IsAsciiDigit) && !query.Contains(' ', StringComparison.Ordinal);
        var criteria = numberLike
            ? new SearchCriteria(null, null, null, null, query, limit, 0)
            : new SearchCriteria(null, query, null, null, null, limit, 0);
        var result = await search.SearchAsync(criteria, cancellationToken).ConfigureAwait(false);
        return result.IsFailure
            ? []
            : [.. result.Value.Items.Take(limit).Select(i => new GlobalSearchHit(
                i.PartyId.Value.ToString(), i.DisplayName, i.PartyNumber.ToString(), i.Status, new ObjectRef(ModuleCode.PTY, "Party", i.PartyId.Value.ToString())))];
    }
}
