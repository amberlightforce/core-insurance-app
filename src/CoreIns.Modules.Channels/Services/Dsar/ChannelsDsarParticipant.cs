using System.Globalization;
using System.Text.Json;
using CoreIns.Modules.Channels.Domain;
using CoreIns.Modules.Channels.Persistence;
using CoreIns.Platform.Persistence;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Dsar;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Modules.Channels.Services.Dsar;

/// <summary>
/// CHN's part in a data-subject request (CHN-304, BO-CHN-11). Record classes:
/// <list type="bullet">
/// <item><c>WITHDRAWAL_REQUEST</c>: evidence that a statutory right was exercised; restrict-only, retention end UNSET_F404 (D-SL6-07). Rows carry no party id,
/// so they are found through the subject's <c>policyId</c> and <c>email</c> identifiers.</item>
/// <item><c>CLAIM_REPORT</c> (claim reports and claim-payee proposals) and <c>PORTAL_CHANGE</c> (confirmed policy changes): part of the claim file / policy
/// servicing record; restrict-only.</item>
/// <item><c>PORTAL_ACTIVITY</c> (notifications, notification subscriptions, document opens): ids and timestamps only, no content; restrict-only
/// (the app role cannot delete; the party id they hold is erased with the party record in PTY).</item>
/// <item><c>PORTAL_IDENTITY</c> (sign-in subject of the portal link), <c>PORTAL_MESSAGE</c> (message text) and <c>PARTNER_CONTACT</c> (contact e-mail of a
/// partner organisation): erasable. Erase anonymises them in place (the rows stay, the personal values go); restrict only records the restriction.</item>
/// </list>
/// Webhook subscriptions, clients and deliveries hold no personal data of a data subject (endpoint URLs and event payloads of business events).
/// </summary>
internal sealed class ChannelsDsarParticipant(IServiceScopeFactory scopes) : IDsarParticipant
{
    internal const string WithdrawalClass = "WITHDRAWAL_REQUEST";
    internal const string ClaimReportClass = "CLAIM_REPORT";
    internal const string PortalChangeClass = "PORTAL_CHANGE";
    internal const string PortalActivityClass = "PORTAL_ACTIVITY";
    internal const string PortalIdentityClass = "PORTAL_IDENTITY";
    internal const string PortalMessageClass = "PORTAL_MESSAGE";
    internal const string PartnerContactClass = "PARTNER_CONTACT";
    internal const string ErasedMarker = "[erased]";

    private const string WithdrawalBasis = "Evidence of the exercised right of withdrawal (GDPR Art. 17(3)(b)/(e); retention period unset, F-404)";
    private const string ClaimBasis = "Part of the claim file (GDPR Art. 17(3)(b)/(e); retention period unset, F-404)";
    private const string ChangeBasis = "Policy servicing record of a confirmed change (GDPR Art. 17(3)(b); retention period unset, F-404)";
    private const string ActivityBasis = "Pseudonymous operational record without content (GDPR Art. 17(3)(b); kept until the party record is erased in PTY)";
    private const string ErasableBasis = "GDPR Art. 18: restriction of processing";

    public string Module => "CHN";

    public async Task<DsarModuleResult> ExportAsync(SubjectRef subject, DsarContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(subject);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ChannelsDbContext>();
        var held = await CollectAsync(scope.ServiceProvider, db, subject, ct).ConfigureAwait(false);
        var outcomes = held
            .Select(h => h.Rows.Count == 0
                ? DsarRecordOutcome.NotHeld(h.RecordClass)
                : DsarRecordOutcome.Restricted(h.RecordClass, h.Basis, h.Rows.Count) with { Detail = "exported" })
            .ToList();
        return new DsarModuleResult(Module, outcomes, JsonSerializer.Serialize(held.ToDictionary(h => h.RecordClass, h => h.Rows)));
    }

    public Task<DsarModuleResult> RestrictAsync(SubjectRef subject, string reason, string legalBasis, DateOnly? retentionEnd, CancellationToken ct = default) =>
        ApplyAsync(subject, reason, legalBasis, retentionEnd?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), erase: false, "dsar", ct);

    public Task<DsarModuleResult> EraseAsync(SubjectRef subject, DsarContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        return ApplyAsync(subject, "DSAR erase request", null, null, erase: true, context.ApprovedBy ?? context.RequestedBy, ct);
    }

    private async Task<DsarModuleResult> ApplyAsync(SubjectRef subject, string reason, string? legalBasis, string? retentionEnd, bool erase, string actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(subject);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ChannelsDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<IClock>();
        var held = (await CollectAsync(scope.ServiceProvider, db, subject, ct).ConfigureAwait(false)).Where(h => h.Rows.Count > 0).ToList();
        if (held.Count == 0)
        {
            return new DsarModuleResult(Module, [.. AllClasses.Select(DsarRecordOutcome.NotHeld)]);
        }

        var outcomes = new List<DsarRecordOutcome>();
        foreach (var h in held)
        {
            if (erase && h.Erase is not null)
            {
                // Erasable class: anonymise in place and report it. A repeat finds nothing left to change and reports the same.
                h.Erase(clock.Now, actor);
                outcomes.Add(new DsarRecordOutcome(h.RecordClass, DsarOutcomeKind.Anonymised, h.Rows.Count, Detail: "personal values replaced; row kept"));
                continue;
            }

            var basis = string.IsNullOrWhiteSpace(legalBasis) ? h.Basis : legalBasis;
            var outcome = await DsarRestrictions.RestrictAsync(db, clock, subject.PartyId, h.RecordClass, h.Rows.Count, reason, basis, retentionEnd, ct).ConfigureAwait(false);
            outcomes.Add(erase ? outcome with { Detail = DsarRetentionPolicy.NotErasedDetail(basis) } : outcome);
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return new DsarModuleResult(Module, outcomes);
    }

    private static readonly string[] AllClasses =
        [WithdrawalClass, ClaimReportClass, PortalChangeClass, PortalActivityClass, PortalIdentityClass, PortalMessageClass, PartnerContactClass];

    private sealed record Held(string RecordClass, string Basis, IReadOnlyList<object> Rows, Action<Instant, string>? Erase = null);

    private static async Task<List<Held>> CollectAsync(IServiceProvider services, ChannelsDbContext db, SubjectRef subject, CancellationToken ct)
    {
        var party = subject.PartyId;
        var (policyIds, emails) = await ResolveIdentifiersAsync(services, subject, ct).ConfigureAwait(false);
        var emailList = emails.ToList();

        var withdrawals = new List<object>();
        if (policyIds.Count > 0 || emailList.Count > 0)
        {
            // TODO(hardening): normalise the e-mail at write time so the comparison can use an index instead of lower().
#pragma warning disable CA1304, CA1311 // Translated to SQL lower(); no culture involved.
            var rows = await db.WithdrawalRequests.AsNoTracking()
                .Where(w => policyIds.Contains(w.PolicyId) || emailList.Contains(w.DeclarantEmail.Trim().ToLower()))
                .OrderBy(w => w.DeclaredAt)
                .ToListAsync(ct).ConfigureAwait(false);
#pragma warning restore CA1304, CA1311
            withdrawals.AddRange(rows.Select(w => (object)new
            {
                id = w.WithdrawalRequestId,
                requestNo = w.RequestNumber,
                policyId = w.PolicyId.Value,
                declarantName = w.DeclarantName,
                declarantEmail = w.DeclarantEmail,
                reason = w.Reason,
                channel = w.Channel,
                status = w.Status,
                declaredAt = w.DeclaredAt.ToString(),
                confirmedAt = w.ConfirmedAt?.ToString(),
                declineCode = w.DeclineCode,
            }));
        }

        var reports = await db.ClaimReports.AsNoTracking().Where(r => r.PartyId == party).OrderBy(r => r.ReportedAt).ToListAsync(ct).ConfigureAwait(false);
        var proposals = await db.ClaimPayeeProposals.AsNoTracking().Where(p => p.PartyId == party).OrderBy(p => p.CreatedAt).ToListAsync(ct).ConfigureAwait(false);
        var claimRows = new List<object>();
        claimRows.AddRange(reports.Select(r => new
        {
            kind = "claim_report", id = r.ReportId, claimId = r.ClaimId.Value, claimNumber = r.ClaimNumber.ToString(), policyId = r.PolicyId.Value,
            channel = r.Channel, reportedBy = r.ReportedBy, reportedAt = r.ReportedAt.ToString(),
        }));
        claimRows.AddRange(proposals.Select(p => new
        {
            kind = "claim_payee_proposal", id = p.ProposalId, claimId = p.ClaimId.Value, claimNumber = p.ClaimNumber.ToString(), relationship = p.Relationship,
            status = p.Status, createdBy = p.CreatedBy, createdAt = p.CreatedAt.ToString(),
        }));

        var changes = await db.PortalChanges.AsNoTracking().Where(c => c.PartyId == party).OrderBy(c => c.CreatedAt).ToListAsync(ct).ConfigureAwait(false);
        var changeRows = changes.Select(c => (object)new
        {
            id = c.ChangeId, policyId = c.PolicyId.Value, versionNo = c.VersionNo, effectiveAt = c.EffectiveAt.ToString(), amount = c.Amount, currency = c.Currency,
            status = c.Status, createdBy = c.CreatedBy, createdAt = c.CreatedAt.ToString(),
        }).ToList();

        var notifications = await db.Notifications.AsNoTracking().Where(n => n.PartyId == party).OrderBy(n => n.CreatedAt).ToListAsync(ct).ConfigureAwait(false);
        var subscriptions = await db.NotificationSubscriptions.AsNoTracking().Where(s => s.PartyId == party).ToListAsync(ct).ConfigureAwait(false);
        var opens = await db.DocumentOpens.AsNoTracking().Where(o => o.PartyId == party).ToListAsync(ct).ConfigureAwait(false);
        var activityRows = new List<object>();
        activityRows.AddRange(notifications.Select(n => new { kind = "notification", id = n.NotificationId, n.Kind, notificationClass = n.NotificationClass, createdAt = n.CreatedAt.ToString(), readAt = n.ReadAt?.ToString() }));
        activityRows.AddRange(subscriptions.Select(s => new { kind = "subscription", id = s.SubscriptionId, notificationClass = s.NotificationClass, s.Enabled }));
        activityRows.AddRange(opens.Select(o => new { kind = "document_open", id = o.DocumentOpenId, documentId = o.DocumentId, o.OpenCount, firstOpenedAt = o.FirstOpenedAt.ToString(), lastOpenedAt = o.LastOpenedAt.ToString() }));

        var identities = await db.PortalIdentities.Where(i => i.PartyId == party).OrderBy(i => i.LinkedAt).ToListAsync(ct).ConfigureAwait(false);
        var identityRows = identities.Select(i => (object)new
        {
            id = i.PortalIdentityId, subject = i.Subject, status = i.Status, verification = i.Verification, linkedAt = i.LinkedAt.ToString(), linkedBy = i.LinkedBy,
            unlinkedAt = i.UnlinkedAt?.ToString(), unlinkReason = i.UnlinkReason,
        }).ToList();

        var messages = await db.Messages.Where(m => m.PartyId == party).OrderBy(m => m.SentAt).ToListAsync(ct).ConfigureAwait(false);
        var messageRows = messages.Select(m => (object)new
        {
            id = m.MessageId, threadId = m.ThreadId, direction = m.Direction, topic = m.Topic, policyId = m.PolicyId?.Value, text = m.Text, sentAt = m.SentAt.ToString(),
        }).ToList();

        var partners = new List<PartnerRow>();
        if (emailList.Count > 0)
        {
#pragma warning disable CA1304, CA1311 // Translated to SQL lower(); no culture involved.
            partners = await db.Partners.Where(p => p.ContactEmail != null && emailList.Contains(p.ContactEmail.Trim().ToLower())).OrderBy(p => p.PartnerCode).ToListAsync(ct).ConfigureAwait(false);
#pragma warning restore CA1304, CA1311
        }

        var partnerRows = partners.Select(p => (object)new { id = p.PartnerId, partnerCode = p.PartnerCode, legalName = p.LegalName, contactEmail = p.ContactEmail }).ToList();

        return
        [
            new Held(WithdrawalClass, WithdrawalBasis, withdrawals),
            new Held(ClaimReportClass, ClaimBasis, claimRows),
            new Held(PortalChangeClass, ChangeBasis, changeRows),
            new Held(PortalActivityClass, ActivityBasis, activityRows),
            new Held(PortalIdentityClass, ErasableBasis, identityRows, (now, actor) =>
            {
                foreach (var i in identities)
                {
                    i.Subject = "erased:" + i.PortalIdentityId.ToString("N");
                    i.Verification = ErasedMarker;
                    if (i.UnlinkReason is not null)
                    {
                        i.UnlinkReason = ErasedMarker;
                    }

                    if (i.Status == PortalIdentityStatuses.Linked)
                    {
                        // An erased person can no longer sign in to the portal as this party.
                        i.Status = PortalIdentityStatuses.Unlinked;
                        i.UnlinkedAt = now;
                        i.UnlinkedBy = "dsar:" + actor;
                        i.UnlinkReason = ErasedMarker;
                    }

                    i.RecordVersion++;
                }
            }),
            new Held(PortalMessageClass, ErasableBasis, messageRows, (_, _) =>
            {
                foreach (var m in messages)
                {
                    m.Text = ErasedMarker;
                }
            }),
            new Held(PartnerContactClass, ErasableBasis, partnerRows, (_, _) =>
            {
                foreach (var p in partners)
                {
                    p.ContactEmail = null;
                }
            }),
        ];
    }

    /// <summary>The policies the subject holds and the subject's e-mail addresses (supplied identifiers plus read-only lookups in POL and PTY).</summary>
    private static async Task<(List<PolicyId> PolicyIds, HashSet<string> Emails)> ResolveIdentifiersAsync(IServiceProvider services, SubjectRef subject, CancellationToken ct)
    {
        var session = services.GetRequiredService<DbSession>();
        var connection = await session.OpenConnectionAsync(ct).ConfigureAwait(false);
        var policyIds = new List<PolicyId>();
        foreach (var text in Identifiers(subject, "policyId"))
        {
            if (Guid.TryParse(text, out var guid))
            {
                policyIds.Add(new PolicyId(guid));
            }
        }

        // The fan-out knows the party only: the policies it holds (read-only lookup in POL).
        if (policyIds.Count == 0)
        {
            await using var command = new Npgsql.NpgsqlCommand("SELECT policy_id FROM pol.policy WHERE policyholder_party_id = @p", connection, session.Transaction);
            command.Parameters.AddWithValue("p", NpgsqlTypes.NpgsqlDbType.Uuid, subject.PartyId.Value);
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                policyIds.Add(new PolicyId(reader.GetGuid(0)));
            }
        }

        // E-mail match is case-insensitive: the supplied identifiers plus the party's e-mail contact points (read-only lookup in PTY).
        var emails = new HashSet<string>(Identifiers(subject, "email").Select(NormaliseEmail).Where(e => e.Length > 0), StringComparer.Ordinal);
        await using (var command = new Npgsql.NpgsqlCommand(
            "SELECT lower(btrim(value)) FROM pty.party_contact_point WHERE party_id = @p AND upper(type) = 'EMAIL' AND value <> '[erased]'", connection, session.Transaction))
        {
            command.Parameters.AddWithValue("p", NpgsqlTypes.NpgsqlDbType.Uuid, subject.PartyId.Value);
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                emails.Add(reader.GetString(0));
            }
        }

        return (policyIds, emails);
    }

    private static string NormaliseEmail(string value) => value.Trim().ToLowerInvariant();

    private static IReadOnlyList<string> Identifiers(SubjectRef subject, string kind) =>
        subject.KnownIdentifiers.TryGetValue(kind, out var values) ? values : [];
}
