using System.Text.Json;
using System.Text.Json.Nodes;
using CoreIns.Modules.Rating.Contracts;
using CoreIns.Modules.Rating.Contracts.Api;
using CoreIns.Modules.Rating.Domain;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;

namespace CoreIns.Modules.Rating.Services;

/// <summary>
/// <c>rat.Breakdown.get</c> and <c>rat.ChangeExplanation.get</c> (BO-RAT-03, REQ-RAT-008, REQ-RAT-236): read-only views over stored worksheets
/// of the caller's legal entity, built by the pure <see cref="BreakdownBuilder"/>.
/// </summary>
internal sealed class BreakdownService(RatingStore store, RequestContext context, ILegalEntityDirectory legalEntities) : IRatingBreakdownService
{
    public async Task<BreakdownGetResponse> GetAsync(string id, string? audience = null, string? language = null, CancellationToken cancellationToken = default)
    {
        var worksheet = await LoadAsync(id, cancellationToken).ConfigureAwait(false);
        var view = BreakdownBuilder.Breakdown(worksheet, audience ?? "customer", WorksheetReader.Language(language));
        return new BreakdownGetResponse
        {
            GroupedLines = ToElement(view["groupedLines"]!),
            FactorCategories = ToElement(new JsonObject
            {
                ["factors"] = view["factorCategories"]?.DeepClone(),
                ["taxes"] = view["taxCategories"]?.DeepClone(),
            }),
            Totals = ToElement(new JsonObject
            {
                ["audience"] = view["audience"]?.DeepClone(),
                ["language"] = view["language"]?.DeepClone(),
                ["currency"] = view["currency"]?.DeepClone(),
                ["notice"] = view["notice"]?.DeepClone(),
                ["amounts"] = view["totals"]?.DeepClone(),
            }),
        };
    }

    internal async Task<JsonObject> LoadAsync(string? id, CancellationToken cancellationToken)
    {
        var legalEntity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var body = id is not null && Sha256Hash.TryParse(id, out _) ? await store.GetWorksheetAsync(id, legalEntity.Value, cancellationToken).ConfigureAwait(false) : null;
        return body is null
            ? throw new DomainException(DomainError.Of(ModuleCode.RAT, "WORKSHEET-NOT-FOUND", "The worksheet does not exist."))
            : (JsonObject)JsonNode.Parse(body)!;
    }

    internal static string Code(JsonObject worksheet, string name) => worksheet["header"]?[name]?.GetValue<string>() ?? string.Empty;

    internal static DomainException Domain(string detail) => new(DomainError.Of(ModuleCode.RAT, "DOMAIN", detail));

    internal static JsonElement ToElement(JsonNode node) => JsonDocument.Parse(node.ToJsonString()).RootElement.Clone();
}

/// <summary><c>rat.ChangeExplanation.get</c> (BO-RAT-03): what changed between two worksheets of one job.</summary>
internal sealed class ChangeExplanationService(BreakdownService breakdowns, RatingStore store, RequestContext context, ILegalEntityDirectory legalEntities)
    : IRatingChangeExplanationService
{
    public async Task<ChangeExplanationGetResponse> GetAsync(string? worksheetBefore = null, string? worksheetAfter = null, string? language = null, CancellationToken cancellationToken = default)
    {
        var before = await breakdowns.LoadAsync(worksheetBefore, cancellationToken).ConfigureAwait(false);
        var after = await breakdowns.LoadAsync(worksheetAfter, cancellationToken).ConfigureAwait(false);
        if (BreakdownService.Code(before, "productCode") != BreakdownService.Code(after, "productCode") || BreakdownService.Code(before, "currency") != BreakdownService.Code(after, "currency"))
        {
            throw BreakdownService.Domain("The worksheets are for different products or currencies and cannot be compared.");
        }

        var legalEntity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var jobBefore = await store.GetWorksheetLineageAsync(worksheetBefore!, legalEntity.Value, cancellationToken).ConfigureAwait(false);
        var jobAfter = await store.GetWorksheetLineageAsync(worksheetAfter!, legalEntity.Value, cancellationToken).ConfigureAwait(false);
        // TODO(hardening): worksheets without any quote, job or transaction link (dry runs) are compared without a same-job check.
        if (jobBefore.Count > 0 && jobAfter.Count > 0 && !jobBefore.Intersect(jobAfter).Any())
        {
            throw BreakdownService.Domain("The worksheets belong to different jobs (quote, job or transaction) and cannot be compared.");
        }

        var view = BreakdownBuilder.ChangeExplanation(before, after, WorksheetReader.Language(language));
        return new ChangeExplanationGetResponse { EffectsSummingChange = BreakdownService.ToElement(view) };
    }
}
