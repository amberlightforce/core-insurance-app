using System.Globalization;
using System.Text;
using CoreIns.Modules.Documents.Contracts.Api;
using CoreIns.Modules.Documents.Domain;
using CoreIns.Modules.Documents.Persistence;
using CoreIns.Modules.Documents.Queries;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Time;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.Extensions.Options;

namespace CoreIns.Modules.Documents.Commands;

/// <summary>
/// <c>doc.Ipid.get</c> (BO-DOC-08): the current IPID (insurance product information document) of a product version, offering and language.
/// A query for the caller; the first request after a new approved template version renders and archives it, later ones return the same archive entry.
/// <para>TODO(hardening): the product version is not checked against PRD (no Product contract port for it yet); the IPID text is generic per template scope.</para>
/// </summary>
internal sealed record PublishIpid(ProductVersionNumber ProductVersion, string Product, string Offering, string Language) : ICommand<IpidGetResponse>;

internal sealed class PublishIpidHandler(
    DocumentsDbContext db,
    RequestContext context,
    ILegalEntityDirectory legalEntities,
    IClock clock,
    TemplateCatalogue catalogue,
    IpidReader reader,
    IOptions<DocumentsOptions> options) : ICommandHandler<PublishIpid, IpidGetResponse>
{
    /// <summary>The path of the stored bytes (<c>doc.Archive.download</c>).</summary>
    internal static string LinkFor(Guid archiveId) => $"/api/doc/v1/archives/{archiveId:D}/content";

    public async Task<Result<IpidGetResponse>> HandleAsync(PublishIpid command, CancellationToken cancellationToken)
    {
        if (!Templates.IsLanguage(command.Language))
        {
            return DomainError.Of(ModuleCode.DOC, "LANGUAGE-NOT-APPROVED", $"Language '{command.Language}' is not approved for the IPID (el, en).");
        }

        if (string.IsNullOrWhiteSpace(command.Product) || string.IsNullOrWhiteSpace(command.Offering))
        {
            return DomainError.Of(ModuleCode.DOC, "PAYLOAD-INVALID", "product and offering are required.");
        }

        var legalEntity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var now = clock.Now;
        var today = now.ToBusinessDate(options.Value.Zone);
        var template = await catalogue.ResolveLetterAsync(new TemplateScope(Templates.Ipid, today.Value, command.Product), cancellationToken).ConfigureAwait(false);
        if (template is null)
        {
            return DomainError.Of(ModuleCode.DOC, "NOT-FOUND", $"No approved IPID is in force for product '{command.Product}'.");
        }

        var version = command.ProductVersion.ToString();
        var existing = await reader.FindAsync(legalEntity, command.Product, version, command.Offering, command.Language, template.Version, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            return new IpidGetResponse { ArchiveId = existing.Value, Link = LinkFor(existing.Value) };
        }

        var placeholders = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["productCode"] = command.Product,
            ["productVersion"] = version,
            ["offering"] = command.Offering,
            ["issuedOn"] = today.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        };
        var bytes = Encoding.UTF8.GetBytes(Templates.Render(template, command.Language, placeholders));
        var archive = new ArchiveRow
        {
            ArchiveId = Guid.CreateVersion7(),
            LegalEntityId = legalEntity,
            ContentType = "text/html; charset=utf-8",
            Content = bytes,
            ContentHash = Sha256Hash.Compute(bytes).Value,
            Metadata = IpidReader.MetadataFor(command.Product, version, command.Offering, command.Language, template.Version),
            CreatedAt = now,
        };
        db.Archives.Add(archive);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new IpidGetResponse { ArchiveId = archive.ArchiveId, Link = LinkFor(archive.ArchiveId) };
    }
}
