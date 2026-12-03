using CoreIns.Modules.Billing.Contracts.Events;
using CoreIns.Modules.Channels.Events;
using CoreIns.Modules.Channels.Services.Dsar;
using CoreIns.Modules.Claims.Contracts.Events;
using CoreIns.Modules.Policy.Contracts.Events;
using CoreIns.Platform.Contracts.Events;
using CoreIns.Platform.Events;
using CoreIns.SharedKernel.Dsar;
using CoreIns.Modules.Channels.Commands;
using CoreIns.Modules.Channels.Contracts.Api;
using CoreIns.Modules.Channels.Domain;
using CoreIns.Modules.Channels.Persistence;
using CoreIns.Modules.Channels.Services;
using CoreIns.Modules.Channels.Queries;
using CoreIns.Platform;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Persistence;
using CoreIns.SharedKernel.Identifiers;
using FluentValidation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CoreIns.Modules.Channels;

/// <summary>
/// Composition entry point of the Channels module (PRD-12 Channels).
/// The Host calls <see cref="AddChannelsModule"/>; the module registers its own services here.
/// SL6-CHN-WITHDRAW builds the customer withdrawal function (declare, confirm, get, list, close).
/// </summary>
public static class ChannelsModule
{
    /// <summary>PostgreSQL schema owned by this module. No other module reads it.</summary>
    public const string Schema = "chn";

    /// <summary>All PostgreSQL schemas owned by this module, created by the migrate job.</summary>
    public static IReadOnlyList<string> Schemas { get; } = [Schema];

    /// <summary>The module database for the migrate job: SELECT, INSERT, UPDATE for the app role (no DELETE).</summary>
    public static IReadOnlyList<ModuleDatabaseDefinition> Databases { get; } =
        [ModuleDbContextRegistration.Define<ChannelsDbContext>(ModuleCode.CHN, Schema)];

    /// <summary>Registers the module's services: DbContext, the withdrawal commands and queries, errors.</summary>
    public static IServiceCollection AddChannelsModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<ChannelsOptions>().Bind(configuration.GetSection(ChannelsOptions.Section)).ValidateDataAnnotations().ValidateOnStart();
        services.AddModuleDbContext<ChannelsDbContext>(Schema);
        services.AddSingleton<IDsarParticipant, ChannelsDsarParticipant>();
        services.AddScoped<WithdrawalReader>();
        services.AddScoped<CoreIns.Modules.Channels.Ai.TicketService>();
        services.AddScoped<PermissionMatrixService>();
        services.TryAddScoped<IWithdrawalPolicyPort, PolicyContractWithdrawalPort>();
        services.TryAddScoped<IWithdrawalNotifier, LoggingWithdrawalNotifier>();
        services.AddCommand<ResubmitWithdrawal, string, ResubmitWithdrawalHandler>(CommandDescriptor.For("chn.Withdrawal.resubmit") with { RequiresIdempotencyKey = false, Idempotent = false });
        services.AddSingleton<WithdrawalSweepRunner>();
        if (string.Equals(configuration["APP_ROLE"], "worker", StringComparison.OrdinalIgnoreCase))
        {
            services.AddHostedService<WithdrawalSweeper>();
        }

        services.AddScoped<IValidator<DeclareWithdrawal>, DeclareWithdrawalValidator>();
        services.AddCommandAuditor<DeclareWithdrawal, WithdrawalDeclareResponse, DeclareWithdrawalAuditor>();
        services.AddCommand<DeclareWithdrawal, WithdrawalDeclareResponse, DeclareWithdrawalHandler>(CommandDescriptor.For("chn.Withdrawal.declare"));

        services.AddScoped<IValidator<ConfirmWithdrawal>, ConfirmWithdrawalValidator>();
        services.AddCommandAuditor<ConfirmWithdrawal, WithdrawalConfirmResponse, ConfirmWithdrawalAuditor>();
        services.AddCommand<ConfirmWithdrawal, WithdrawalConfirmResponse, ConfirmWithdrawalHandler>(CommandDescriptor.For("chn.Withdrawal.confirm"));

        services.AddScoped<PortalScope>();
        services.AddScoped<PortalReader>();
        services.AddScoped<PortalBillingScope>();
        services.AddScoped<PortalBillingReader>();
        services.AddScoped<PortalDocumentReader>();
        services.AddScoped<PortalInbox>();
        services.AddScoped<PortalNotifier>();
        services.AddScoped<IValidator<MarkNotificationsRead>, MarkNotificationsReadValidator>();
        services.AddCommandAuditor<MarkNotificationsRead, NotificationMarkReadResponse, MarkNotificationsReadAuditor>();
        services.AddCommand<MarkNotificationsRead, NotificationMarkReadResponse, MarkNotificationsReadHandler>(CommandDescriptor.For("chn.Notification.markRead"));
        services.AddCommandAuditor<SetNotificationSubscription, NotificationSubscriptionSetResponse, SetNotificationSubscriptionAuditor>();
        services.AddCommand<SetNotificationSubscription, NotificationSubscriptionSetResponse, SetNotificationSubscriptionHandler>(CommandDescriptor.For("chn.NotificationSubscription.set"));
        services.AddScoped<PortalServicing>();
        services.AddScoped<PortalClaimReader>();
        services.AddScoped<PartnerScope>();
        services.AddScoped<PartnerClaimReader>();
        services.AddScoped<ClaimReporting>();
        services.AddScoped<PartnerServicing>();
        services.AddScoped<PartnerResourceReader>();
        services.AddScoped<PartnerBookLookup>();
        services.AddScoped<PartnerFinanceReader>();
        services.AddScoped<IValidator<CreatePartnerPaymentLink>, CreatePartnerPaymentLinkValidator>();
        services.AddCommandAuditor<CreatePartnerPaymentLink, PartnerInvoiceCreatePaymentLinkResponse, CreatePartnerPaymentLinkAuditor>();
        services.AddCommand<CreatePartnerPaymentLink, PartnerInvoiceCreatePaymentLinkResponse, CreatePartnerPaymentLinkHandler>(CommandDescriptor.For("chn.PartnerInvoice.createPaymentLink") with { SupportsDryRun = true });
        services.AddScoped<IValidator<ReportPartnerCollection>, ReportPartnerCollectionValidator>();
        services.AddCommandAuditor<ReportPartnerCollection, PartnerCollectionReportResponse, ReportPartnerCollectionAuditor>();
        services.AddCommand<ReportPartnerCollection, PartnerCollectionReportResponse, ReportPartnerCollectionHandler>(CommandDescriptor.For("chn.PartnerCollection.report") with { SupportsDryRun = true });
        services.AddScoped<IValidator<RequestPartnerVendorService>, RequestPartnerVendorServiceValidator>();
        services.AddCommandAuditor<RequestPartnerVendorService, PartnerVendorServiceRequestResponse, RequestPartnerVendorServiceAuditor>();
        services.AddCommand<RequestPartnerVendorService, PartnerVendorServiceRequestResponse, RequestPartnerVendorServiceHandler>(CommandDescriptor.For("chn.PartnerVendorService.request") with { SupportsDryRun = true });
        services.AddScoped<IValidator<SubmitPartnerVendorInvoice>, SubmitPartnerVendorInvoiceValidator>();
        services.AddCommandAuditor<SubmitPartnerVendorInvoice, PartnerVendorInvoiceSubmitResponse, SubmitPartnerVendorInvoiceAuditor>();
        services.AddCommand<SubmitPartnerVendorInvoice, PartnerVendorInvoiceSubmitResponse, SubmitPartnerVendorInvoiceHandler>(CommandDescriptor.For("chn.PartnerVendorInvoice.submit") with { SupportsDryRun = true });
        services.AddScoped<IValidator<CreatePartnerQuote>, CreatePartnerQuoteValidator>();
        services.AddCommandAuditor<CreatePartnerQuote, PartnerQuoteCreateResponse, CreatePartnerQuoteAuditor>();
        services.AddCommand<CreatePartnerQuote, PartnerQuoteCreateResponse, CreatePartnerQuoteHandler>(CommandDescriptor.For("chn.PartnerQuote.create") with { SupportsDryRun = true });
        services.AddScoped<IValidator<NewPartnerQuoteVersion>, NewPartnerQuoteVersionValidator>();
        services.AddCommandAuditor<NewPartnerQuoteVersion, PartnerQuoteNewVersionResponse, NewPartnerQuoteVersionAuditor>();
        services.AddCommand<NewPartnerQuoteVersion, PartnerQuoteNewVersionResponse, NewPartnerQuoteVersionHandler>(CommandDescriptor.For("chn.PartnerQuote.newVersion"));
        services.AddScoped<IValidator<RequestPartnerReferral>, RequestPartnerReferralValidator>();
        services.AddCommandAuditor<RequestPartnerReferral, PartnerQuoteRequestReferralResponse, RequestPartnerReferralAuditor>();
        services.AddCommand<RequestPartnerReferral, PartnerQuoteRequestReferralResponse, RequestPartnerReferralHandler>(CommandDescriptor.For("chn.PartnerQuote.requestReferral"));
        services.AddScoped<IValidator<BindPartnerQuote>, BindPartnerQuoteValidator>();
        services.AddCommandAuditor<BindPartnerQuote, PartnerQuoteBindResponse, BindPartnerQuoteAuditor>();
        services.AddCommand<BindPartnerQuote, PartnerQuoteBindResponse, BindPartnerQuoteHandler>(CommandDescriptor.For("chn.PartnerQuote.bind") with { SupportsDryRun = true });
        services.AddScoped<IValidator<ChangePartnerPolicy>, ChangePartnerPolicyValidator>();
        services.AddCommandAuditor<ChangePartnerPolicy, PartnerPolicyChangeResponse, ChangePartnerPolicyAuditor>();
        services.AddCommand<ChangePartnerPolicy, PartnerPolicyChangeResponse, ChangePartnerPolicyHandler>(CommandDescriptor.For("chn.PartnerPolicy.change") with { SupportsDryRun = true });
        services.AddScoped<IValidator<RequestPartnerCancellation>, RequestPartnerCancellationValidator>();
        services.AddCommandAuditor<RequestPartnerCancellation, PartnerPolicyRequestCancellationResponse, RequestPartnerCancellationAuditor>();
        services.AddCommand<RequestPartnerCancellation, PartnerPolicyRequestCancellationResponse, RequestPartnerCancellationHandler>(CommandDescriptor.For("chn.PartnerPolicy.requestCancellation") with { SupportsDryRun = true });
        services.AddScoped<IValidator<UploadPartnerDocument>, UploadPartnerDocumentValidator>();
        services.AddCommandAuditor<UploadPartnerDocument, PartnerDocumentUploadResponse, UploadPartnerDocumentAuditor>();
        services.AddCommand<UploadPartnerDocument, PartnerDocumentUploadResponse, UploadPartnerDocumentHandler>(CommandDescriptor.For("chn.PartnerDocument.upload"));
        services.AddScoped<IValidator<ReportPortalClaim>, ReportPortalClaimValidator>();
        services.AddCommandAuditor<ReportPortalClaim, PortalClaimReportResponse, ReportPortalClaimAuditor>();
        services.AddCommand<ReportPortalClaim, PortalClaimReportResponse, ReportPortalClaimHandler>(CommandDescriptor.For("chn.PortalClaim.report"));
        services.AddScoped<IValidator<ReportPartnerClaim>, ReportPartnerClaimValidator>();
        services.AddCommandAuditor<ReportPartnerClaim, PartnerClaimReportResponse, ReportPartnerClaimAuditor>();
        services.AddCommand<ReportPartnerClaim, PartnerClaimReportResponse, ReportPartnerClaimHandler>(CommandDescriptor.For("chn.PartnerClaim.report"));
        services.AddScoped<IValidator<ProposeClaimPayee>, ProposeClaimPayeeValidator>();
        services.AddCommandAuditor<ProposeClaimPayee, PortalClaimPayeeProposalResponse, ProposeClaimPayeeAuditor>();
        services.AddCommand<ProposeClaimPayee, PortalClaimPayeeProposalResponse, ProposeClaimPayeeHandler>(CommandDescriptor.For("chn.PortalClaim.proposePayee"));
        services.AddSingleton<IPartnerRateLimiter, FixedWindowPartnerRateLimiter>();
        services.AddScoped<PartnerAdminAccess>();
        services.AddScoped<PartnerFoundationReader>();
        services.AddScoped<ApiProductTransition>();
        services.AddScoped<ClientTransition>();
        services.TryAddSingleton<IWebhookTransport, HttpWebhookTransport>();
        services.AddScoped<Ai.AgentLogReader>();
        services.AddScoped<IValidator<StartCoView>, StartCoViewValidator>();
        services.AddScoped<IValidator<EndCoView>, EndCoViewValidator>();
        services.AddCommandAuditor<IssueCoViewConsent, CoViewConsentResponse, IssueCoViewConsentAuditor>();
        services.AddCommand<IssueCoViewConsent, CoViewConsentResponse, IssueCoViewConsentHandler>(CommandDescriptor.For("chn.CoView.consent"));
        services.AddCommandAuditor<StartCoView, CoViewStartResponse, StartCoViewAuditor>();
        services.AddCommand<StartCoView, CoViewStartResponse, StartCoViewHandler>(CommandDescriptor.For("chn.CoView.start"));
        services.AddCommandAuditor<EndCoView, CoViewEndResponse, EndCoViewAuditor>();
        services.AddCommand<EndCoView, CoViewEndResponse, EndCoViewHandler>(CommandDescriptor.For("chn.CoView.end"));
        services.AddScoped<WebhookSecretProtector>();
        services.AddScoped<WebhookSender>();
        services.AddScoped<WebhookEnqueuer>();
        services.AddSingleton<WebhookDeliveryRunner>();
        services.AddScoped<IValidator<CreateApiProduct>, CreateApiProductValidator>();
        services.AddCommand<CreateApiProduct, ApiProductCreateResponse, CreateApiProductHandler>(CommandDescriptor.For("chn.ApiProduct.create"));
        services.AddCommand<PublishApiProduct, ApiProductPublishResponse, PublishApiProductHandler>(CommandDescriptor.For("chn.ApiProduct.publish"));
        services.AddCommand<DeprecateApiProduct, ApiProductDeprecateResponse, DeprecateApiProductHandler>(CommandDescriptor.For("chn.ApiProduct.deprecate"));
        services.AddCommand<RetireApiProduct, ApiProductRetireResponse, RetireApiProductHandler>(CommandDescriptor.For("chn.ApiProduct.retire"));
        services.AddScoped<IValidator<RegisterPartner>, RegisterPartnerValidator>();
        services.AddCommand<RegisterPartner, PartnerRegisterResponse, RegisterPartnerHandler>(CommandDescriptor.For("chn.Partner.register"));
        services.AddScoped<IValidator<RequestClient>, RequestClientValidator>();
        services.AddCommand<RequestClient, ClientRequestResponse, RequestClientHandler>(CommandDescriptor.For("chn.Client.request"));
        services.AddCommand<ApproveClient, ClientApproveResponse, ApproveClientHandler>(CommandDescriptor.For("chn.Client.approve"));
        services.AddScoped<IValidator<SuspendClient>, SuspendClientValidator>();
        services.AddCommand<SuspendClient, ClientSuspendResponse, SuspendClientHandler>(CommandDescriptor.For("chn.Client.suspend"));
        services.AddScoped<IValidator<RevokeClient>, RevokeClientValidator>();
        services.AddCommand<RevokeClient, ClientRevokeResponse, RevokeClientHandler>(CommandDescriptor.For("chn.Client.revoke"));
        services.AddScoped<IValidator<SubscribeWebhook>, SubscribeWebhookValidator>();
        services.AddCommand<SubscribeWebhook, WebhookSubscribeResponse, SubscribeWebhookHandler>(CommandDescriptor.For("chn.Webhook.subscribe"));
        services.AddCommand<VerifyWebhook, WebhookVerifyResponse, VerifyWebhookHandler>(CommandDescriptor.For("chn.Webhook.verify"));
        services.AddCommand<PauseWebhook, WebhookPauseResponse, PauseWebhookHandler>(CommandDescriptor.For("chn.Webhook.pause"));
        services.AddCommand<ReplayWebhook, WebhookReplayResponse, ReplayWebhookHandler>(CommandDescriptor.For("chn.Webhook.replay"));
        services.AddEventHandler<RenewalOfferedV1, RenewalOfferedWebhookHandler>(EventDescriptor.From(RenewalOfferedV1.Descriptor), RenewalOfferedWebhookHandler.Name, ModuleCode.CHN);
        if (string.Equals(configuration["APP_ROLE"], "worker", StringComparison.OrdinalIgnoreCase))
        {
            services.AddHostedService<WebhookDispatcher>();
        }

        services.AddScoped<PortalContactReader>();
        services.AddScoped<IValidator<PreviewChange>, PreviewChangeValidator>();
        services.AddCommandAuditor<PreviewChange, ChangePreviewResponse, PreviewChangeAuditor>();
        services.AddCommand<PreviewChange, ChangePreviewResponse, PreviewChangeHandler>(CommandDescriptor.For("chn.Change.preview"));
        services.AddScoped<IValidator<ConfirmChange>, ConfirmChangeValidator>();
        services.AddCommandAuditor<ConfirmChange, ChangeConfirmResponse, ConfirmChangeAuditor>();
        services.AddCommand<ConfirmChange, ChangeConfirmResponse, ConfirmChangeHandler>(CommandDescriptor.For("chn.Change.confirm"));
        services.AddCommandAuditor<ReferChange, ChangeReferResponse, ReferChangeAuditor>();
        services.AddCommand<ReferChange, ChangeReferResponse, ReferChangeHandler>(CommandDescriptor.For("chn.Change.refer"));
        services.AddScoped<IValidator<AcceptPortalRenewal>, AcceptPortalRenewalValidator>();
        services.AddCommandAuditor<AcceptPortalRenewal, PortalRenewalAcceptResponse, AcceptPortalRenewalAuditor>();
        services.AddCommand<AcceptPortalRenewal, PortalRenewalAcceptResponse, AcceptPortalRenewalHandler>(CommandDescriptor.For("chn.PortalRenewal.accept"));
        services.AddCommandAuditor<DeclinePortalRenewal, PortalRenewalDeclineResponse, DeclinePortalRenewalAuditor>();
        services.AddCommand<DeclinePortalRenewal, PortalRenewalDeclineResponse, DeclinePortalRenewalHandler>(CommandDescriptor.For("chn.PortalRenewal.decline"));
        services.AddCommandAuditor<RequestPortalCancellation, PortalCancellationSubmitResponse, RequestPortalCancellationAuditor>();
        services.AddCommand<RequestPortalCancellation, PortalCancellationSubmitResponse, RequestPortalCancellationHandler>(CommandDescriptor.For("chn.PortalCancellation.submit"));
        services.AddScoped<IValidator<UpdatePortalContact>, UpdatePortalContactValidator>();
        services.AddCommandAuditor<UpdatePortalContact, PortalContactUpdateResponse, UpdatePortalContactAuditor>();
        services.AddCommand<UpdatePortalContact, PortalContactUpdateResponse, UpdatePortalContactHandler>(CommandDescriptor.For("chn.PortalContact.update"));
        services.AddScoped<IValidator<SendMessage>, SendMessageValidator>();
        services.AddCommandAuditor<SendMessage, MessageSendResponse, SendMessageAuditor>();
        services.AddCommand<SendMessage, MessageSendResponse, SendMessageHandler>(CommandDescriptor.For("chn.Message.send"));
        services.AddScoped<IValidator<ReplyToMessage>, ReplyToMessageValidator>();
        services.AddCommandAuditor<ReplyToMessage, MessageReplyResponse, ReplyToMessageAuditor>();
        services.AddCommand<ReplyToMessage, MessageReplyResponse, ReplyToMessageHandler>(CommandDescriptor.For("chn.Message.reply"));

        // Owner events -> in-app notifications (worker). The party to tell is resolved through the owner in-process contract.
        services.AddEventHandler<RenewalOfferedV1, RenewalOfferedNotificationHandler>(EventDescriptor.From(RenewalOfferedV1.Descriptor), RenewalOfferedNotificationHandler.Name, ModuleCode.CHN);
        services.AddEventHandler<InvoiceIssuedV1, InvoiceIssuedNotificationHandler>(EventDescriptor.From(InvoiceIssuedV1.Descriptor), InvoiceIssuedNotificationHandler.Name, ModuleCode.CHN);
        services.AddEventHandler<ClaimUpdatedV1, ClaimUpdatedNotificationHandler>(EventDescriptor.From(ClaimUpdatedV1.Descriptor), ClaimUpdatedNotificationHandler.Name, ModuleCode.CHN);
        services.AddScoped<IValidator<LinkPortalIdentity>, LinkPortalIdentityValidator>();
        services.AddCommandAuditor<LinkPortalIdentity, PortalIdentityLinkResponse, LinkPortalIdentityAuditor>();
        services.AddCommand<LinkPortalIdentity, PortalIdentityLinkResponse, LinkPortalIdentityHandler>(CommandDescriptor.For("chn.PortalIdentity.link"));
        services.AddScoped<IValidator<UnlinkPortalIdentity>, UnlinkPortalIdentityValidator>();
        services.AddCommandAuditor<UnlinkPortalIdentity, PortalIdentityLinkResponse, UnlinkPortalIdentityAuditor>();
        services.AddCommand<UnlinkPortalIdentity, PortalIdentityLinkResponse, UnlinkPortalIdentityHandler>(CommandDescriptor.For("chn.PortalIdentity.unlink"));

        services.AddScoped<JourneyService>();
        services.AddScoped<CoViewAttemptRecorder>();
        services.AddScoped<CoreIns.Platform.Persistence.ITransactionParticipant>(sp => sp.GetRequiredService<CoViewAttemptRecorder>());
        services.AddScoped<QuoteStarter>();
        services.TryAddSingleton<IBotProtection, DefaultBotProtection>();
        services.AddScoped<IValidator<StartJourney>, StartJourneyValidator>();
        services.AddCommandAuditor<StartJourney, JourneyStartResponse, StartJourneyAuditor>();
        services.AddCommand<StartJourney, JourneyStartResponse, StartJourneyHandler>(CommandDescriptor.For("chn.Journey.start"));
        services.AddScoped<IValidator<SaveJourney>, SaveJourneyValidator>();
        services.AddCommandAuditor<SaveJourney, JourneySaveResponse, SaveJourneyAuditor>();
        services.AddCommand<SaveJourney, JourneySaveResponse, SaveJourneyHandler>(CommandDescriptor.For("chn.Journey.save"));
        services.AddCommandAuditor<ResumeJourney, JourneyResumeResponse, ResumeJourneyAuditor>();
        services.AddCommand<ResumeJourney, JourneyResumeResponse, ResumeJourneyHandler>(CommandDescriptor.For("chn.Journey.resume"));
        services.AddCommandAuditor<AbandonJourney, JourneyAbandonResponse, AbandonJourneyAuditor>();
        services.AddCommand<AbandonJourney, JourneyAbandonResponse, AbandonJourneyHandler>(CommandDescriptor.For("chn.Journey.abandon"));
        services.AddScoped<IValidator<StartMotorQuote>, StartMotorQuoteValidator>();
        services.AddCommandAuditor<StartMotorQuote, QuoteStartMotorResponse, StartMotorQuoteAuditor>();
        services.AddCommand<StartMotorQuote, QuoteStartMotorResponse, StartMotorQuoteHandler>(CommandDescriptor.For("chn.Quote.startMotor"));
        services.AddScoped<IValidator<StartHomeQuote>, StartHomeQuoteValidator>();
        services.AddCommandAuditor<StartHomeQuote, QuoteStartHomeResponse, StartHomeQuoteAuditor>();
        services.AddCommand<StartHomeQuote, QuoteStartHomeResponse, StartHomeQuoteHandler>(CommandDescriptor.For("chn.Quote.startHome"));
        services.AddScoped<IValidator<ConfirmPurchase>, ConfirmPurchaseValidator>();
        services.AddCommandAuditor<ConfirmPurchase, PurchaseConfirmResponse, ConfirmPurchaseAuditor>();
        services.AddCommand<ConfirmPurchase, PurchaseConfirmResponse, ConfirmPurchaseHandler>(CommandDescriptor.For("chn.Purchase.confirm"));

        services.AddCommand<CloseWithdrawal, WithdrawalCloseResponse, CloseWithdrawalHandler>(CommandDescriptor.For("chn.Withdrawal.close"));

        services.AddErrorDefinitions(Errors);
        return services;
    }

    /// <summary>Status, bilingual title and description of every CHN-ERR code the withdrawal function raises (RFC 9457, D-API-15).</summary>
    internal static ErrorDefinition[] Errors { get; } =
    [
        ErrorDefinition.For(ModuleCode.CHN, "NOT-FOUND", 404, "Δεν βρέθηκε", "Not found")
            .Describe("Η εγγραφή δεν υπάρχει στη νομική σας οντότητα.", "The record does not exist in your legal entity."),
        ErrorDefinition.For(ModuleCode.CHN, "TOKEN-INVALID", 422, "Μη έγκυρος κωδικός επιβεβαίωσης", "The confirmation token is not valid")
            .Describe("Ο κωδικός επιβεβαίωσης δεν ταιριάζει ή έχει λήξει.", "The confirmation token does not match or has expired."),
        ErrorDefinition.For(ModuleCode.CHN, "RIGHT-EXPIRED", 422, "Το δικαίωμα υπαναχώρησης έχει λήξει", "The right of withdrawal has expired")
            .Describe("Η προθεσμία υπαναχώρησης έχει παρέλθει.", "The withdrawal period has passed."),
        ErrorDefinition.For(ModuleCode.CHN, "WRONG-STATE", 409, "Μη επιτρεπτή κατάσταση", "The request is in the wrong state")
            .Describe("Το αίτημα δεν μπορεί να κλείσει από την τρέχουσα κατάστασή του.", "The request cannot be closed from its current state."),
        ErrorDefinition.For(ModuleCode.CHN, "TICKET-EXPIRED", 422, "Το δελτίο επιβεβαίωσης έχει λήξει", "The confirmation ticket has expired")
            .Describe("Το δελτίο δεν μπορεί πλέον να εγκριθεί ή να απορριφθεί.", "The ticket can no longer be approved or rejected."),
        ErrorDefinition.For(ModuleCode.CHN, "TICKET-STALE", 409, "Το δελτίο έχει ήδη κριθεί", "The ticket has already been decided")
            .Describe("Το δελτίο έχει ήδη εγκριθεί ή απορριφθεί.", "The ticket was already approved or rejected."),
        ErrorDefinition.For(ModuleCode.CHN, "UNKNOWN-TRANSACTION", 422, "Άγνωστος τύπος συναλλαγής", "Unknown transaction type")
            .Describe("Ο τύπος συναλλαγής δεν υπάρχει στον κατάλογο.", "The transaction type is not in the catalogue."),
        ErrorDefinition.For(ModuleCode.CHN, "FINAL-ENTRY", 422, "Οριστική εγγραφή πίνακα", "Final matrix entry")
            .Describe("Οι εγγραφές ΕΕ και χώρας δεν μπορούν να αλλάξουν.", "EU and country entries cannot be changed."),
        ErrorDefinition.For(ModuleCode.CHN, "SCENARIO-FAILED", 422, "Αποτυχία σεναρίου", "Scenario failed")
            .Describe("Ένα σενάριο δεν έδωσε το αναμενόμενο αποτέλεσμα.", "A scenario did not give the expected outcome."),
        ErrorDefinition.For(ModuleCode.CHN, "INVALID-ENTRY", 422, "Μη έγκυρη εγγραφή", "Invalid entry")
            .Describe("Η εγγραφή ή το σενάριο δεν είναι έγκυρο.", "The entry or scenario is not valid."),
        ErrorDefinition.For(ModuleCode.CHN, "SELF-APPROVAL", 403, "Δεν επιτρέπεται αυτοέγκριση", "You cannot approve your own work")
            .Describe("Ο δημιουργός ή υποβάλλων δεν μπορεί να εγκρίνει τον πίνακα.", "The person who prepared or submitted the matrix cannot approve it."),
        ErrorDefinition.For(ModuleCode.CHN, "IDENTITY-LINKED", 409, "Η ταυτότητα είναι ήδη συνδεδεμένη", "The identity is already linked")
            .Describe("Η ταυτότητα ή ο πελάτης έχει ήδη ενεργό σύνδεσμο. Αποσυνδέστε τον πρώτα.", "The identity or the party already has a live link; unlink it first."),
        ErrorDefinition.For(ModuleCode.CHN, "SELF-LINK", 403, "Δεν επιτρέπεται αυτοσύνδεση", "You cannot link your own identity")
            .Describe("Δεν μπορείτε να συνδέσετε τη δική σας ταυτότητα με πελάτη.", "You cannot link your own sign-in identity to a party."),
        ErrorDefinition.For(ModuleCode.CHN, "NOT-PERMITTED", 403, "Δεν επιτρέπεται", "Not permitted")
            .Describe("Δεν έχετε δικαίωμα να κάνετε αυτή την ενέργεια.", "You are not permitted to do this."),
        ErrorDefinition.For(ModuleCode.CHN, "CODE-TAKEN", 409, "Ο κωδικός χρησιμοποιείται ήδη", "The code is already taken")
            .Describe("Υπάρχει ήδη εγγραφή με αυτόν τον κωδικό ή το ίδιο υποκείμενο διακριτικού.", "A record with this code or token subject already exists."),
        ErrorDefinition.For(ModuleCode.CHN, "ENDPOINT-NOT-HTTPS", 422, "Μη αποδεκτό σημείο webhook", "The webhook endpoint is not acceptable")
            .Describe("Το σημείο webhook πρέπει να είναι διεύθυνση https σε δημόσιο διακομιστή.", "The webhook endpoint must be an https address on a public host."),
        ErrorDefinition.For(ModuleCode.CHN, "VERIFY-FAILED", 422, "Η επαλήθευση του webhook απέτυχε", "Webhook verification failed")
            .Describe("Το σημείο δεν απάντησε στο δοκιμαστικό αίτημα με κατάσταση 2xx.", "The endpoint did not answer the verification ping with a 2xx status."),
        ErrorDefinition.For(ModuleCode.CHN, "CERTIFICATE-INVALID", 422, "Μη έγκυρο πιστοποιητικό", "The certificate is not valid")
            .Describe("Το αποτύπωμα πιστοποιητικού πρέπει να είναι τιμή SHA-256 (64 δεκαεξαδικοί χαρακτήρες).", "The certificate thumbprint must be a SHA-256 value (64 hex characters)."),
        ErrorDefinition.For(ModuleCode.CHN, "RATE-LIMITED", 429, "Υπέρβαση ορίου αιτημάτων", "Rate limit exceeded", retryable: true)
            .Describe("Ο πελάτης ξεπέρασε το όριο αιτημάτων του προϊόντος API ανά λεπτό.", "The client exceeded the per-minute request limit of its API product."),
        ErrorDefinition.For(ModuleCode.CHN, "CODE-EXPIRED", 422, "Ο κωδικός συναίνεσης έληξε", "The consent code has expired")
            .Describe("Ο κωδικός συναίνεσης δεν είναι έγκυρος, έχει ήδη χρησιμοποιηθεί ή έχει λήξει.", "The consent code is not valid, was already used or has expired."),
        ErrorDefinition.For(ModuleCode.CHN, "JOURNEY-EXPIRED", 410, "Η διαδρομή έχει λήξει", "The journey has expired")
            .Describe("Η αποθηκευμένη διαδρομή δεν μπορεί πλέον να συνεχιστεί. Ξεκινήστε νέα.", "The saved journey can no longer be resumed; start a new one."),
        ErrorDefinition.For(ModuleCode.CHN, "QUOTE-STALE", 409, "Η προσφορά έχει λήξει", "The quote has lapsed")
            .Describe("Η προσφορά δεν ισχύει πλέον. Ζητήστε νέα τιμή.", "The quote is no longer valid; get a new price."),
        ErrorDefinition.For(ModuleCode.CHN, "PRICE-CHANGED", 409, "Η τιμή ή η έκδοση άλλαξε", "The price or version changed")
            .Describe("Η τιμή ή η έκδοση που επιβεβαιώσατε δεν είναι αυτή της προσφοράς.", "The price or version you confirmed is not the one of the quote."),
        ErrorDefinition.For(ModuleCode.CHN, "SIGN-IN-REQUIRED", 403, "Απαιτείται σύνδεση", "Sign-in required")
            .Describe("Συνδεθείτε για να λάβετε τιμή.", "Sign in to get a price."),
        ErrorDefinition.For(ModuleCode.CHN, "BOT-CHECK-FAILED", 403, "Ο έλεγχος ρομπότ απέτυχε", "The bot check failed")
            .Describe("Δεν επαληθεύτηκε ότι είστε άνθρωπος.", "The caller was not verified as a person."),
        ErrorDefinition.For(ModuleCode.CHN, "CODE-LOCKED", 429, "Πάρα πολλές λανθασμένες προσπάθειες", "Too many wrong codes", retryable: true)
            .Describe("Έγιναν πάρα πολλές λανθασμένες προσπάθειες κωδικού συναίνεσης. Δοκιμάστε ξανά σε λίγα λεπτά.", "Too many wrong consent codes were entered; try again in a few minutes."),
        ErrorDefinition.For(ModuleCode.CHN, "HUMAN-REQUIRED", 403, "Απαιτείται άνθρωπος", "A person is required")
            .Describe("Μόνο φυσικό πρόσωπο μπορεί να κάνει αυτή την ενέργεια.", "Only a person can do this."),
    ];
}
