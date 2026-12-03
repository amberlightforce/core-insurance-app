using CoreIns.Modules.Migration.Services;
using CoreIns.Platform.Commands;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;

namespace CoreIns.Modules.Migration.Commands;

/// <summary>mig.Enquiry.get as an audited read: it changes nothing, but a legacy view carries personal data, so every call is audited.</summary>
internal sealed record EnquiryGet(string? Party, string? PolicyKey, string? ClaimKey) : ICommand<EnquiryResponse>;

internal sealed class EnquiryGetHandler(MigrationArchiveReader reader) : ICommandHandler<EnquiryGet, EnquiryResponse>
{
    public Task<Result<EnquiryResponse>> HandleAsync(EnquiryGet command, CancellationToken cancellationToken) =>
        reader.EnquireAsync(command.Party, command.PolicyKey, command.ClaimKey, cancellationToken);
}

/// <summary>Audit facts of the enquiry: the legacy keys asked for (not personal data) and whether the answer was degraded.</summary>
internal sealed class EnquiryGetAuditor : ICommandAuditor<EnquiryGet, EnquiryResponse>
{
    public CommandAuditFacts Describe(EnquiryGet command, Result<EnquiryResponse>? result)
    {
        var keys = BusinessKeys.Empty;
        foreach (var (name, value) in new[] { ("party", command.Party), ("policyKey", command.PolicyKey), ("claimKey", command.ClaimKey) })
        {
            if (!string.IsNullOrWhiteSpace(value) && value.Trim().Length <= 200)
            {
                keys = keys.With(name, value.Trim());
            }
        }

        return new CommandAuditFacts { BusinessKeys = keys };
    }
}
