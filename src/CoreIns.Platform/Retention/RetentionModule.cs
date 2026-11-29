using CoreIns.Platform.Authority;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Contracts.Api;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Platform.Retention;

/// <summary>Registration of the retention catalogue, legal holds and the platform data-subject operations (BO-PLT-07).</summary>
internal static class RetentionModule
{
    public static IServiceCollection AddRetention(this IServiceCollection services)
    {
        services.AddSingleton<HoldQueries>();
        services.AddScoped<RetentionQueries>();
        services.AddScoped<IPlatformLegalHoldService, PlatformLegalHoldService>();

        services.AddScoped<IValidator<RegisterDataset>, RegisterDatasetValidator>();
        services.AddCommandAuditor<RegisterDataset, RetentionRegisterDatasetResponse, RegisterDatasetAuditor>();
        services.AddCommand<RegisterDataset, RetentionRegisterDatasetResponse, RegisterDatasetHandler>(
            CommandDescriptor.For("plt.Retention.registerDataset") with { SupportsDryRun = true });
        services.AddScoped<IValidator<ScheduleRetention>, ScheduleRetentionValidator>();
        services.AddCommandAuditor<ScheduleRetention, RetentionScheduleResponse, ScheduleRetentionAuditor>();
        services.AddCommand<ScheduleRetention, RetentionScheduleResponse, ScheduleRetentionHandler>(CommandDescriptor.For("plt.Retention.schedule"));
        services.AddScoped<IValidator<ApplyHold>, ApplyHoldValidator>();
        services.AddCommandAuditor<ApplyHold, LegalHoldApplyResponse, ApplyHoldAuditor>();
        services.AddCommand<ApplyHold, LegalHoldApplyResponse, ApplyHoldHandler>(CommandDescriptor.For("plt.LegalHold.apply"));
        services.AddScoped<IValidator<ReleaseHold>, ReleaseHoldValidator>();
        services.AddCommandAuditor<ReleaseHold, LegalHoldReleaseResponse, ReleaseHoldAuditor>();
        services.AddCommand<ReleaseHold, LegalHoldReleaseResponse, ReleaseHoldHandler>(CommandDescriptor.For("plt.LegalHold.release"));
        services.AddScoped<IValidator<ExecuteErasure>, ExecuteErasureValidator>();
        services.AddCommandAuditor<ExecuteErasure, ErasureExecuteResponse, ExecuteErasureAuditor>();
        services.AddCommand<ExecuteErasure, ErasureExecuteResponse, ExecuteErasureHandler>(CommandDescriptor.For("plt.Erasure.execute") with { SupportsDryRun = true });
        services.AddCommandAuditor<ExportSubject, SubjectExportResponse, ExportSubjectAuditor>();

        // The export holds personal data: no idempotency record may keep it (SL-0 review M1), so no key is required either.
        services.AddCommand<ExportSubject, SubjectExportResponse, ExportSubjectHandler>(CommandDescriptor.For("plt.Subject.export") with { Idempotent = false });
        services.AddScoped<IValidator<ExportRor>, ExportRorValidator>();
        services.AddCommand<ExportRor, RorExportResponse, ExportRorHandler>(CommandDescriptor.For("plt.Ror.export"));

        // A retention schedule change is an approval type with its own authority type (no dimensions): held by Platform.Admin in plt.json.
        services.AddAuthorityType(new AuthorityTypeDefinition(
            AuthorityTypeCode.Parse(RetentionErrors.ScheduleType), ModuleCode.PLT, new LocalizedText("Αλλαγή χρόνου διατήρησης", "Retention schedule change"), []));

        services.AddErrorDefinitions(
            ErrorDefinition.For(ModuleCode.PLT, RetentionErrors.Held, 422, "Τα δεδομένα βρίσκονται υπό νομική δέσμευση", "The data is under a legal hold")
                .Describe("Ενεργή νομική δέσμευση καλύπτει το υποκείμενο· η διαγραφή απορρίπτεται μέχρι την άρση της.", "An active legal hold covers the subject; erasure is refused until it is released."),
            ErrorDefinition.For(ModuleCode.PLT, RetentionErrors.TemplateInvalid, 422, "Μη έγκυρο πρότυπο", "The template is not valid")
                .Describe("Ο κωδικός προτύπου του μητρώου πληροφοριών δεν είναι έγκυρος.", "The register of information template code is not valid."));
        return services;
    }
}
