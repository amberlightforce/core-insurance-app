using CoreIns.Platform.Context;
using CoreIns.Platform.Persistence;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;

namespace CoreIns.Platform.Identity;

/// <summary>A directory entry as other modules see it: identity, status and the roles in force. No credentials.</summary>
public sealed record DirectoryUser(Guid UserId, string EntraOid, string DisplayName, string Status, IReadOnlySet<string> Roles)
{
    /// <summary>True while the user may act (not suspended or disabled).</summary>
    public bool IsActive => Status == UserDirectoryStore.Active;
}

/// <summary>
/// In-process read of the platform user directory (BO-PLT-05) for other modules (the Work assignment rules). Scoped to the request's legal
/// entity. Users are identified by their Entra object id, the actor id of a token.
/// </summary>
public interface IUserDirectoryReader
{
    /// <summary>The entry of an Entra identity in the request's legal entity, or null when it never signed in or was never created.</summary>
    Task<DirectoryUser?> FindByOidAsync(string entraOid, CancellationToken cancellationToken);

    /// <summary>Every entry of the legal entity (any status), ordered by Entra object id.</summary>
    Task<IReadOnlyList<DirectoryUser>> AllAsync(CancellationToken cancellationToken);
}

internal sealed class UserDirectoryReader(DbSession session, RequestContext context, IClock clock) : IUserDirectoryReader
{
    public async Task<DirectoryUser?> FindByOidAsync(string entraOid, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entraOid);
        var legalEntity = UserDirectory.LegalEntityOf(context);
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var row = await UserDirectoryStore.FindByOidAsync(connection, session.Transaction, legalEntity, entraOid, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return null;
        }

        var roles = await UserDirectoryStore.RolesInForceAsync(connection, session.Transaction, legalEntity, clock.Now, cancellationToken).ConfigureAwait(false);
        return ToUser(row, roles);
    }

    public async Task<IReadOnlyList<DirectoryUser>> AllAsync(CancellationToken cancellationToken)
    {
        var legalEntity = UserDirectory.LegalEntityOf(context);
        var connection = await session.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var roles = await UserDirectoryStore.RolesInForceAsync(connection, session.Transaction, legalEntity, clock.Now, cancellationToken).ConfigureAwait(false);
        var users = new List<DirectoryUser>();
        for (var offset = 0; ; offset += 200)
        {
            var page = await UserDirectoryStore.SearchAsync(connection, session.Transaction, legalEntity, null, null, offset, 200, cancellationToken).ConfigureAwait(false);
            users.AddRange(page.Select(r => ToUser(r, roles)));
            if (page.Count < 200)
            {
                break;
            }
        }

        return [.. users.OrderBy(u => u.EntraOid, StringComparer.Ordinal)];
    }

    private static DirectoryUser ToUser(UserRow row, IReadOnlyDictionary<Guid, HashSet<string>> roles) =>
        new(row.UserId, row.EntraOid, row.DisplayName, row.Status, roles.TryGetValue(row.UserId, out var set) ? set : new HashSet<string>(StringComparer.Ordinal));
}
