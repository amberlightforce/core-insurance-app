using CoreIns.Platform.Ai;
using CoreIns.Platform.Approvals;
using CoreIns.Platform.Contracts.Api;
using CoreIns.Platform.DeadLetters;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Authorization;
using CoreIns.Platform.Authority;
using CoreIns.Platform.MigrationImport;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Configuration;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Events;
using CoreIns.Platform.Jobs;
using CoreIns.Platform.Identity;
using CoreIns.Platform.Numbering;
using CoreIns.Platform.Persistence;
using CoreIns.Platform.Retention;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel.Identifiers;
using FluentValidation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace CoreIns.Platform;

/// <summary>
/// Composition entry point of the Platform (PRD-14): time service, request context, unit of work, transactional
/// outbox and dispatcher, audit, idempotency, Problem Details, authority framework and configuration runtime.
/// The Host calls <see cref="AddPlatformModule"/> before any business module. Modules then register, from their own
/// <c>Add&lt;X&gt;Module</c>: their DbContext (<c>AddModuleDbContext</c>), commands (<c>AddCommand</c>), event handlers
/// (<c>AddEventHandler</c>), authority types (<see cref="AddAuthorityType"/>) and error definitions
/// (<see cref="AddErrorDefinitions"/>).
/// </summary>
public static class PlatformModule
{
    /// <summary>PostgreSQL schema owned by the platform (outbox, audit, idempotency; configuration, flags and calendars later).</summary>
    public const string Schema = PlatformDbContext.SchemaName;

    /// <summary>All PostgreSQL schemas owned by the platform, created by the migrate job.</summary>
    public static IReadOnlyList<string> Schemas { get; } = [Schema];

    /// <summary>The platform's database for the migrate job: EF Core migrations of <c>plt</c> and the application role's privileges.</summary>
    public static IReadOnlyList<ModuleDatabaseDefinition> Databases { get; } =
    [
        new ModuleDatabaseDefinition(
            ModuleCode.PLT,
            Schema,
            connectionString => ModuleDbContextRegistration.CreateForMigration<PlatformDbContext>(connectionString, Schema),
            PlatformGrants),
    ];

    /// <summary>Registers platform services (every app role).</summary>
    public static IServiceCollection AddPlatformModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddHostedService<BusinessTimeZoneStartupCheck>();
        services.AddOptions<StampOptions>().Bind(configuration.GetSection(StampOptions.Section));
        services.AddOptions<OutboxOptions>().Bind(configuration.GetSection(OutboxOptions.Section));
        services.AddOptions<AuthorityOptions>().Bind(configuration.GetSection(AuthorityOptions.Section));
        services.AddSingleton<IPostConfigureOptions<AuthorityOptions>>(sp => new PostConfigureOptions<AuthorityOptions>(
            Options.DefaultName, options => AuthorityOptions.DropIllustrativeIn(options, sp.GetService<IHostEnvironment>())));

        services.TryAddSingleton<IClock>(sp => configuration[ClockConfiguration.ModeKey] is { Length: > 0 }
            ? ClockConfiguration.Create(configuration, sp.GetRequiredService<IHostEnvironment>(), sp.GetService<IClockOffsetSource>())
            : SystemClock.Instance);

        // Libraries written against the BCL TimeProvider (e.g. data protection key rings) follow IClock too.
        services.TryAddSingleton<TimeProvider>(sp => new ClockTimeProvider(sp.GetRequiredService<IClock>()));

        services.TryAddScoped<RequestContext>();
        services.TryAddScoped<DbSession>();
        services.TryAddScoped<OutboxStaging>();
        services.AddScoped<ITransactionParticipant>(sp => sp.GetRequiredService<OutboxStaging>());
        services.TryAddScoped<AuditStaging>();
        services.AddScoped<ITransactionParticipant>(sp => sp.GetRequiredService<AuditStaging>());
        services.TryAddScoped<IAuditWriter>(sp => sp.GetRequiredService<AuditStaging>());
        services.TryAddScoped<IEventPublisher, EventPublisher>();

        services.TryAddSingleton<EventHandlerRegistry>();
        services.TryAddSingleton<OutboxProcessor>();
        services.TryAddSingleton<OutboxReplayService>();
        services.TryAddSingleton<AuditChainVerifier>();

        services.TryAddSingleton<ErrorCatalog>();
        services.TryAddSingleton<ProblemDetailsMapper>();
        services.AddExceptionHandler<CoreInsExceptionHandler>();

        services.TryAddSingleton<IAuthorityTypeRegistry, AuthorityTypeRegistry>();
        services.TryAddSingleton<ConfiguredAuthorityService>();
        services.TryAddSingleton<IAuthorityService>(sp => sp.GetRequiredService<ConfiguredAuthorityService>());
        services.TryAddSingleton<IAuthorityGrantReader>(sp => sp.GetRequiredService<ConfiguredAuthorityService>());
        services.TryAddSingleton<IConfigurationResolver, InMemoryConfigurationResolver>();

        // Legal entity directory (D-CON-33; MKT registry later), permissions (REQ-PLT-075/079 subset), numbering (REQ-PLT-014).
        services.TryAddSingleton<ILegalEntityDirectory, StampLegalEntityDirectory>();
        services.AddOptions<PermissionOptions>().Bind(configuration.GetSection(PermissionOptions.Section));
        services.TryAddSingleton<IPermissionEvaluator, ConfiguredPermissionEvaluator>();
        services.TryAddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
        services.AddSingleton<IAuthorizationHandler, PermissionHandler>();
        services.AddOptions<NumberingOptions>().Bind(configuration.GetSection(NumberingOptions.Section))
            .Validate(o => o.Validate().Count == 0, "Platform:Numbering is invalid (see NumberingOptions.Validate).")
            .ValidateOnStart();
        services.TryAddSingleton<INumberFormat, CoreNumberFormat>();
        services.TryAddSingleton<NumberBlockCache>();
        services.TryAddScoped<NumberingService>();
        services.TryAddScoped<INumberingService>(sp => sp.GetRequiredService<NumberingService>());
        services.AddErrorDefinitions(
            ErrorDefinition.For(ModuleCode.PLT, NumberingErrors.RangeExhausted, 422, "Η σειρά αρίθμησης εξαντλήθηκε", "The numbering series is exhausted")
                .Describe("Δεν απομένουν αριθμοί στη σειρά· ο διαχειριστής πρέπει να ορίσει νέα σειρά.", "No number is left in the series; an administrator must define a new series."),
            ErrorDefinition.For(ModuleCode.PLT, NumberingErrors.UnknownScheme, 500, "Δεν έχει οριστεί σειρά αρίθμησης", "No numbering series is defined")
                .Describe("Ο τύπος αναγνωριστικού δεν έχει ορισμό σειράς στις ρυθμίσεις της πλατφόρμας.", "The identifier type has no series definition in the platform settings."));
        services.AddApprovals();
        services.AddUserDirectory();
        services.AddIdentityAccess(configuration);
        services.AddPlatformImports(configuration);
        services.AddRetention();
        services.AddDeadLetters(configuration);
        services.AddOperations();
        services.AddNumberOperations();
        services.AddJobs();
        services.AddAuditApi();
        services.AddAiControlPlane();
        services.AddSupportAuthorityTypes();
        services.AddAuthorityOperations();
        return services;
    }

    /// <summary>
    /// The maker-checker service (REQ-PLT-004, SL2-PLT subset): <c>plt.Approval.request/decide</c> through the command
    /// pipeline, the reads, the in-process contract <see cref="IPlatformApprovalService"/> and the PLT-ERR definitions.
    /// </summary>
    private static IServiceCollection AddApprovals(this IServiceCollection services)
    {
        services.AddScoped<IValidator<RequestApproval>, RequestApprovalValidator>();
        services.AddCommandAuditor<RequestApproval, ApprovalRequestResponse, RequestApprovalAuditor>();
        services.AddCommand<RequestApproval, ApprovalRequestResponse, RequestApprovalHandler>(CommandDescriptor.For("plt.Approval.request"));

        services.AddScoped<IValidator<DecideApproval>, DecideApprovalValidator>();
        services.AddCommandAuditor<DecideApproval, ApprovalDecideResponse, DecideApprovalAuditor>();
        services.AddCommand<DecideApproval, ApprovalDecideResponse, DecideApprovalHandler>(CommandDescriptor.For("plt.Approval.decide"));

        services.AddScoped<IValidator<WithdrawApproval>, WithdrawApprovalValidator>();
        services.AddCommandAuditor<WithdrawApproval, ApprovalWithdrawResponse, WithdrawApprovalAuditor>();
        services.AddCommand<WithdrawApproval, ApprovalWithdrawResponse, WithdrawApprovalHandler>(CommandDescriptor.For("plt.Approval.withdraw"));
        services.AddScoped<IValidator<RegisterApprovalType>, RegisterApprovalTypeValidator>();
        services.AddCommandAuditor<RegisterApprovalType, ApprovalTypeRegisterResponse, RegisterApprovalTypeAuditor>();
        services.AddCommand<RegisterApprovalType, ApprovalTypeRegisterResponse, RegisterApprovalTypeHandler>(CommandDescriptor.For("plt.ApprovalType.register"));
        services.TryAddScoped<ApprovalQueries>();
        services.TryAddSingleton<OwnerDecidedApprovalTypes>();
        services.TryAddScoped<IPlatformApprovalService, PlatformApprovalService>();
        services.AddErrorDefinitions(ErrorDefinition.For(ModuleCode.PLT, "NOT-OWNER", 403, "Το αίτημα ανήκει σε άλλο τομέα", "The request belongs to another module")
            .Describe("Μόνο εντολή του υπεύθυνου τομέα μπορεί να αποσύρει το αίτημα.", "Only a command of the owning module can withdraw the request."));
        services.AddErrorDefinitions(
            ErrorDefinition.For(ModuleCode.PLT, ApprovalErrors.SelfApproval, 403, "Δεν μπορείτε να εγκρίνετε δικό σας αίτημα", "You cannot decide your own request")
                .Describe("Ο συντάκτης ενός αιτήματος δεν μπορεί να το αποφασίσει· απαιτείται άλλος εξουσιοδοτημένος χρήστης (τέσσερα μάτια).", "The maker of a request cannot decide it; another authorised user must (four eyes)."),
            ErrorDefinition.For(ModuleCode.PLT, ApprovalErrors.EditorCannotApprove, 403, "Όποιος επεξεργάστηκε το περιεχόμενο δεν μπορεί να το εγκρίνει", "An editor of the content cannot decide it")
                .Describe("Έχετε υποβάλει προηγούμενη έκδοση του ίδιου περιεχομένου· απαιτείται άλλος εξουσιοδοτημένος χρήστης.", "You submitted an earlier version of the same content; another authorised user must decide."),
            ErrorDefinition.For(ModuleCode.PLT, ApprovalErrors.CheckerMustBeHuman, 422, "Την απόφαση παίρνει μόνο πρόσωπο", "Only a person can decide")
                .Describe("Υπηρεσίες και πράκτορες τεχνητής νοημοσύνης δεν μπορούν να εγκρίνουν ή να απορρίψουν αιτήματα.", "Services and AI agents can never approve or reject a request."),
            ErrorDefinition.For(ModuleCode.PLT, ApprovalErrors.Stale, 409, "Το αίτημα έγκρισης άλλαξε στο μεταξύ", "The approval request changed meanwhile")
                .Describe("Το αίτημα αποφασίστηκε ή αντικαταστάθηκε, ή το περιεχόμενο άλλαξε μετά τον έλεγχό σας. Φορτώστε το ξανά.", "The request was decided or superseded, or its content changed after you reviewed it. Reload it."),
            ErrorDefinition.For(ModuleCode.PLT, ApprovalErrors.HashMismatch, 422, "Το περιεχόμενο διαφέρει από αυτό που εγκρίθηκε", "The content differs from what was approved")
                .Describe("Η εκτέλεση επιτρέπεται μόνο για το περιεχόμενο που εγκρίθηκε (ίδιο αποτύπωμα SHA-256).", "Execution is allowed only for the approved content (same SHA-256 hash)."),
            ErrorDefinition.For(ModuleCode.PLT, ApprovalErrors.OwnerDecided, 409, "Η έγκριση γίνεται στην οθόνη του υπεύθυνου τομέα", "Decided in the owning module")
                .Describe("Αυτός ο τύπος αιτήματος εγκρίνεται ή απορρίπτεται μόνο από την οθόνη του τομέα που τον κατέχει (π.χ. επιστροφές χρημάτων από τη χρέωση), όχι από τα εισερχόμενα εγκρίσεων.", "This request type is approved or rejected only in the screen of the module that owns it (for example refunds in billing), not in the approvals inbox."),
            ErrorDefinition.For(ModuleCode.PLT, ApprovalErrors.SubjectMismatch, 422, "Η έγκριση αφορά άλλο αντικείμενο", "The approval is for another subject")
                .Describe("Το αίτημα έγκρισης είναι άλλου τύπου ή αφορά άλλο αντικείμενο από αυτό που εκτελείται.", "The approval request is of another type or for another subject than the one being executed."));
        return services;
    }

    /// <summary>The audit query, export and verify API (BO-PLT-01).</summary>
    private static IServiceCollection AddAuditApi(this IServiceCollection services)
    {
        services.TryAddSingleton<AuditQueries>();
        services.AddCommandAuditor<ExportAudit, AuditExportResponse, ExportAuditAuditor>();
        services.AddCommand<ExportAudit, AuditExportResponse, ExportAuditHandler>(CommandDescriptor.For("plt.Audit.export"));
        services.AddCommandAuditor<VerifyAudit, AuditVerifyResponse, VerifyAuditAuditor>();
        services.AddCommand<VerifyAudit, AuditVerifyResponse, VerifyAuditHandler>(CommandDescriptor.For("plt.Audit.verify"));
        services.AddErrorDefinitions(ErrorDefinition.For(ModuleCode.PLT, AuditApiErrors.RangeTooLarge, 422, "Το εύρος είναι πολύ μεγάλο", "The range is too large")
            .Describe("Το εύρος ημερομηνιών που ζητήθηκε υπερβαίνει το μέγιστο που επιτρέπεται για τη λειτουργία.", "The requested date range exceeds the maximum the operation allows."));
        return services;
    }

    /// <summary>The dead-letter API (NX-OT-14): list, get and replay of parked outbox messages.</summary>
    private static IServiceCollection AddDeadLetters(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<DeadLetterOptions>().Bind(configuration.GetSection(DeadLetterOptions.Section));
        services.TryAddSingleton<DeadLetterQueries>();
        services.AddScoped<IValidator<ReplayDeadLetters>, ReplayDeadLettersValidator>();
        services.AddCommandAuditor<ReplayDeadLetters, DeadLetterReplayResponse, ReplayDeadLettersAuditor>();
        services.AddCommand<ReplayDeadLetters, DeadLetterReplayResponse, ReplayDeadLettersHandler>(CommandDescriptor.For("plt.DeadLetter.replay") with { SupportsDryRun = true });
        services.AddScoped<IValidator<DiscardDeadLetters>, DiscardDeadLettersValidator>();
        services.AddCommandAuditor<DiscardDeadLetters, DeadLetterDiscardResponse, DiscardDeadLettersAuditor>();
        services.AddCommand<DiscardDeadLetters, DeadLetterDiscardResponse, DiscardDeadLettersHandler>(CommandDescriptor.For("plt.DeadLetter.discard") with { SupportsDryRun = true });
        services.AddErrorDefinitions(ErrorDefinition.For(ModuleCode.PLT, DeadLetterErrors.DiscardApprovalRequired, 422, "Απαιτείται έγκριση για την απόρριψη", "Approval is required to discard")
            .Describe("Το μήνυμα είναι παρκαρισμένο για περισσότερο από το όριο ημερών· η απόρριψη απαιτεί εγκεκριμένο αίτημα από άλλον χρήστη.", "The dead letter has been parked longer than the threshold; discarding needs an Approved request decided by someone else."));
        services.AddErrorDefinitions(ErrorDefinition.For(ModuleCode.PLT, DeadLetterErrors.Resolved, 409, "Το μήνυμα έχει ήδη επιλυθεί", "The dead letter is already resolved")
            .Describe("Όλα τα μηνύματα που ζητήθηκαν έχουν ήδη επαναληφθεί ή απορριφθεί· δεν γίνεται καμία ενέργεια.", "Every requested dead letter was already replayed or discarded; nothing was done."));
        return services;
    }

    /// <summary>Consumer replay, exchange search, file transfers, schema registry and manual outbox publish (BO-PLT-04).</summary>
    private static IServiceCollection AddOperations(this IServiceCollection services)
    {
        services.TryAddSingleton<OperationsStore>();
        services.AddScoped<IValidator<ReplayConsumer>, ReplayConsumerValidator>();
        services.AddCommandAuditor<ReplayConsumer, ConsumerReplayResponse, ReplayConsumerAuditor>();
        services.AddCommand<ReplayConsumer, ConsumerReplayResponse, ReplayConsumerHandler>(CommandDescriptor.For("plt.Consumer.replay") with { SupportsDryRun = true });
        services.AddScoped<IValidator<RetryTransfers>, RetryTransfersValidator>();
        services.AddCommandAuditor<RetryTransfers, TransferRetryResponse, RetryTransfersAuditor>();
        services.AddCommand<RetryTransfers, TransferRetryResponse, RetryTransfersHandler>(CommandDescriptor.For("plt.Transfer.retry"));
        services.AddScoped<IValidator<RegisterSchema>, RegisterSchemaValidator>();
        services.AddCommandAuditor<RegisterSchema, SchemaRegisterResponse, RegisterSchemaAuditor>();
        services.AddCommand<RegisterSchema, SchemaRegisterResponse, RegisterSchemaHandler>(CommandDescriptor.For("plt.Schema.register"));
        services.AddScoped<IValidator<CheckSchema>, CheckSchemaValidator>();
        services.AddCommand<CheckSchema, SchemaCheckResponse, CheckSchemaHandler>(CommandDescriptor.For("plt.Schema.check") with { RequiresIdempotencyKey = false, Idempotent = false, Audited = false });
        services.AddScoped<IValidator<PublishOutbox>, PublishOutboxValidator>();
        services.AddCommandAuditor<PublishOutbox, OutboxPublishResponse, PublishOutboxAuditor>();
        services.AddCommand<PublishOutbox, OutboxPublishResponse, PublishOutboxHandler>(CommandDescriptor.For("plt.Outbox.publish"));
        services.AddErrorDefinitions(
            ErrorDefinition.For(ModuleCode.PLT, OperationsErrors.TestTenantOnly, 403, "Μόνο για δοκιμαστικό φορέα", "Test tenants only")
                .Describe("Η λειτουργία επιτρέπεται μόνο σε δοκιμαστικό νομικό φορέα (κωδικός που τελειώνει σε -TEST).", "The operation is only available on a test tenant (a legal entity code ending in -TEST)."),
            ErrorDefinition.For(ModuleCode.PLT, OperationsErrors.EventTypeNotAllowed, 422, "Ο τύπος γεγονότος δεν επιτρέπεται", "The event type is not allowed")
                .Describe("Μόνο τα γεγονότα της λίστας λειτουργιών μπορούν να δημοσιευθούν χειροκίνητα.", "Only the events on the operations allow-list can be published by hand."),
            ErrorDefinition.For(ModuleCode.PLT, OperationsErrors.Incompatible, 422, "Το σχήμα δεν είναι συμβατό", "The schema is not compatible")
                .Describe("Η νέα έκδοση αφαιρεί πεδίο, αλλάζει τύπο ή προσθέτει υποχρεωτικό πεδίο σε σχέση με την τελευταία έκδοση.", "The new version removes a property, changes a type or adds a required property compared with the latest version."),
            ErrorDefinition.For(ModuleCode.PLT, OperationsErrors.NotRetryable, 422, "Η μεταφορά δεν μπορεί να επαναληφθεί", "The transfer cannot be retried")
                .Describe("Μόνο μεταφορές σε κατάσταση Failed μπορούν να επαναληφθούν.", "Only transfers in status Failed can be retried."));
        return services;
    }

    /// <summary>Reserve, void and next over REST (BO-PLT-09).</summary>
    private static IServiceCollection AddNumberOperations(this IServiceCollection services)
    {
        services.AddScoped<IValidator<NextNumber>, NextNumberValidator>();
        services.AddCommandAuditor<NextNumber, NumberNextResponse, NextNumberAuditor>();
        services.AddCommand<NextNumber, NumberNextResponse, NextNumberHandler>(CommandDescriptor.For("plt.Number.next"));
        services.AddScoped<IValidator<ReserveNumbers>, ReserveNumbersValidator>();
        services.AddCommandAuditor<ReserveNumbers, NumberReserveResponse, ReserveNumbersAuditor>();
        services.AddCommand<ReserveNumbers, NumberReserveResponse, ReserveNumbersHandler>(CommandDescriptor.For("plt.Number.reserve") with { SupportsDryRun = true });
        services.AddScoped<IValidator<VoidNumber>, VoidNumberValidator>();
        services.AddCommandAuditor<VoidNumber, NumberVoidResponse, VoidNumberAuditor>();
        services.AddCommand<VoidNumber, NumberVoidResponse, VoidNumberHandler>(CommandDescriptor.For("plt.Number.void"));
        services.AddErrorDefinitions(
            ErrorDefinition.For(ModuleCode.PLT, NumberOperationErrors.Format, 422, "Ο αριθμός δεν ακολουθεί τη μορφή της σειράς", "The number does not follow the series format")
                .Describe("Ο αριθμός πρέπει να έχει το πρόθεμα, το έτος (για ετήσιες σειρές) και το πλάτος της σειράς.", "The number must carry the prefix, the year (yearly series) and the width of the series."),
            ErrorDefinition.For(ModuleCode.PLT, NumberOperationErrors.InUse, 422, "Ο αριθμός είναι πίσω από τον μετρητή της σειράς", "The number is behind the series counter")
                .Describe("Ο αριθμός μπορεί να έχει ήδη εκδοθεί· δεν καταχωρείται ως χρησιμοποιημένος.", "The number may already be issued; it is not registered as used."),
            ErrorDefinition.For(ModuleCode.PLT, NumberOperationErrors.NotIssued, 422, "Ο αριθμός δεν έχει εκδοθεί", "The number has not been issued")
                .Describe("Μόνο εκδομένος αριθμός μπορεί να ακυρωθεί.", "Only an issued number can be voided."),
            ErrorDefinition.For(ModuleCode.PLT, NumberOperationErrors.VoidNotAllowed, 422, "Η σειρά δεν επιτρέπει ακύρωση αριθμού", "The series cannot void a number")
                .Describe("Μόνο σειρές χωρίς κενά (gapless) ακυρώνουν αριθμούς.", "Only gapless series void numbers."),
            ErrorDefinition.For(ModuleCode.PLT, NumberOperationErrors.AlreadyVoided, 409, "Ο αριθμός έχει ήδη ακυρωθεί", "The number is already void")
                .Describe("Ο αριθμός έχει ήδη σημειωθεί ως άκυρος.", "The number is already marked void."));
        return services;
    }

    /// <summary>The job catalogue, runner, store and the <c>plt.Job.*</c> commands (BO-PLT-09). The Host supplies the <see cref="IJobScheduler"/>.</summary>
    private static IServiceCollection AddJobs(this IServiceCollection services)
    {
        services.TryAddSingleton<JobStore>();
        services.TryAddSingleton<JobCatalogue>();
        services.TryAddScoped<JobRunner>();
        services.AddSingleton<IPlatformJob, AuditVerifyJob>();
        services.AddScoped<IValidator<RunJob>, RunJobValidator>();
        services.AddCommandAuditor<RunJob, JobRunResponse, RunJobAuditor>();
        services.AddCommand<RunJob, JobRunResponse, RunJobHandler>(CommandDescriptor.For("plt.Job.run"));
        services.AddScoped<IValidator<StopJob>, StopJobValidator>();
        services.AddCommandAuditor<StopJob, JobStopResponse, StopJobAuditor>();
        services.AddCommand<StopJob, JobStopResponse, StopJobHandler>(CommandDescriptor.For("plt.Job.stop"));
        services.AddScoped<IValidator<ScheduleJob>, ScheduleJobValidator>();
        services.AddCommandAuditor<ScheduleJob, JobScheduleResponse, ScheduleJobAuditor>();
        services.AddCommand<ScheduleJob, JobScheduleResponse, ScheduleJobHandler>(CommandDescriptor.For("plt.Job.schedule"));
        services.AddErrorDefinitions(
            ErrorDefinition.For(ModuleCode.PLT, JobErrors.NotRunnable, 422, "Η εργασία δεν μπορεί να εκτελεστεί", "The job cannot be run")
                .Describe("Η εργασία δεν είναι καταχωρισμένη, εκτελείται ήδη ή ο χρονοπρογραμματιστής δεν είναι διαθέσιμος.", "The job is not registered, is already queued or running, or the scheduler is unavailable."),
            ErrorDefinition.For(ModuleCode.PLT, "EXPRESSION-TYPE", 422, "Η έκφραση δεν ελέγχεται τύπων", "The expression does not type-check")
                .Describe("Η έκφραση έχει συντακτικό ή τυπικό σφάλμα· οι διαγνώσεις δίνουν θέση και κωδικό.", "The expression has a syntax or type error; the diagnostics give position and code."),
            ErrorDefinition.For(ModuleCode.PLT, "EXPRESSION-COST", 422, "Η έκφραση ξεπερνά τα όρια κόστους", "The expression exceeds its cost limits")
                .Describe("Η έκφραση ξεπέρασε το όριο βημάτων, χρόνου, μεγέθους ή βάθους.", "The expression exceeded its step, time, size or depth limit."),
            ErrorDefinition.For(ModuleCode.PLT, "EXPRESSION-EVALUATION", 422, "Η αποτίμηση της έκφρασης απέτυχε", "The expression could not be evaluated")
                .Describe("Η αποτίμηση απέτυχε (π.χ. διαίρεση με μηδέν ή τιμή null)· δεν επιστρέφεται μερικό αποτέλεσμα.", "Evaluation failed (for example division by zero or a null value); no partial result is returned."));
        return services;
    }

    /// <summary>Runs the outbox dispatcher as a hosted service (worker role only).</summary>
    public static IServiceCollection AddOutboxDispatcher(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddHostedService<OutboxDispatcherService>();
        return services;
    }

    /// <summary>Registers an authority type owned by a module (<c>plt.AuthorityType.register</c> at build time).</summary>
    public static IServiceCollection AddAuthorityType(this IServiceCollection services, AuthorityTypeDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(definition);
        services.AddSingleton(definition);
        return services;
    }

    /// <summary>Registers a module's error definitions (status, localized title, retryable) for Problem Details.</summary>
    public static IServiceCollection AddErrorDefinitions(this IServiceCollection services, params ErrorDefinition[] definitions)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(definitions);
        foreach (var definition in definitions)
        {
            services.AddSingleton(definition);
        }

        return services;
    }

    /// <summary>
    /// Privileges of the application role on <c>plt</c> (run by the migrate job after migrating): read/write on the
    /// operational tables, <b>INSERT and SELECT only</b> on <c>plt.audit_event</c> (D-ARC-15; a trigger also refuses
    /// UPDATE, DELETE and TRUNCATE for every role) and <b>SELECT only</b> on <c>plt.audit_chain_head</c>. The head is
    /// created and locked through the SECURITY DEFINER function <c>plt.audit_chain_lock(date)</c> and advanced only by the
    /// SECURITY DEFINER insert trigger on <c>plt.audit_event</c>, which refuses a row that does not extend the chain.
    /// </summary>
    public static IReadOnlyList<string> PlatformGrants(string appRole) =>
    [
        $"REVOKE ALL ON ALL TABLES IN SCHEMA {Schema} FROM {appRole}",
        $"GRANT SELECT, INSERT, UPDATE, DELETE ON {Schema}.outbox_message, {Schema}.aggregate_sequence, {Schema}.processed_event, "
            + $"{Schema}.outbox_dead_letter, {Schema}.event_archive, {Schema}.idempotency_record TO {appRole}",
        $"GRANT SELECT, INSERT, UPDATE ON {Schema}.number_series, {Schema}.data_key TO {appRole}",

        // AI control plane (SL6-PLT-AI): registry, toggles, kill switches and the interaction log; never deleted.
        $"GRANT SELECT, INSERT, UPDATE ON {Schema}.ai_feature, {Schema}.ai_toggle, {Schema}.ai_kill_switch, {Schema}.ai_interaction TO {appRole}",
        // Feature flags by legal entity and role (BO-PLT-10): values are upserted by plt.FeatureFlag.set; rows are never deleted.
        $"GRANT SELECT, INSERT, UPDATE ON {Schema}.feature_flag TO {appRole}",

        // Approval requests: no DELETE; a decided request is frozen by trigger (decided once, REQ-PLT-114).
        $"GRANT SELECT, INSERT, UPDATE ON {Schema}.approval_request TO {appRole}",
        // Approval type catalogue (BO-PLT-02): administrator-registered, never deleted.
        $"GRANT SELECT, INSERT, UPDATE ON {Schema}.approval_type TO {appRole}",
        // User directory and role assignments (BO-PLT-05): never deleted (revoked/disabled instead).
        $"GRANT SELECT, INSERT, UPDATE ON {Schema}.user_profile, {Schema}.role_assignment TO {appRole}",
        // External users, privileged access and agent scopes (BO-PLT-06): never deleted (ended, expired or superseded instead); grants and delegations are append-only.
        $"GRANT SELECT, INSERT, UPDATE ON {Schema}.external_user, {Schema}.external_invitation, {Schema}.privileged_access TO {appRole}",
        $"GRANT SELECT, INSERT ON {Schema}.external_user_link, {Schema}.agent_scope_grant, {Schema}.agent_delegation TO {appRole}",
        // Migration imports (BO-PLT-11): the legacy cross-reference, imported authority grants and identity invitations; never deleted.
        $"GRANT SELECT, INSERT, UPDATE ON {Schema}.migration_xref, {Schema}.imported_authority_grant, {Schema}.identity_invitation TO {appRole}",
        // Retention catalogue, legal holds and erasure runs (BO-PLT-07): never deleted (holds are released, runs are history).
        $"GRANT SELECT, INSERT, UPDATE ON {Schema}.retention_dataset, {Schema}.legal_hold TO {appRole}",
        $"GRANT SELECT, INSERT ON {Schema}.retention_run TO {appRole}",
        // Dev clock offset (D-SL3-12): never deleted (trigger); only read/advanced when the Development dev clock is registered.
        $"GRANT SELECT, UPDATE ON {Schema}.dev_clock TO {appRole}",
        // Platform operations (BO-PLT-04): the schema registry is append-only; the exchange log and file transfers are written by their adapters.
        $"GRANT SELECT, INSERT ON {Schema}.schema_registry TO {appRole}",
        // Number reservations and voids (BO-PLT-09) are append-only; job runs and schedules are written by the api and the worker.
        $"GRANT SELECT, INSERT ON {Schema}.number_reservation, {Schema}.number_void TO {appRole}",
        $"GRANT SELECT, INSERT, UPDATE ON {Schema}.job_run, {Schema}.job_schedule TO {appRole}",
        // Stored authority checks (BO-PLT-03): written by plt.Authority.check, attached once by plt.Authority.attachDecision; never deleted.
        $"GRANT SELECT, INSERT, UPDATE ON {Schema}.authority_check TO {appRole}",
        $"GRANT SELECT, INSERT, UPDATE ON {Schema}.message_exchange, {Schema}.file_transfer TO {appRole}",
        $"GRANT SELECT, INSERT ON {Schema}.audit_event TO {appRole}",
        $"GRANT SELECT ON {Schema}.audit_chain_head TO {appRole}",
        $"REVOKE ALL ON FUNCTION {Schema}.audit_chain_lock(date) FROM PUBLIC",
        $"GRANT EXECUTE ON FUNCTION {Schema}.audit_chain_lock(date) TO {appRole}",
        $"GRANT EXECUTE ON FUNCTION {Schema}.pfc_fallback_approval_verified(uuid, uuid, uuid, text, text, text, text, timestamptz, text[]) TO {appRole}",
        $"GRANT EXECUTE ON FUNCTION {Schema}.market_activation_approval_verified(uuid, uuid, uuid, text, text, text, text, timestamptz, text[]) TO {appRole}",
        $"GRANT EXECUTE ON FUNCTION {Schema}.ri_contract_approval_verified(uuid, uuid, uuid, text, text, text, text[]) TO {appRole}",
        $"GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA {Schema} TO {appRole}",
    ];
}
