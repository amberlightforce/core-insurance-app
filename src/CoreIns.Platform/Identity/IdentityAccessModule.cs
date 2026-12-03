using CoreIns.Platform.Commands;
using CoreIns.Platform.Contracts.Api;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel.Identifiers;
using FluentValidation;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CoreIns.Platform.Identity;

/// <summary>Registration of external users, privileged access and agent tokens (BO-PLT-06).</summary>
internal static class IdentityAccessModule
{
    public static IServiceCollection AddIdentityAccess(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<IdentityAccessOptions>().Bind(configuration.GetSection(IdentityAccessOptions.Section));

        // Elevation: the roles of an approved window join the principal on every request; an expired or revoked window adds nothing.
        services.AddTransient<IClaimsTransformation, ElevationClaimsTransformation>();
        services.TryAddSingleton<PrivilegedAccessSweepRunner>();
        if (string.Equals(configuration["APP_ROLE"], "worker", StringComparison.OrdinalIgnoreCase))
        {
            services.AddHostedService<PrivilegedAccessSweeper>();
        }

        services.AddScoped<ExternalIdentityRedemption>();

        // The invitation and recovery responses carry a one-time secret: neither the command nor the HTTP layer stores them for replay.
        services.AddScoped<IValidator<InviteExternalUser>, InviteExternalUserValidator>();
        services.AddCommandAuditor<InviteExternalUser, ExternalUserInviteResponse, InviteExternalUserAuditor>();
        services.AddCommand<InviteExternalUser, ExternalUserInviteResponse, InviteExternalUserHandler>(CommandDescriptor.For("plt.ExternalUser.invite") with { Idempotent = false, RequiresIdempotencyKey = false });
        services.AddScoped<IValidator<RegisterExternalUser>, RegisterExternalUserValidator>();
        services.AddCommandAuditor<RegisterExternalUser, ExternalUserRegisterResponse, RegisterExternalUserAuditor>();
        services.AddCommand<RegisterExternalUser, ExternalUserRegisterResponse, RegisterExternalUserHandler>(CommandDescriptor.For("plt.ExternalUser.register"));
        services.AddScoped<IValidator<LinkExternalUser>, LinkExternalUserValidator>();
        services.AddCommandAuditor<LinkExternalUser, ExternalUserLinkResponse, LinkExternalUserAuditor>();
        services.AddCommand<LinkExternalUser, ExternalUserLinkResponse, LinkExternalUserHandler>(CommandDescriptor.For("plt.ExternalUser.link"));
        services.AddScoped<IValidator<RecoverExternalUser>, RecoverExternalUserValidator>();
        services.AddCommandAuditor<RecoverExternalUser, ExternalUserRecoverResponse, RecoverExternalUserAuditor>();
        services.AddCommand<RecoverExternalUser, ExternalUserRecoverResponse, RecoverExternalUserHandler>(CommandDescriptor.For("plt.ExternalUser.recover") with { Idempotent = false, RequiresIdempotencyKey = false });

        services.AddScoped<IValidator<RequestPrivilegedAccess>, RequestPrivilegedAccessValidator>();
        services.AddCommandAuditor<RequestPrivilegedAccess, PrivilegedAccessRequestResponse, RequestPrivilegedAccessAuditor>();
        services.AddCommand<RequestPrivilegedAccess, PrivilegedAccessRequestResponse, RequestPrivilegedAccessHandler>(CommandDescriptor.For("plt.PrivilegedAccess.request"));
        services.AddScoped<IValidator<ApprovePrivilegedAccess>, ApprovePrivilegedAccessValidator>();
        services.AddCommandAuditor<ApprovePrivilegedAccess, PrivilegedAccessApproveResponse, ApprovePrivilegedAccessAuditor>();
        services.AddCommand<ApprovePrivilegedAccess, PrivilegedAccessApproveResponse, ApprovePrivilegedAccessHandler>(CommandDescriptor.For("plt.PrivilegedAccess.approve"));
        services.AddScoped<IValidator<RevokePrivilegedAccess>, RevokePrivilegedAccessValidator>();
        services.AddCommandAuditor<RevokePrivilegedAccess, PrivilegedAccessRevokeResponse, RevokePrivilegedAccessAuditor>();
        services.AddCommand<RevokePrivilegedAccess, PrivilegedAccessRevokeResponse, RevokePrivilegedAccessHandler>(CommandDescriptor.For("plt.PrivilegedAccess.revoke"));

        services.AddScoped<IValidator<GrantAgentScope>, GrantAgentScopeValidator>();
        services.AddCommandAuditor<GrantAgentScope, TokenGrantAgentScopeResponse, GrantAgentScopeAuditor>();
        services.AddCommand<GrantAgentScope, TokenGrantAgentScopeResponse, GrantAgentScopeHandler>(CommandDescriptor.For("plt.Token.grantAgentScope"));
        services.AddScoped<IValidator<ExchangeToken>, ExchangeTokenValidator>();
        services.AddCommandAuditor<ExchangeToken, TokenExchangeResponse, ExchangeTokenAuditor>();
        services.AddCommand<ExchangeToken, TokenExchangeResponse, ExchangeTokenHandler>(CommandDescriptor.For("plt.Token.exchange"));

        services.AddErrorDefinitions(
            ErrorDefinition.For(ModuleCode.PLT, IdentityAccessErrors.VerificationFailed, 422, "Η επαλήθευση απέτυχε", "Verification failed")
                .Describe("Ο κωδικός δεν είναι έγκυρος, έχει ήδη χρησιμοποιηθεί ή έχει λήξει· ζητήστε νέα πρόσκληση.", "The code is not valid, was already used or has expired; ask for a new invitation."),
            ErrorDefinition.For(ModuleCode.PLT, IdentityAccessErrors.ExternalUserExists, 409, "Η ταυτότητα έχει ήδη εγγραφεί", "The identity is already registered")
                .Describe("Αυτή η ταυτότητα έχει ήδη λογαριασμό εξωτερικού χρήστη· χρησιμοποιήστε τη σύνδεση για περαιτέρω πρόσκληση.", "This identity already has an external user; use link for a further invitation."),
            ErrorDefinition.For(ModuleCode.PLT, IdentityAccessErrors.ExternalRoleNotAllowed, 422, "Ο ρόλος δεν επιτρέπεται για εξωτερικούς χρήστες", "The role is not allowed for external users")
                .Describe("Μια πρόσκληση μπορεί να δώσει μόνο ρόλους πελάτη ή πρακτορείου, ποτέ ρόλους προσωπικού ή διαχειριστή.", "An invitation can only hand out customer or agency roles, never staff or administrator roles."),
            ErrorDefinition.For(ModuleCode.PLT, IdentityAccessErrors.ReviewerConflict, 409, "Ο αιτών δεν μπορεί να εγκρίνει το αίτημά του", "The requester cannot approve their own request")
                .Describe("Την ανύψωση πρόσβασης την εγκρίνει δεύτερο πρόσωπο, όχι αυτός που τη ζήτησε.", "A second person approves the elevation, not the one who asked for it."),
            ErrorDefinition.For(ModuleCode.PLT, IdentityAccessErrors.ApproverNotBaseRole, 403, "Η έγκριση απαιτεί μόνιμο ρόλο", "Approval needs a standing role")
                .Describe("Όποιος εγκρίνει πρέπει να έχει το δικαίωμα από την υπηρεσία ταυτότητας και όχι από προσωρινή ανύψωση.", "The approver must hold the authority from the identity provider, not from a temporary elevation."),
            ErrorDefinition.For(ModuleCode.PLT, IdentityAccessErrors.RoleNotElevatable, 422, "Ο ρόλος δεν επιτρέπεται για προσωρινή ανύψωση", "The role cannot be held through an elevation")
                .Describe("Μόνο οι ρόλοι της λίστας ανύψωσης μπορούν να αποδοθούν προσωρινά.", "Only roles on the elevation list can be held temporarily."),
            ErrorDefinition.For(ModuleCode.PLT, IdentityAccessErrors.RoleAlreadyHeld, 422, "Ο ρόλος υπάρχει ήδη", "The role is already held")
                .Describe("Έχετε ήδη τον ρόλο, μόνιμα ή μέσω ισχύουσας ανύψωσης.", "You already hold the role, permanently or through an elevation in force."),
            ErrorDefinition.For(ModuleCode.PLT, IdentityAccessErrors.AccessOpen, 409, "Υπάρχει ήδη ανοιχτό αίτημα ανύψωσης", "An elevation is already open")
                .Describe("Υπάρχει ήδη αίτημα σε εξέλιξη ή ισχύουσα ανύψωση για τον ίδιο ρόλο.", "A request is pending or an elevation is in force for the same role."),
            ErrorDefinition.For(ModuleCode.PLT, IdentityAccessErrors.AgentClientNotRegistered, 422, "Η εφαρμογή δεν είναι δηλωμένος πράκτορας", "The client is not a registered agent")
                .Describe("Η εφαρμογή Entra δεν περιλαμβάνεται στους δηλωμένους πράκτορες του περιβάλλοντος.", "The Entra application is not among the agent applications registered for this environment."),
            ErrorDefinition.For(ModuleCode.PLT, IdentityAccessErrors.AgentInvalidScope, 422, "Μη έγκυρο πεδίο εξουσιοδότησης", "Invalid scope")
                .Describe("Το πεδίο δεν έχει χορηγηθεί στον πράκτορα ή δεν επιτρέπεται ποτέ σε πράκτορες (έγκριση, απόφαση, διαχείριση).", "The scope was not granted to the agent, or is never allowed for agents (approve, decide, administer)."),
            ErrorDefinition.For(ModuleCode.PLT, IdentityAccessErrors.AgentActorRequired, 403, "Απαιτείται εφαρμογή πράκτορα", "An agent application is required")
                .Describe("Μόνο δηλωμένη εφαρμογή (υπηρεσία ή πράκτορας) ζητά εξουσιοδότηση ενέργειας εκ μέρους χρήστη.", "Only a registered application (service or agent) asks to act for a user."),
            ErrorDefinition.For(ModuleCode.PLT, IdentityAccessErrors.DelegationInvalid, 403, "Μη έγκυρη εξουσιοδότηση ενέργειας", "The delegation cannot be used")
                .Describe("Η εξουσιοδότηση (X-Delegation-Id) δεν υπάρχει, έχει λήξει, δεν ανήκει στην εφαρμογή ή δεν καλύπτει την ενέργεια.", "The delegation (X-Delegation-Id) is unknown, expired, not yours or does not cover the operation."));
        return services;
    }
}
