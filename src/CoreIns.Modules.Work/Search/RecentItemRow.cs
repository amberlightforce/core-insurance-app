using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;

namespace CoreIns.Modules.Work.Search;

/// <summary>
/// <c>wrk.recent_item</c>: an object a user opened lately (BO-WRK-14). Only the object reference and a short business label are kept, never
/// a name or an identifier. One row per user and object; viewing it again moves <see cref="ViewedAt"/>.
/// TODO(hardening): no purge of old rows (the app role has no DELETE); the list shows the newest few only.
/// </summary>
internal sealed class RecentItemRow
{
    public LegalEntityId LegalEntityId { get; set; }

    public string UserId { get; set; } = string.Empty;

    public string ObjectModule { get; set; } = string.Empty;

    public string ObjectType { get; set; } = string.Empty;

    public string ObjectId { get; set; } = string.Empty;

    public string? Label { get; set; }

    public Instant ViewedAt { get; set; }
}
