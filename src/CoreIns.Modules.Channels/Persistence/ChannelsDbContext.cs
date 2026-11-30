using CoreIns.Modules.Channels.Ai;
using CoreIns.Modules.Channels.Domain;
using CoreIns.Platform.Persistence;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace CoreIns.Modules.Channels.Persistence;

/// <summary>The Channels module's EF Core context (schema <c>chn</c>). SL6-CHN-WITHDRAW owns the first migration.</summary>
internal sealed class ChannelsDbContext(DbContextOptions<ChannelsDbContext> options) : ModuleDbContext(options)
{
    public DbSet<WithdrawalRequestRow> WithdrawalRequests => Set<WithdrawalRequestRow>();

    public DbSet<TicketRow> Tickets => Set<TicketRow>();

    public DbSet<PermissionMatrixRow> PermissionMatrices => Set<PermissionMatrixRow>();

    public DbSet<PermissionMatrixEntryRow> PermissionMatrixEntries => Set<PermissionMatrixEntryRow>();

    public DbSet<PortalIdentityRow> PortalIdentities => Set<PortalIdentityRow>();

    public DbSet<NotificationRow> Notifications => Set<NotificationRow>();

    public DbSet<NotificationSubscriptionRow> NotificationSubscriptions => Set<NotificationSubscriptionRow>();

    public DbSet<MessageRow> Messages => Set<MessageRow>();

    public DbSet<DocumentOpenRow> DocumentOpens => Set<DocumentOpenRow>();

    public DbSet<PortalChangeRow> PortalChanges => Set<PortalChangeRow>();

    /// <summary>Claims reported through a CHN channel (ids only).</summary>
    public DbSet<ClaimReportRow> ClaimReports => Set<ClaimReportRow>();

    /// <summary>Claimants' payee proposals (no bank data).</summary>
    public DbSet<ClaimPayeeProposalRow> ClaimPayeeProposals => Set<ClaimPayeeProposalRow>();

    /// <summary>Partner API products (BO-CHN-08).</summary>
    public DbSet<ApiProductRow> ApiProducts => Set<ApiProductRow>();

    /// <summary>Partner organisations (BO-CHN-08).</summary>
    public DbSet<PartnerRow> Partners => Set<PartnerRow>();

    /// <summary>Partner API clients (BO-CHN-08).</summary>
    public DbSet<ClientRow> Clients => Set<ClientRow>();

    /// <summary>Webhook subscriptions (BO-CHN-08).</summary>
    public DbSet<WebhookSubscriptionRow> WebhookSubscriptions => Set<WebhookSubscriptionRow>();

    /// <summary>Webhook deliveries (BO-CHN-08).</summary>
    public DbSet<WebhookDeliveryRow> WebhookDeliveries => Set<WebhookDeliveryRow>();

    /// <summary>Consented co-view sessions (BO-CHN-11).</summary>
    public DbSet<CoViewSessionRow> CoViewSessions => Set<CoViewSessionRow>();

    /// <summary>Channel sessions of customers and anonymous prospects (BO-CHN-06).</summary>
    public DbSet<ChannelSessionRow> ChannelSessions => Set<ChannelSessionRow>();

    /// <summary>Quote-and-buy journeys (BO-CHN-06).</summary>
    public DbSet<JourneyStateRow> Journeys => Set<JourneyStateRow>();

    /// <summary>Failed co-view code attempts (BO-CHN-11 lockout).</summary>
    public DbSet<CoViewAttemptRow> CoViewAttempts => Set<CoViewAttemptRow>();

    protected override string Schema => ChannelsModule.Schema;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.MapDsarRestrictions();

        modelBuilder.Entity<WithdrawalRequestRow>(entity =>
        {
            entity.ToTable("withdrawal_request", table =>
            {
                var states = string.Join(", ", WithdrawalStatuses.All.Select(s => $"'{s}'"));
                table.HasCheckConstraint("ck_withdrawal_request_status", $"status IN ({states})");
                table.HasCheckConstraint("ck_withdrawal_request_confirmed", "status IN ('DECLARED', 'DECLINED') OR confirmed_at IS NOT NULL");
                table.HasCheckConstraint("ck_withdrawal_request_record_version", "record_version >= 1");
            });
            entity.HasKey(e => e.WithdrawalRequestId).HasName("pk_withdrawal_request");
            entity.Property(e => e.WithdrawalRequestId).HasColumnName("withdrawal_request_id");
            entity.Property(e => e.RequestNumber).HasColumnName("request_no");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.Jurisdiction).HasColumnName("jurisdiction").HasColumnType("char(2)");
            entity.Property(e => e.PolicyId).HasColumnName("policy_id");
            entity.Property(e => e.DeclarantName).HasColumnName("declarant_name");
            entity.Property(e => e.DeclarantEmail).HasColumnName("declarant_email");
            entity.Property(e => e.Reason).HasColumnName("reason");
            entity.Property(e => e.Channel).HasColumnName("channel");
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.DeclaredAt).HasColumnName("declared_at").HasColumnType("timestamptz");
            entity.Property(e => e.DeclaredBy).HasColumnName("declared_by");
            entity.Property(e => e.ConcludedAt).HasColumnName("concluded_at").HasColumnType("timestamptz");
            entity.Property(e => e.WindowDays).HasColumnName("window_days");
            entity.Property(e => e.DeadlineAt).HasColumnName("deadline_at").HasColumnType("timestamptz");
            entity.Property(e => e.TokenHash).HasColumnName("token_hash");
            entity.Property(e => e.TokenExpiresAt).HasColumnName("token_expires_at").HasColumnType("timestamptz");
            entity.Property(e => e.ConfirmedAt).HasColumnName("confirmed_at").HasColumnType("timestamptz");
            entity.Property(e => e.DeclineCode).HasColumnName("decline_code");
            entity.Property(e => e.ChannelRef).HasColumnName("channel_ref");
            entity.Property(e => e.PolSubmittedAt).HasColumnName("pol_submitted_at").HasColumnType("timestamptz");
            entity.Property(e => e.ClosedAt).HasColumnName("closed_at").HasColumnType("timestamptz");
            entity.Property(e => e.RecordVersion).HasColumnName("record_version").IsConcurrencyToken();

            entity.HasIndex(e => e.RequestNumber).IsUnique().HasDatabaseName("ux_withdrawal_request_no");
            entity.HasIndex(e => e.ChannelRef).IsUnique().HasDatabaseName("ux_withdrawal_request_channel_ref");
            entity.HasIndex(e => new { e.LegalEntityId, e.PolicyId }).HasDatabaseName("ix_withdrawal_request_policy");
        });

        modelBuilder.Entity<TicketRow>(entity =>
        {
            entity.ToTable("ticket", table =>
            {
                var states = string.Join(", ", TicketStatuses.All.Select(s => $"'{s}'"));
                table.HasCheckConstraint("ck_ticket_status", $"status IN ({states})");
            });
            entity.HasKey(e => e.TicketId).HasName("pk_ticket");
            entity.Property(e => e.TicketId).HasColumnName("ticket_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.Tool).HasColumnName("tool");
            entity.Property(e => e.Arguments).HasColumnName("arguments").HasColumnType("jsonb");
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.InteractionId).HasColumnName("interaction_id");
            entity.HasIndex(e => e.InteractionId).HasDatabaseName("ix_ticket_interaction");
            entity.Property(e => e.RequestedBy).HasColumnName("requested_by");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            entity.Property(e => e.ExpiresAt).HasColumnName("expires_at").HasColumnType("timestamptz");
            entity.Property(e => e.DecidedAt).HasColumnName("decided_at").HasColumnType("timestamptz");
            entity.Property(e => e.DecidedBy).HasColumnName("decided_by");
            entity.Property(e => e.ExecutedCommandRef).HasColumnName("executed_command_ref");
            entity.HasIndex(e => new { e.LegalEntityId, e.Status }).HasDatabaseName("ix_ticket_status");
        });

        modelBuilder.Entity<PortalIdentityRow>(entity =>
        {
            entity.ToTable("portal_identity", table =>
            {
                var states = string.Join(", ", PortalIdentityStatuses.All.Select(s => $"'{s}'"));
                table.HasCheckConstraint("ck_portal_identity_status", $"status IN ({states})");
                table.HasCheckConstraint("ck_portal_identity_unlinked", "status = 'LINKED' OR (unlinked_at IS NOT NULL AND unlinked_by IS NOT NULL)");
            });
            entity.HasKey(e => e.PortalIdentityId).HasName("pk_portal_identity");
            entity.Property(e => e.PortalIdentityId).HasColumnName("portal_identity_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.Subject).HasColumnName("subject");
            entity.Property(e => e.PartyId).HasColumnName("party_id");
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.Verification).HasColumnName("verification");
            entity.Property(e => e.LinkedAt).HasColumnName("linked_at").HasColumnType("timestamptz");
            entity.Property(e => e.LinkedBy).HasColumnName("linked_by");
            entity.Property(e => e.UnlinkedAt).HasColumnName("unlinked_at").HasColumnType("timestamptz");
            entity.Property(e => e.UnlinkedBy).HasColumnName("unlinked_by");
            entity.Property(e => e.UnlinkReason).HasColumnName("unlink_reason");
            entity.Property(e => e.RecordVersion).HasColumnName("record_version").IsConcurrencyToken();
            // One live link per sign-in identity and per party: fails closed when two staff link at once.
            entity.HasIndex(e => new { e.LegalEntityId, e.Subject }).IsUnique().HasFilter("status = 'LINKED'").HasDatabaseName("ux_portal_identity_subject");
            entity.HasIndex(e => new { e.LegalEntityId, e.PartyId }).IsUnique().HasFilter("status = 'LINKED'").HasDatabaseName("ux_portal_identity_party");
        });

        modelBuilder.Entity<PermissionMatrixRow>(entity =>
        {
            entity.ToTable("permission_matrix", table =>
            {
                var states = string.Join(", ", MatrixStatuses.All.Select(s => $"'{s}'"));
                table.HasCheckConstraint("ck_permission_matrix_status", $"status IN ({states})");
            });
            entity.HasKey(e => e.MatrixId).HasName("pk_permission_matrix");
            entity.Property(e => e.MatrixId).HasColumnName("matrix_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.VersionNo).HasColumnName("version_no");
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.Scenarios).HasColumnName("scenarios").HasColumnType("jsonb");
            entity.Property(e => e.CreatedBy).HasColumnName("created_by");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            entity.Property(e => e.LastEditedBy).HasColumnName("last_edited_by");
            entity.Property(e => e.SubmittedBy).HasColumnName("submitted_by");
            entity.Property(e => e.SubmittedAt).HasColumnName("submitted_at").HasColumnType("timestamptz");
            entity.Property(e => e.ApprovedBy).HasColumnName("approved_by");
            entity.Property(e => e.ApprovedAt).HasColumnName("approved_at").HasColumnType("timestamptz");
            entity.Property(e => e.EffectiveFrom).HasColumnName("effective_from").HasColumnType("timestamptz");
            entity.HasIndex(e => new { e.LegalEntityId, e.VersionNo }).IsUnique().HasDatabaseName("ux_permission_matrix_version");
            entity.HasIndex(e => new { e.LegalEntityId, e.Status, e.EffectiveFrom }).HasDatabaseName("ix_permission_matrix_effective");
        });

        modelBuilder.Entity<NotificationRow>(entity =>
        {
            entity.ToTable("notification", table =>
            {
                var kinds = string.Join(", ", NotificationKinds.Kinds.Select(s => $"'{s}'"));
                var classes = string.Join(", ", NotificationKinds.Classes.Select(s => $"'{s}'"));
                table.HasCheckConstraint("ck_notification_kind", $"kind IN ({kinds})");
                table.HasCheckConstraint("ck_notification_class", $"notification_class IN ({classes})");
            });
            entity.HasKey(e => e.NotificationId).HasName("pk_notification");
            entity.Property(e => e.NotificationId).HasColumnName("notification_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.PartyId).HasColumnName("party_id");
            entity.Property(e => e.Kind).HasColumnName("kind");
            entity.Property(e => e.NotificationClass).HasColumnName("notification_class");
            entity.Property(e => e.SubjectType).HasColumnName("subject_type");
            entity.Property(e => e.SubjectId).HasColumnName("subject_id");
            entity.Property(e => e.SourceKey).HasColumnName("source_key");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            entity.Property(e => e.ReadAt).HasColumnName("read_at").HasColumnType("timestamptz");
            // A redelivered event never creates a second notification.
            entity.HasIndex(e => new { e.LegalEntityId, e.PartyId, e.Kind, e.SourceKey }).IsUnique().HasDatabaseName("ux_notification_source");
            entity.HasIndex(e => new { e.LegalEntityId, e.PartyId, e.CreatedAt }).HasDatabaseName("ix_notification_party");
        });

        modelBuilder.Entity<NotificationSubscriptionRow>(entity =>
        {
            entity.ToTable("notification_subscription", table =>
            {
                var classes = string.Join(", ", NotificationKinds.Classes.Select(s => $"'{s}'"));
                table.HasCheckConstraint("ck_notification_subscription_class", $"notification_class IN ({classes})");
            });
            entity.HasKey(e => e.SubscriptionId).HasName("pk_notification_subscription");
            entity.Property(e => e.SubscriptionId).HasColumnName("subscription_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.PartyId).HasColumnName("party_id");
            entity.Property(e => e.NotificationClass).HasColumnName("notification_class");
            entity.Property(e => e.Enabled).HasColumnName("enabled");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
            entity.HasIndex(e => new { e.LegalEntityId, e.PartyId, e.NotificationClass }).IsUnique().HasDatabaseName("ux_notification_subscription_class");
        });

        modelBuilder.Entity<MessageRow>(entity =>
        {
            entity.ToTable("message", table =>
            {
                var topics = string.Join(", ", MessageValues.Topics.Select(s => $"'{s}'"));
                table.HasCheckConstraint("ck_message_direction", "direction IN ('CUSTOMER', 'STAFF')");
                table.HasCheckConstraint("ck_message_topic", $"topic IN ({topics})");
            });
            entity.HasKey(e => e.MessageId).HasName("pk_message");
            entity.Property(e => e.MessageId).HasColumnName("message_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.ThreadId).HasColumnName("thread_id");
            entity.Property(e => e.PartyId).HasColumnName("party_id");
            entity.Property(e => e.Direction).HasColumnName("direction");
            entity.Property(e => e.Topic).HasColumnName("topic");
            entity.Property(e => e.PolicyId).HasColumnName("policy_id");
            entity.Property(e => e.Text).HasColumnName("text");
            entity.Property(e => e.SentAt).HasColumnName("sent_at").HasColumnType("timestamptz");
            entity.Property(e => e.SentBy).HasColumnName("sent_by");
            entity.HasIndex(e => new { e.LegalEntityId, e.ThreadId, e.SentAt }).HasDatabaseName("ix_message_thread");
            entity.HasIndex(e => new { e.LegalEntityId, e.PartyId, e.SentAt }).HasDatabaseName("ix_message_party");
        });

        modelBuilder.Entity<DocumentOpenRow>(entity =>
        {
            entity.ToTable("document_open", table => table.HasCheckConstraint("ck_document_open_count", "open_count >= 1"));
            entity.HasKey(e => e.DocumentOpenId).HasName("pk_document_open");
            entity.Property(e => e.DocumentOpenId).HasColumnName("document_open_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.DocumentId).HasColumnName("document_id");
            entity.Property(e => e.PartyId).HasColumnName("party_id");
            entity.Property(e => e.FirstOpenedAt).HasColumnName("first_opened_at").HasColumnType("timestamptz");
            entity.Property(e => e.LastOpenedAt).HasColumnName("last_opened_at").HasColumnType("timestamptz");
            entity.Property(e => e.OpenCount).HasColumnName("open_count");
            entity.HasIndex(e => new { e.LegalEntityId, e.PartyId, e.DocumentId }).IsUnique().HasDatabaseName("ux_document_open_party_document");
        });

        modelBuilder.Entity<PortalChangeRow>(entity =>
        {
            entity.ToTable("portal_change", table =>
            {
                var states = string.Join(", ", PortalChangeStatuses.All.Select(s => $"'{s}'"));
                table.HasCheckConstraint("ck_portal_change_status", $"status IN ({states})");
                table.HasCheckConstraint("ck_portal_change_amount", "amount >= 0");
                table.HasCheckConstraint("ck_portal_change_version", "version_no >= 1");
            });
            entity.HasKey(e => e.ChangeId).HasName("pk_portal_change");
            entity.Property(e => e.ChangeId).HasColumnName("change_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.PartyId).HasColumnName("party_id");
            entity.Property(e => e.PolicyId).HasColumnName("policy_id");
            entity.Property(e => e.JobId).HasColumnName("job_id");
            entity.Property(e => e.VersionNo).HasColumnName("version_no");
            entity.Property(e => e.EffectiveAt).HasColumnName("effective_at").HasColumnType("timestamptz");
            entity.Property(e => e.Amount).HasColumnName("amount").HasColumnType("numeric(18,2)");
            entity.Property(e => e.Currency).HasColumnName("currency").HasColumnType("char(3)");
            entity.Property(e => e.PaymentPlanOption).HasColumnName("payment_plan_option");
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.TicketId).HasColumnName("ticket_id");
            entity.Property(e => e.TransactionId).HasColumnName("transaction_id");
            entity.Property(e => e.CreatedBy).HasColumnName("created_by");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
            // One change per POL job: a job is never previewed twice for different customers.
            entity.HasIndex(e => new { e.LegalEntityId, e.JobId }).IsUnique().HasDatabaseName("ux_portal_change_job");
            entity.HasIndex(e => new { e.LegalEntityId, e.PartyId, e.CreatedAt }).HasDatabaseName("ix_portal_change_party");
        });

        modelBuilder.Entity<ApiProductRow>(entity =>
        {
            entity.ToTable("api_product", table =>
            {
                var states = string.Join(", ", ApiProductStates.All.Select(s => $"'{s}'"));
                table.HasCheckConstraint("ck_api_product_state", $"state IN ({states})");
                table.HasCheckConstraint("ck_api_product_rate", "rate_limit_per_minute >= 1");
            });
            entity.HasKey(e => e.ProductId).HasName("pk_api_product");
            entity.Property(e => e.ProductId).HasColumnName("product_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.Code).HasColumnName("code");
            entity.Property(e => e.Name).HasColumnName("name");
            entity.Property(e => e.Description).HasColumnName("description");
            entity.Property(e => e.Version).HasColumnName("version");
            entity.Property(e => e.Scopes).HasColumnName("scopes");
            entity.Property(e => e.RateLimitPerMinute).HasColumnName("rate_limit_per_minute");
            entity.Property(e => e.State).HasColumnName("state");
            entity.Property(e => e.CreatedBy).HasColumnName("created_by");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
            entity.HasIndex(e => new { e.LegalEntityId, e.Code, e.Version }).IsUnique().HasDatabaseName("ux_api_product_code");
        });

        modelBuilder.Entity<PartnerRow>(entity =>
        {
            entity.ToTable("partner", table =>
            {
                var states = string.Join(", ", PartnerStates.All.Select(s => $"'{s}'"));
                table.HasCheckConstraint("ck_partner_state", $"state IN ({states})");
            });
            entity.HasKey(e => e.PartnerId).HasName("pk_partner");
            entity.Property(e => e.PartnerId).HasColumnName("partner_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.PartnerCode).HasColumnName("partner_code");
            entity.Property(e => e.LegalName).HasColumnName("legal_name");
            entity.Property(e => e.CountryCode).HasColumnName("country_code").HasColumnType("char(2)");
            entity.Property(e => e.ProducerCodes).HasColumnName("producer_codes");
            entity.Property(e => e.ContactEmail).HasColumnName("contact_email");
            entity.Property(e => e.State).HasColumnName("state");
            entity.Property(e => e.CreatedBy).HasColumnName("created_by");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            entity.HasIndex(e => new { e.LegalEntityId, e.PartnerCode }).IsUnique().HasDatabaseName("ux_partner_code");
        });

        modelBuilder.Entity<ClientRow>(entity =>
        {
            entity.ToTable("client", table =>
            {
                var states = string.Join(", ", ClientStates.All.Select(s => $"'{s}'"));
                table.HasCheckConstraint("ck_client_state", $"state IN ({states})");
            });
            entity.HasKey(e => e.ClientId).HasName("pk_client");
            entity.Property(e => e.ClientId).HasColumnName("client_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.PartnerId).HasColumnName("partner_id");
            entity.Property(e => e.Name).HasColumnName("name");
            entity.Property(e => e.ActorSubject).HasColumnName("actor_subject");
            entity.Property(e => e.CertificateThumbprint).HasColumnName("certificate_thumbprint");
            entity.Property(e => e.ProductIds).HasColumnName("product_ids");
            entity.Property(e => e.State).HasColumnName("state");
            entity.Property(e => e.StateReason).HasColumnName("state_reason");
            entity.Property(e => e.RequestedBy).HasColumnName("requested_by");
            entity.Property(e => e.DecidedBy).HasColumnName("decided_by");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
            // One live client per token subject: a revoked client's subject can be used again.
            entity.HasIndex(e => new { e.LegalEntityId, e.ActorSubject }).IsUnique().HasFilter("state <> 'REVOKED'").HasDatabaseName("ux_client_subject");
            entity.HasIndex(e => new { e.LegalEntityId, e.PartnerId }).HasDatabaseName("ix_client_partner");
        });

        modelBuilder.Entity<WebhookSubscriptionRow>(entity =>
        {
            entity.ToTable("webhook_subscription", table =>
            {
                var states = string.Join(", ", WebhookSubscriptionStates.All.Select(s => $"'{s}'"));
                table.HasCheckConstraint("ck_webhook_subscription_state", $"state IN ({states})");
            });
            entity.HasKey(e => e.SubscriptionId).HasName("pk_webhook_subscription");
            entity.Property(e => e.SubscriptionId).HasColumnName("subscription_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.ClientId).HasColumnName("client_id");
            entity.Property(e => e.Endpoint).HasColumnName("endpoint");
            entity.Property(e => e.EventTypes).HasColumnName("event_types");
            entity.Property(e => e.Secret).HasColumnName("secret");
            entity.Property(e => e.State).HasColumnName("state");
            entity.Property(e => e.VerifiedAt).HasColumnName("verified_at").HasColumnType("timestamptz");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            entity.HasIndex(e => new { e.LegalEntityId, e.ClientId }).HasDatabaseName("ix_webhook_subscription_client");
        });

        modelBuilder.Entity<CoViewSessionRow>(entity =>
        {
            entity.ToTable("co_view_session", table =>
            {
                var states = string.Join(", ", CoViewStates.All.Select(s => $"'{s}'"));
                table.HasCheckConstraint("ck_co_view_session_state", $"state IN ({states})");
                table.HasCheckConstraint("ck_co_view_session_started", "state IN ('OFFERED', 'WITHDRAWN') OR (staff_actor IS NOT NULL AND started_at IS NOT NULL AND expires_at IS NOT NULL)");
            });
            entity.HasKey(e => e.SessionId).HasName("pk_co_view_session");
            entity.Property(e => e.SessionId).HasColumnName("session_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.PartyId).HasColumnName("party_id");
            entity.Property(e => e.CodeHash).HasColumnName("code_hash");
            entity.Property(e => e.ConsentMethod).HasColumnName("consent_method");
            entity.Property(e => e.State).HasColumnName("state");
            entity.Property(e => e.OfferedAt).HasColumnName("offered_at").HasColumnType("timestamptz");
            entity.Property(e => e.OfferExpiresAt).HasColumnName("offer_expires_at").HasColumnType("timestamptz");
            entity.Property(e => e.StaffActor).HasColumnName("staff_actor");
            entity.Property(e => e.StartedAt).HasColumnName("started_at").HasColumnType("timestamptz");
            entity.Property(e => e.ExpiresAt).HasColumnName("expires_at").HasColumnType("timestamptz");
            entity.Property(e => e.EndedAt).HasColumnName("ended_at").HasColumnType("timestamptz");
            entity.Property(e => e.EndedBy).HasColumnName("ended_by");
            // Two live offers can never share a code: the issuer retries on a collision.
            entity.HasIndex(e => new { e.LegalEntityId, e.CodeHash }).IsUnique().HasFilter("state = 'OFFERED'").HasDatabaseName("ux_co_view_session_offer");
            entity.HasIndex(e => new { e.LegalEntityId, e.PartyId, e.State }).HasDatabaseName("ix_co_view_session_party");
            entity.HasIndex(e => new { e.LegalEntityId, e.CodeHash, e.State }).HasDatabaseName("ix_co_view_session_code");
        });

        modelBuilder.Entity<ChannelSessionRow>(entity =>
        {
            entity.ToTable("channel_session", table =>
            {
                var states = string.Join(", ", SessionStatuses.All.Select(s => $"'{s}'"));
                table.HasCheckConstraint("ck_channel_session_status", $"status IN ({states})");
            });
            entity.HasKey(e => e.SessionId).HasName("pk_channel_session");
            entity.Property(e => e.SessionId).HasColumnName("session_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.Subject).HasColumnName("subject");
            entity.Property(e => e.PartyId).HasColumnName("party_id");
            entity.Property(e => e.Anonymous).HasColumnName("anonymous");
            entity.Property(e => e.Channel).HasColumnName("channel");
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            entity.Property(e => e.LastActivityAt).HasColumnName("last_activity_at").HasColumnType("timestamptz");
            entity.Property(e => e.ExpiresAt).HasColumnName("expires_at").HasColumnType("timestamptz");
            entity.HasIndex(e => new { e.LegalEntityId, e.Subject, e.Status }).HasDatabaseName("ix_channel_session_subject");
        });

        modelBuilder.Entity<JourneyStateRow>(entity =>
        {
            entity.ToTable("journey_state", table =>
            {
                var states = string.Join(", ", JourneyStatuses.All.Select(s => $"'{s}'"));
                var types = string.Join(", ", JourneyTypes.All.Select(s => $"'{s}'"));
                table.HasCheckConstraint("ck_journey_state_status", $"status IN ({states})");
                table.HasCheckConstraint("ck_journey_state_type", $"journey_type IN ({types})");
                table.HasCheckConstraint("ck_journey_state_total", "quoted_total IS NULL OR quoted_total >= 0");
                table.HasCheckConstraint("ck_journey_state_purchased", "status <> 'PURCHASED' OR (policy_id IS NOT NULL AND policy_number IS NOT NULL)");
            });
            entity.HasKey(e => e.JourneyId).HasName("pk_journey_state");
            entity.Property(e => e.JourneyId).HasColumnName("journey_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.SessionId).HasColumnName("session_id");
            entity.Property(e => e.Subject).HasColumnName("subject");
            entity.Property(e => e.PartyId).HasColumnName("party_id");
            entity.Property(e => e.JourneyType).HasColumnName("journey_type");
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.Context).HasColumnName("context").HasColumnType("jsonb");
            entity.Property(e => e.Product).HasColumnName("product");
            entity.Property(e => e.JobId).HasColumnName("job_id");
            entity.Property(e => e.JobNumber).HasColumnName("job_number");
            entity.Property(e => e.VersionNo).HasColumnName("version_no");
            entity.Property(e => e.QuotedPremium).HasColumnName("quoted_premium").HasColumnType("numeric(19,4)");
            entity.Property(e => e.QuotedTaxes).HasColumnName("quoted_taxes").HasColumnType("numeric(19,4)");
            entity.Property(e => e.QuotedTotal).HasColumnName("quoted_total").HasColumnType("numeric(19,4)");
            entity.Property(e => e.Currency).HasColumnName("currency").HasColumnType("char(3)");
            entity.Property(e => e.QuoteValidUntil).HasColumnName("quote_valid_until").HasColumnType("timestamptz");
            entity.Property(e => e.Bindable).HasColumnName("bindable");
            entity.Property(e => e.UwReferred).HasColumnName("uw_referred");
            entity.Property(e => e.PaymentPlanOption).HasColumnName("payment_plan_option");
            entity.Property(e => e.PaymentMethod).HasColumnName("payment_method");
            entity.Property(e => e.PaymentLink).HasColumnName("payment_link");
            entity.Property(e => e.PaymentReference).HasColumnName("payment_reference");
            entity.Property(e => e.TicketId).HasColumnName("ticket_id");
            entity.Property(e => e.PolicyId).HasColumnName("policy_id");
            entity.Property(e => e.PolicyNumber).HasColumnName("policy_number");
            entity.Property(e => e.CoverNoteDocumentId).HasColumnName("cover_note_document_id");
            entity.Property(e => e.TransactionId).HasColumnName("transaction_id");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
            entity.Property(e => e.ResumeUntil).HasColumnName("resume_until").HasColumnType("timestamptz");
            entity.HasIndex(e => new { e.LegalEntityId, e.Subject, e.Status }).HasDatabaseName("ix_journey_state_subject");
            entity.HasIndex(e => new { e.LegalEntityId, e.JobId }).HasDatabaseName("ix_journey_state_job");
        });

        modelBuilder.Entity<CoViewAttemptRow>(entity =>
        {
            entity.ToTable("co_view_attempt");
            entity.HasKey(e => e.AttemptId).HasName("pk_co_view_attempt");
            entity.Property(e => e.AttemptId).HasColumnName("attempt_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.Actor).HasColumnName("actor");
            entity.Property(e => e.AttemptedAt).HasColumnName("attempted_at").HasColumnType("timestamptz");
            entity.HasIndex(e => new { e.LegalEntityId, e.Actor, e.AttemptedAt }).HasDatabaseName("ix_co_view_attempt_actor");
            entity.HasIndex(e => new { e.LegalEntityId, e.AttemptedAt }).HasDatabaseName("ix_co_view_attempt_entity");
        });

        modelBuilder.Entity<WebhookDeliveryRow>(entity =>
        {
            entity.ToTable("webhook_delivery", table =>
            {
                var states = string.Join(", ", WebhookDeliveryStates.All.Select(s => $"'{s}'"));
                table.HasCheckConstraint("ck_webhook_delivery_state", $"state IN ({states})");
            });
            entity.HasKey(e => e.DeliveryId).HasName("pk_webhook_delivery");
            entity.Property(e => e.DeliveryId).HasColumnName("delivery_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.SubscriptionId).HasColumnName("subscription_id");
            entity.Property(e => e.EventId).HasColumnName("event_id");
            entity.Property(e => e.EventType).HasColumnName("event_type");
            entity.Property(e => e.Payload).HasColumnName("payload").HasColumnType("jsonb");
            entity.Property(e => e.State).HasColumnName("state");
            entity.Property(e => e.Attempts).HasColumnName("attempts");
            entity.Property(e => e.LastStatusCode).HasColumnName("last_status_code");
            entity.Property(e => e.LastError).HasColumnName("last_error");
            entity.Property(e => e.NextAttemptAt).HasColumnName("next_attempt_at").HasColumnType("timestamptz");
            entity.Property(e => e.DeliveredAt).HasColumnName("delivered_at").HasColumnType("timestamptz");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            // A redelivered outbox event never queues a second delivery for the same subscription.
            entity.HasIndex(e => new { e.SubscriptionId, e.EventId }).IsUnique().HasDatabaseName("ux_webhook_delivery_event");
            entity.HasIndex(e => new { e.State, e.NextAttemptAt }).HasDatabaseName("ix_webhook_delivery_due");
        });

        modelBuilder.Entity<ClaimReportRow>(entity =>
        {
            entity.ToTable("claim_report", table => table.HasCheckConstraint("ck_claim_report_reporter", "party_id IS NOT NULL OR producer_code IS NOT NULL"));
            entity.HasKey(e => e.ReportId).HasName("pk_claim_report");
            entity.Property(e => e.ReportId).HasColumnName("report_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.ClaimId).HasColumnName("claim_id");
            entity.Property(e => e.ClaimNumber).HasColumnName("claim_number");
            entity.Property(e => e.PolicyId).HasColumnName("policy_id");
            entity.Property(e => e.PartyId).HasColumnName("party_id");
            entity.Property(e => e.ProducerCode).HasColumnName("producer_code");
            entity.Property(e => e.Channel).HasColumnName("channel");
            entity.Property(e => e.ReportedBy).HasColumnName("reported_by");
            entity.Property(e => e.ReportedAt).HasColumnName("reported_at").HasColumnType("timestamptz");
            entity.HasIndex(e => new { e.LegalEntityId, e.ClaimId }).IsUnique().HasDatabaseName("ux_claim_report_claim");
            entity.HasIndex(e => new { e.LegalEntityId, e.PartyId, e.ReportedAt }).HasDatabaseName("ix_claim_report_party");
        });

        modelBuilder.Entity<ClaimPayeeProposalRow>(entity =>
        {
            entity.ToTable("claim_payee_proposal", table =>
            {
                var states = string.Join(", ", ClaimPayeeProposalStatuses.All.Select(s => $"'{s}'"));
                var relationships = string.Join(", ", ClaimPayeeRelationships.All.Select(s => $"'{s}'"));
                table.HasCheckConstraint("ck_claim_payee_proposal_status", $"status IN ({states})");
                table.HasCheckConstraint("ck_claim_payee_proposal_relationship", $"relationship IN ({relationships})");
            });
            entity.HasKey(e => e.ProposalId).HasName("pk_claim_payee_proposal");
            entity.Property(e => e.ProposalId).HasColumnName("proposal_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.ClaimId).HasColumnName("claim_id");
            entity.Property(e => e.ClaimNumber).HasColumnName("claim_number");
            entity.Property(e => e.PartyId).HasColumnName("party_id");
            entity.Property(e => e.Relationship).HasColumnName("relationship");
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.TicketId).HasColumnName("ticket_id");
            entity.Property(e => e.CreatedBy).HasColumnName("created_by");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            entity.HasIndex(e => new { e.LegalEntityId, e.ClaimId, e.CreatedAt }).HasDatabaseName("ix_claim_payee_proposal_claim");
        });

        modelBuilder.Entity<PermissionMatrixEntryRow>(entity =>
        {
            entity.ToTable("permission_matrix_entry", table =>
            {
                var outcomes = string.Join(", ", MatrixOutcomes.All.Select(s => $"'{s}'"));
                table.HasCheckConstraint("ck_permission_matrix_entry_outcome", $"outcome IN ({outcomes})");
                table.HasCheckConstraint("ck_permission_matrix_entry_level", "level IN ('EU', 'COUNTRY', 'LE')");
                table.HasCheckConstraint("ck_permission_matrix_entry_max", "max_amount IS NULL OR max_amount >= 0");
            });
            entity.HasKey(e => e.EntryId).HasName("pk_permission_matrix_entry");
            entity.Property(e => e.EntryId).HasColumnName("entry_id");
            entity.Property(e => e.MatrixId).HasColumnName("matrix_id");
            entity.Property(e => e.TransactionType).HasColumnName("transaction_type");
            entity.Property(e => e.Channel).HasColumnName("channel");
            entity.Property(e => e.ActorType).HasColumnName("actor_type");
            entity.Property(e => e.ProductLine).HasColumnName("product_line");
            entity.Property(e => e.Outcome).HasColumnName("outcome");
            entity.Property(e => e.MaxAmount).HasColumnName("max_amount").HasColumnType("numeric(18,2)");
            entity.Property(e => e.Level).HasColumnName("level");
            entity.Property(e => e.Removed).HasColumnName("removed");
            entity.HasOne<PermissionMatrixRow>().WithMany().HasForeignKey(e => e.MatrixId).HasConstraintName("fk_permission_matrix_entry_matrix");
            entity.HasIndex(e => new { e.MatrixId, e.TransactionType, e.Channel, e.ActorType, e.ProductLine }).IsUnique().HasDatabaseName("ux_permission_matrix_entry_key");
        });
    }
}

/// <summary>A customer's declaration of the right of withdrawal (REQ-CHN-007, REQ-CHN-164..166).</summary>
internal sealed class WithdrawalRequestRow
{
    public Guid WithdrawalRequestId { get; set; }

    /// <summary>Business number issued by PLT numbering.</summary>
    public string RequestNumber { get; set; } = string.Empty;

    public LegalEntityId LegalEntityId { get; set; }

    public string Jurisdiction { get; set; } = string.Empty;

    public PolicyId PolicyId { get; set; }

    // TODO(hardening): declarant name, e-mail and reason are personal data; encrypt them with the data-protection envelope.
    public string DeclarantName { get; set; } = string.Empty;

    public string DeclarantEmail { get; set; } = string.Empty;

    public string? Reason { get; set; }

    /// <summary>WEB_DIRECT for the customer, STAFF for a declaration on behalf.</summary>
    public string Channel { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

    public Instant DeclaredAt { get; set; }

    public string DeclaredBy { get; set; } = string.Empty;

    public Instant ConcludedAt { get; set; }

    public int WindowDays { get; set; }

    /// <summary>The last second of the window (23:59:59 Europe/Athens of the last day).</summary>
    public Instant DeadlineAt { get; set; }

    /// <summary>SHA-256 of the confirmation token (the token itself is never stored).</summary>
    public string? TokenHash { get; set; }

    public Instant? TokenExpiresAt { get; set; }

    /// <summary>Platform time at the confirmation step (the legally relevant time).</summary>
    public Instant? ConfirmedAt { get; set; }

    public string? DeclineCode { get; set; }

    /// <summary>The reference POL receives as <c>channelRef</c> (equals the request number).</summary>
    public string ChannelRef { get; set; } = string.Empty;

    public Instant? PolSubmittedAt { get; set; }

    public Instant? ClosedAt { get; set; }

    public int RecordVersion { get; set; }
}

/// <summary>Design-time factory for <c>dotnet ef migrations add … --project src/CoreIns.Modules.Channels</c>.</summary>
internal sealed class ChannelsDbContextDesignTimeFactory : IDesignTimeDbContextFactory<ChannelsDbContext>
{
    public ChannelsDbContext CreateDbContext(string[] args) =>
        new(ModuleDbContextRegistration.MigrationOptions<ChannelsDbContext>("Host=localhost;Database=coreins_design;Username=design", ChannelsModule.Schema));
}

/// <summary>A version of the transaction-permission matrix of a legal entity (REQ-CHN-047..052). Maker-checker, effective-dated.</summary>
internal sealed class PermissionMatrixRow
{
    public Guid MatrixId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    /// <summary>1, 2, 3, ... per legal entity.</summary>
    public int VersionNo { get; set; }

    public string Status { get; set; } = MatrixStatuses.Draft;

    /// <summary>The scenario list the matrix is tested with (jsonb array).</summary>
    public string Scenarios { get; set; } = "[]";

    public string CreatedBy { get; set; } = string.Empty;

    public Instant CreatedAt { get; set; }

    public string LastEditedBy { get; set; } = string.Empty;

    public string? SubmittedBy { get; set; }

    public Instant? SubmittedAt { get; set; }

    public string? ApprovedBy { get; set; }

    public Instant? ApprovedAt { get; set; }

    /// <summary>When the matrix takes over; set by the checker. The newest SCHEDULED matrix whose time has come is in force.</summary>
    public Instant? EffectiveFrom { get; set; }
}

/// <summary>One entry of a matrix version. A dimension of <c>*</c> is the wildcard; EU and COUNTRY levels are final.</summary>
internal sealed class PermissionMatrixEntryRow
{
    public Guid EntryId { get; set; }

    public Guid MatrixId { get; set; }

    public string TransactionType { get; set; } = string.Empty;

    public string Channel { get; set; } = MatrixDims.Any;

    public string ActorType { get; set; } = MatrixDims.Any;

    public string ProductLine { get; set; } = MatrixDims.Any;

    public string Outcome { get; set; } = MatrixOutcomes.Deny;

    public decimal? MaxAmount { get; set; }

    public string Level { get; set; } = MatrixLevels.LegalEntity;

    /// <summary>A removed entry stays as a row (the app role has no DELETE); readers skip it.</summary>
    public bool Removed { get; set; }
}
