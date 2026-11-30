using System.Text.Json;
using System.Text.Json.Nodes;
using CoreIns.Modules.Market.Contracts;
using CoreIns.Modules.Market.Contracts.Api;
using CoreIns.Modules.Rating.Contracts;
using CoreIns.Modules.Rating.Contracts.Api;
using CoreIns.Modules.Rating.Contracts.Events;
using CoreIns.Modules.Rating.Domain;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Contracts;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Events;
using CoreIns.Platform.Persistence;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Json;

namespace CoreIns.Modules.Rating.Services;

/// <summary>
/// <c>rat.Rate.rate</c> (REQ-RAT-001, -006, -009, -030..053 subset): the in-process rating call POL makes with the product
/// version, the risk and the effective date. It is a query, not a command: it never goes through the idempotency decorator
/// (the same input always gives the same worksheet id, so a retry is naturally idempotent). The worksheet and its event
/// are written in the caller's transaction when there is one, otherwise in a transaction of their own.
/// </summary>
internal sealed class RatingRateService(
    RatingStore store,
    IMarketConfigurationService marketConfiguration,
    DbSession session,
    RequestContext context,
    ILegalEntityDirectory legalEntities,
    IEventPublisher events,
    RatingBatchService batches) : IRatingRateService
{
    private const int MaxSegments = 400;

    public async Task<RateRateResponse> RateAsync(RateRateRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var envelope = request.Envelope;
        var mode = envelope.Mode;
        RatingModes.EnsureSupported(mode);

        if (request.Segments.Count is 0 or > MaxSegments)
        {
            throw Error("ENVELOPE", $"Send 1 to {MaxSegments} segments.");
        }

        var legalEntity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        if (!string.Equals(envelope.LegalEntity, context.LegalEntity.Value.Value, StringComparison.Ordinal))
        {
            throw Error("ENVELOPE", "The envelope's legal entity is not the caller's.");
        }

        await using var transaction = await session.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await store.EnsureSeededAsync(cancellationToken).ConfigureAwait(false);
        var basis = envelope.RatingBasisDate.Value;
        var version = envelope.ProductVersion?.ToString();
        var artefact = await ResolveArtefactAsync(envelope, version, basis, cancellationToken).ConfigureAwait(false);
        var ratedProductVersion = version ?? artefact.Definition.ProductVersion;
        if (version is null && envelope.RatingArtefactHash is null && mode != RateRateRequest.EnvelopeDetail.ModeValue.Endorsement)
        {
            var activation = await store.ResolveAsync(envelope.ProductCode, null, basis, cancellationToken).ConfigureAwait(false);
            if (activation?.ArtefactHash == artefact.Hash.Value)
            {
                ratedProductVersion = activation.ActivationProductVersion;
            }
        }
        // The worksheet/event identify the rated product; the immutable tariff still identifies its source version.
        envelope = envelope with { ProductVersion = ProductVersionNumber.Parse(ratedProductVersion) };
        if (!string.Equals(envelope.Currency.Code, artefact.Definition.Currency, StringComparison.Ordinal))
        {
            throw Error("CURRENCY", $"The artefact rates in {artefact.Definition.Currency}, not {envelope.Currency.Code}.");
        }

        // 1. Premium per segment and coverage: pure, deterministic, explained step by step.
        var currency = envelope.Currency;
        var segments = new List<(string SegmentId, MotorRisk Risk, List<CoveragePremium> Premiums)>();
        foreach (var segment in request.Segments)
        {
            if (!RatingModes.SegmentPeriodAllowed(mode, segment.ValidPeriod))
            {
                throw Error("PERIOD", RatingModes.PeriodMessage(mode, segment.SegmentId));
            }

            // One rating unit per vehicle; each vehicle is rated with its own drivers (BO-RAT-10).
            foreach (var risk in MotorRisk.ParseAll(segment.RiskTree, segment.SegmentId))
            {
                foreach (var coverage in risk.Coverages.Where(c => !artefact.Definition.ChargeTypes.ContainsKey(c)))
                {
                    throw Error("INPUT", $"Coverage {coverage} is not rated by this product version.");
                }

                var premiums = risk.Coverages.Select(c => RatingEngine.RateCoverage(artefact, risk, c, basis)).ToList();
                segments.Add((segment.SegmentId, risk, premiums));
            }
        }

        var multiVehicleSegments = MultiVehicleSegments(segments.Select(s => s.SegmentId));

        // 2. Taxes and levies after the final premium: rates only from MKT configuration, fail closed (REQ-RAT-009, -112).
        var taxPoint = envelope.TaxPointDate ?? envelope.RatingBasisDate;
        var rates = await ResolveTaxRatesAsync(artefact, envelope, version, taxPoint, cancellationToken).ConfigureAwait(false);
        var taxes = new List<RateRateResponse.TaxeItem>();
        var warnings = new List<RateRateResponse.WarningItem>();
        foreach (var (segmentId, taxRisk, premiums) in segments)
        {
            foreach (var premium in premiums)
            {
                var baseAmount = new Money(premium.Premium, currency);
                foreach (var plan in artefact.Definition.TaxPlan.Where(p => p.Coverages is null || p.Coverages.Contains(premium.Coverage)))
                {
                    // The tax class comes from MKT configuration. A missing or malformed class fails closed: there is no default (D-REG-01).
                    ConfigurationResolveResponse.ValueItem? classValue = null;
                    string taxClass;
                    if (plan.CoverageClasses.TryGetValue(premium.Coverage, out var fixedClass))
                    {
                        taxClass = fixedClass;
                    }
                    else if (plan.ClassKey is { } classKey)
                    {
                        classValue = rates.Values.FirstOrDefault(v => v.Key == classKey)
                            ?? throw Error("TAX", $"MKT configuration returned no tax class ({classKey}); rating fails closed.");
                        taxClass = (classValue.Value.ValueKind == JsonValueKind.String ? classValue.Value.GetString()!.Trim().ToLowerInvariant() : string.Empty);
                        if (!plan.Classes.Contains(taxClass, StringComparer.Ordinal))
                        {
                            throw Error("TAX", $"{classKey} does not hold a tax class this artefact knows ({string.Join(", ", plan.Classes)}); rating fails closed.");
                        }
                    }
                    else
                    {
                        taxClass = plan.DefaultClass;
                    }

                    var key = plan.Classes.Count == 0 ? plan.RateKey : plan.KeyFor(taxClass);
                    var value = rates.Values.FirstOrDefault(v => v.Key == key);
                    if (value is null)
                    {
                        if (plan.Required)
                        {
                            throw Error("TAX", $"MKT configuration returned no value for {key}; rating fails closed.");
                        }

                        warnings.Add(new RateRateResponse.WarningItem { Code = $"RAT-WARN-{plan.ChargeType}-UNAVAILABLE" });
                        continue;
                    }

                    var rate = RatingEngine.ReadRate(value.Value, taxClass, key);
                    taxes.Add(new RateRateResponse.TaxeItem
                    {
                        SegmentId = segmentId,
                        ElementId = taxRisk.VehicleElementId,
                        CoverageCode = premium.Coverage,
                        ChargeType = plan.ChargeType,
                        Category = plan.Category == "LEVY" ? RateRateResponse.TaxeItem.CategoryValue.Levy : RateRateResponse.TaxeItem.CategoryValue.Tax,
                        TaxClass = taxClass,
                        Base = baseAmount,
                        Rate = rate,
                        Amount = RatingEngine.TaxAmount(baseAmount, rate, plan),
                        RoundingRule = $"{plan.Places}:{plan.Mode}",
                        ConfigurationKey = key,
                        ConfigurationValueVersionId = value.ValueVersionId,
                        ChargeCategory = plan.Category,
                        ClassConfigurationKey = classValue?.Key,
                        ClassConfigurationValueVersionId = classValue?.ValueVersionId,
                        ClassLegalStatus = classValue?.LegalStatus.ToString(),
                        // The weakest legal status of class and rate decides the line (D-REG-01/02).
                        LegalStatus = Weakest(value.LegalStatus, classValue?.LegalStatus).ToString(),
                        LegalSourceRef = value.LegalSourceRef,
                        Provisional = value.Provisional || (classValue?.Provisional ?? false) || !IsSettled(value.LegalStatus) || (classValue is not null && !IsSettled(classValue.LegalStatus)),
                    });
                }
            }
        }

        if (taxes.Any(t => t.Provisional == true))
        {
            warnings.Add(new RateRateResponse.WarningItem { Code = "RAT-WARN-PROVISIONAL-TAX" });
        }

        // 3. Totals, the canonical worksheet and its hash.
        var rateItems = segments.SelectMany(s => s.Premiums.Select(p => new RateRateResponse.RateItem
        {
            SegmentId = s.SegmentId,
            ElementId = s.Risk.VehicleElementId,
            ChargeType = artefact.Definition.ChargeTypes[p.Coverage],
            ChargeCategory = "PREMIUM",
            CoverageCode = p.Coverage,
            AnnualRate = p.Premium,
            Currency = currency,
            RatingStep = artefact.Definition.Steps[^1].Id,
            Handling = RateRateResponse.RateItem.HandlingValue.Proratable,
        })).ToList();
        var premiumTotal = Money.Sum(rateItems.Select(r => new Money(r.AnnualRate, currency)), currency);
        var taxTotal = Money.Sum(taxes.Select(t => t.Amount), currency);
        var inputHash = CanonicalJson.Hash(new JsonArray(segments.Select(s => (JsonNode)new JsonObject
        {
            ["segmentId"] = s.SegmentId,
            ["risk"] = s.Risk.ToNormalised(basis),
        }).ToArray())).Value;
        var configurationHash = rates.ConfigurationHash;
        var dataStatus = artefact.Definition.Metadata.DataStatus;
        var worksheet = BuildWorksheet(artefact, envelope, request, segments, taxes, multiVehicleSegments, premiumTotal, taxTotal, inputHash, configurationHash, taxPoint, dataStatus);
        var worksheetId = CanonicalJson.Hash(worksheet);

        if (dataStatus == DataStatus.Illustrative)
        {
            warnings.Add(new RateRateResponse.WarningItem { Code = "RAT-WARN-ILLUSTRATIVE-TARIFF" });
        }

        // 4. Persist (not for DRY_RUN) with the event, in the caller's transaction (REQ-RAT-003).
        if (mode != RateRateRequest.EnvelopeDetail.ModeValue.DryRun)
        {
            var created = await store.SaveWorksheetAsync(
                worksheetId.Value, legalEntity.Value, envelope.Jurisdiction, artefact.Hash.Value, configurationHash.ToString(), inputHash, dataStatus,
                worksheet.ToJsonString(), envelope.Lineage?.QuoteId, envelope.Lineage?.JobId, envelope.Lineage?.TransactionId, ModeText(mode),
                cancellationToken).ConfigureAwait(false);
            context.ConfigurationHash ??= configurationHash; // the configuration this unit of work was priced under
            if (created)
            {
            events.Publish(new OutgoingEvent(
                EventDescriptor.From(RatingCalculatedV1.Descriptor), "RatingRequest", worksheetId.Value,
                new RatingCalculatedV1
                {
                    RatingKey = $"{envelope.ProductArtefactHash}:{artefact.Hash}:{configurationHash}",
                    QuoteId = envelope.Lineage?.QuoteId,
                    JobId = envelope.Lineage?.JobId,
                    TransactionId = envelope.Lineage?.TransactionId,
                    ProductCode = envelope.ProductCode,
                    ProductVersion = envelope.ProductVersion!.Value,
                    Slot = artefact.Definition.Code,
                    Mode = RatingModes.EventMode(mode),
                    Channel = envelope.Channel ?? "DIRECT",
                    ProducerCode = envelope.ProducerCode,
                    RatingCellKey = artefact.Definition.Code,
                    LevelCodes = [],
                    CoveragePremiumTotal = premiumTotal,
                    TaxTotal = taxTotal,
                    SignalCodes = [],
                    WorksheetId = worksheetId,
                    Bindable = RatingModes.IsBindable(mode),
                },
                BusinessKeys.Empty.With("worksheetId", worksheetId.Value)));
            }
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new RateRateResponse
        {
            Rates = rateItems,
            Taxes = taxes,
            CoveragePremiumTotal = premiumTotal,
            TaxTotal = taxTotal,
            GrossTotal = premiumTotal + taxTotal,
            RatingArtefactHash = artefact.Hash,
            ConfigurationHash = configurationHash,
            Warnings = warnings,
            AutomatedDecision = RatingModes.IsAutomatedDecision(mode),
            Bindable = RatingModes.IsBindable(mode),
            WorksheetId = worksheetId,
            WorksheetHash = worksheetId,
        };
    }

    /// <summary><c>rat.Rate.rateBatch</c> (BO-RAT-01): stores the batch and returns; the worker rates the items through <see cref="RateAsync"/>.</summary>
    public Task<RateRateBatchResponse> RateBatchAsync(RateRateBatchRequest request, CommandOptions options, CancellationToken cancellationToken = default) =>
        batches.CreateAsync(request, cancellationToken);

    private async Task<CompiledArtefact> ResolveArtefactAsync(
        RateRateRequest.EnvelopeDetail envelope, string? version, DateOnly basis, CancellationToken cancellationToken)
    {
        if (envelope.Mode == RateRateRequest.EnvelopeDetail.ModeValue.Endorsement)
        {
            return await RatingModes.ResolvePinnedAsync(store, envelope, version, cancellationToken).ConfigureAwait(false);
        }

        string hash;
        if (envelope.RatingArtefactHash is { } named)
        {
            hash = named.Value;
        }
        else
        {
            var found = await store.ResolveAsync(envelope.ProductCode, version, basis, cancellationToken).ConfigureAwait(false)
                ?? throw Error("NO-ACTIVE-ARTEFACT", $"No rating artefact is active for {envelope.ProductCode} on {basis:yyyy-MM-dd}.");
            hash = found.ArtefactHash;
        }

        if (envelope.Mode == RateRateRequest.EnvelopeDetail.ModeValue.Renewal && envelope.RatingArtefactHash is not null)
        {
            // The caller's resolution is verified, not trusted: a stale or forged hash would reprice the renewal under an old tariff.
            var active = await store.ResolveAsync(envelope.ProductCode, version, basis, cancellationToken).ConfigureAwait(false)
                ?? throw Error("NO-ACTIVE-ARTEFACT", $"No rating artefact is active for {envelope.ProductCode} on {basis:yyyy-MM-dd}.");
            if (!string.Equals(active.ArtefactHash, hash, StringComparison.Ordinal))
            {
                throw Error("INPUT", "The named rating artefact is not the one active at the new term start; a renewal is rated under the active artefact.");
            }
        }

        // An artefact other than the one named is never substituted (REQ-RAT-049).
        var artefact = await store.LoadAsync(hash, cancellationToken).ConfigureAwait(false)
            ?? throw Error("UNKNOWN-ARTEFACT", "The named rating artefact does not exist.");
        if (!string.Equals(artefact.Definition.ProductCode, envelope.ProductCode, StringComparison.Ordinal)
            || (version is not null && !string.Equals(artefact.Definition.ProductVersion, version, StringComparison.Ordinal)
                && !await store.HasFallbackBindingAsync(envelope.ProductCode, version, hash, basis, cancellationToken).ConfigureAwait(false)))
        {
            throw Error("INCOMPATIBLE-ARTEFACT", "The rating artefact is not bound to this product version.");
        }

        return artefact;
    }

    private async Task<(IReadOnlyList<ConfigurationResolveResponse.ValueItem> Values, ConfigurationHash ConfigurationHash)> ResolveTaxRatesAsync(
        CompiledArtefact artefact, RateRateRequest.EnvelopeDetail envelope, string? version, BusinessDate taxPoint, CancellationToken cancellationToken)
    {
        var request = new ConfigurationResolveRequest
        {
            LegalEntity = envelope.LegalEntity,
            Jurisdiction = envelope.Jurisdiction,
            ProductCode = envelope.ProductCode,
            ProductVersion = version is null ? null : ProductVersionNumber.Parse(version),
            Channel = envelope.Channel,
            TimeBasisDates = new Dictionary<string, BusinessDate> { ["TAX_POINT_DATE"] = taxPoint, ["EFFECTIVE_DATE"] = envelope.RatingBasisDate },
            ConfigurationHash = envelope.ConfigurationHash,
            Keys = [.. artefact.Definition.TaxPlan.SelectMany(p => p.Keys()).Distinct(StringComparer.Ordinal)],
        };
        try
        {
            var response = await marketConfiguration.ResolveAsync(request, ValidAt.From(taxPoint), cancellationToken: cancellationToken).ConfigureAwait(false);
            return (response.Values, response.ConfigurationHash);
        }
        catch (DomainException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw Error("TAX", $"MKT configuration could not be resolved; rating fails closed ({ex.GetType().Name}).");
        }
    }

    private static JsonObject BuildWorksheet(
        CompiledArtefact artefact,
        RateRateRequest.EnvelopeDetail envelope,
        RateRateRequest request,
        List<(string SegmentId, MotorRisk Risk, List<CoveragePremium> Premiums)> segments,
        List<RateRateResponse.TaxeItem> taxes,
        HashSet<string> multiVehicleSegments,
        Money premiumTotal,
        Money taxTotal,
        string inputHash,
        ConfigurationHash configurationHash,
        BusinessDate taxPoint,
        string dataStatus)
    {
        _ = request;
        var tableHashes = new JsonObject();
        foreach (var (code, table) in artefact.Tables.OrderBy(t => t.Key, StringComparer.Ordinal))
        {
            tableHashes[code] = table.Hash;
        }

        return new JsonObject
        {
            ["schema"] = "rat.worksheet/1",
            ["header"] = new JsonObject
            {
                ["legalEntity"] = envelope.LegalEntity,
                ["jurisdiction"] = envelope.Jurisdiction,
                ["productCode"] = envelope.ProductCode,
                ["productVersion"] = envelope.ProductVersion?.ToString() ?? artefact.Definition.ProductVersion,
                ["productArtefactHash"] = envelope.ProductArtefactHash.ToString(),
                ["ratingArtefactHash"] = artefact.Hash.ToString(),
                ["ratingArtefact"] = artefact.Definition.Code + " " + artefact.Definition.Label,
                ["configurationHash"] = configurationHash.ToString(),
                ["engineVersion"] = artefact.Definition.EngineVersion,
                ["inputHash"] = inputHash,
                ["tableHashes"] = tableHashes,
                ["mode"] = ModeText(envelope.Mode),
                ["transactionType"] = envelope.TransactionType,
                ["ratingBasisDate"] = envelope.RatingBasisDate.ToString(),
                ["taxPointDate"] = taxPoint.ToString(),
                ["currency"] = envelope.Currency.Code,
                ["dataStatus"] = dataStatus,
                ["notATariff"] = artefact.Definition.Metadata.NotATariff,
                ["notice"] = artefact.Definition.Metadata.Note,
            },
            ["inputs"] = new JsonArray(segments.Select(s => (JsonNode)new JsonObject
            {
                ["segmentId"] = s.SegmentId,
                ["risk"] = s.Risk.ToNormalised(envelope.RatingBasisDate.Value),
            }).ToArray()),
            ["lines"] = new JsonArray(segments.SelectMany(s => s.Premiums.Select(p => (JsonNode)WorksheetReader.LineJson(artefact, s.SegmentId, s.Risk, p))).ToArray()),
            ["taxes"] = new JsonArray(taxes.Select(t => (JsonNode)TaxLine(t, multiVehicleSegments, new JsonObject
            {
                ["segmentId"] = t.SegmentId,
                ["coverageCode"] = t.CoverageCode,
                ["chargeType"] = t.ChargeType,
                ["category"] = t.Category.ToString().ToUpperInvariant(),
                ["taxClass"] = t.TaxClass,
                ["base"] = RatingEngine.Format(t.Base.Amount),
                ["rate"] = RatingEngine.Format(t.Rate),
                ["amount"] = RatingEngine.Format(t.Amount.Amount),
                ["rounding"] = t.RoundingRule,
                ["configurationKey"] = t.ConfigurationKey,
                ["configurationValueVersionId"] = t.ConfigurationValueVersionId?.ToString(),
                ["chargeCategory"] = t.ChargeCategory,
                ["classConfigurationKey"] = t.ClassConfigurationKey,
                ["classConfigurationValueVersionId"] = t.ClassConfigurationValueVersionId?.ToString(),
                ["classLegalStatus"] = t.ClassLegalStatus,
                ["legalStatus"] = t.LegalStatus,
                ["legalSourceRef"] = t.LegalSourceRef,
                ["provisional"] = t.Provisional,
            })).ToArray()),
            ["totals"] = new JsonObject
            {
                ["coveragePremium"] = RatingEngine.Format(premiumTotal.Amount),
                ["tax"] = RatingEngine.Format(taxTotal.Amount),
                ["gross"] = RatingEngine.Format((premiumTotal + taxTotal).Amount),
            },
        };
    }

    /// <summary>The segments with more than one vehicle: their tax lines carry the vehicle's element id (a single-vehicle worksheet is unchanged).</summary>
    private static HashSet<string> MultiVehicleSegments(IEnumerable<string> segmentIds) =>
        [.. segmentIds.GroupBy(i => i, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key)];

    private static JsonObject TaxLine(RateRateResponse.TaxeItem tax, HashSet<string> multiVehicleSegments, JsonObject line)
    {
        if (multiVehicleSegments.Contains(tax.SegmentId))
        {
            line["elementId"] = tax.ElementId;
        }

        return line;
    }

    private static string ModeText(RateRateRequest.EnvelopeDetail.ModeValue mode) => mode switch
    {
        RateRateRequest.EnvelopeDetail.ModeValue.Full => "FULL",
        RateRateRequest.EnvelopeDetail.ModeValue.Quick => "QUICK",
        RateRateRequest.EnvelopeDetail.ModeValue.DryRun => "DRY_RUN",
        RateRateRequest.EnvelopeDetail.ModeValue.Endorsement => "ENDORSEMENT",
        _ => "RENEWAL",
    };

    private static bool IsSettled(ConfigurationResolveResponse.ValueItem.LegalStatusValue status) =>
        status is ConfigurationResolveResponse.ValueItem.LegalStatusValue.Settled or ConfigurationResolveResponse.ValueItem.LegalStatusValue.NotRegulatory;

    private static int Strength(ConfigurationResolveResponse.ValueItem.LegalStatusValue status) => status switch
    {
        ConfigurationResolveResponse.ValueItem.LegalStatusValue.NotRegulatory => 0,
        ConfigurationResolveResponse.ValueItem.LegalStatusValue.Settled => 1,
        ConfigurationResolveResponse.ValueItem.LegalStatusValue.Verify => 2,
        ConfigurationResolveResponse.ValueItem.LegalStatusValue.PendingOpinion => 3,
        ConfigurationResolveResponse.ValueItem.LegalStatusValue.Unverified => 4,
        _ => 5,
    };

    private static ConfigurationResolveResponse.ValueItem.LegalStatusValue Weakest(
        ConfigurationResolveResponse.ValueItem.LegalStatusValue rate, ConfigurationResolveResponse.ValueItem.LegalStatusValue? taxClass) =>
        taxClass is { } other && Strength(other) > Strength(rate) ? other : rate;

    private static DomainException Error(string code, string detail) => new(DomainError.Of(ModuleCode.RAT, code, detail));
}

/// <summary><c>rat.RatingArtifact.resolve</c> (REQ-RAT-064): the artefact active for a product version on a date.</summary>
internal sealed class RatingRatingArtifactService(RatingStore store) : IRatingRatingArtifactService
{
    public async Task<RatingArtifactResolveResponse> ResolveAsync(
        RatingArtifactResolveRequest request, ValidAt? validAt = null, Instant? knownAt = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.ProductCode) || validAt is not { Date: { } date })
        {
            throw new DomainException(DomainError.Of(ModuleCode.RAT, "ENVELOPE", "Give the product code and validAt as a date."));
        }

        await store.EnsureSeededAsync(cancellationToken).ConfigureAwait(false);
        var found = await store.ResolveAsync(request.ProductCode, request.ProductVersion?.ToString(), date.Value, cancellationToken).ConfigureAwait(false)
            ?? throw new DomainException(DomainError.Of(ModuleCode.RAT, "NO-ACTIVE-ARTEFACT", $"No rating artefact is active for {request.ProductCode} on {date}."));
        return new RatingArtifactResolveResponse
        {
            ArtefactHash = Sha256Hash.Parse(found.ArtefactHash),
            ActivationRecord = JsonSerializer.SerializeToElement(new { found.ProductCode, ProductVersion = found.ActivationProductVersion, found.DataStatus }),
        };
    }
}

/// <summary>
/// <c>rat.Worksheet.get</c> (REQ-RAT-003) and the read side of a stored worksheet (BO-RAT-02): explain, reperform, export and attach.
/// Everything is scoped to the caller's legal entity; another entity's worksheet is "not found".
/// </summary>
internal sealed class RatingWorksheetService(
    RatingStore store, RequestContext context, ILegalEntityDirectory legalEntities, DbSession session) : IRatingWorksheetService
{
    private const int MaxAttach = 100;

    public async Task<WorksheetGetResponse> GetAsync(string id, CancellationToken cancellationToken = default)
    {
        var body = await LoadAsync(id, cancellationToken).ConfigureAwait(false);
        return new WorksheetGetResponse { Worksheet = JsonDocument.Parse(body).RootElement.Clone() };
    }

    /// <summary><c>rat.Worksheet.explain</c>: plain-language text per step, taken from the artefact's step descriptions as stored in the worksheet.</summary>
    public async Task<WorksheetExplainResponse> ExplainAsync(string worksheetId, string? language, CancellationToken cancellationToken = default)
    {
        var worksheet = Parse(await LoadAsync(worksheetId, cancellationToken).ConfigureAwait(false));
        return new WorksheetExplainResponse
        {
            Worksheet = ToElement(worksheet),
            Explanation = ToElement(WorksheetReader.Explain(worksheet, WorksheetReader.Language(language))),
        };
    }

    /// <summary>
    /// <c>rat.Worksheet.reperform</c>: re-rates the stored inputs under the artefact and tax rates the worksheet pinned (never the one active
    /// now) and reports whether the hash is identical, with every drifting path otherwise.
    /// </summary>
    public async Task<WorksheetReperformResponse> ReperformAsync(WorksheetReperformRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var id = request.WorksheetId?.Value;
        var worksheet = Parse(await LoadAsync(id, cancellationToken).ConfigureAwait(false));
        var artefactHash = worksheet["header"]?["ratingArtefactHash"]?.GetValue<string>() ?? string.Empty;
        var artefact = await store.LoadAsync(artefactHash, cancellationToken).ConfigureAwait(false)
            ?? throw new DomainException(DomainError.Of(ModuleCode.RAT, "UNKNOWN-ARTEFACT", "The artefact the worksheet pinned no longer exists."));
        var result = WorksheetReader.Reperform(worksheet, id!, artefact);
        return new WorksheetReperformResponse
        {
            Worksheet = ToElement(result.Reproduced),
            MatchResult = ToElement(new JsonObject
            {
                ["match"] = result.Match,
                ["storedHash"] = result.StoredHash,
                ["reperformedHash"] = result.ReperformedHash,
                ["storedIntact"] = result.StoredIntact,
                ["ratingArtefactHash"] = artefactHash,
                ["configurationHash"] = worksheet["header"]?["configurationHash"]?.DeepClone(),
                ["engineVersion"] = worksheet["header"]?["engineVersion"]?.DeepClone(),
                ["drift"] = new JsonArray(result.Drift.Select(d => (JsonNode)d.DeepClone()).ToArray()),
            }),
        };
    }

    /// <summary><c>rat.Worksheet.export</c>: the worksheet as CSV or JSON, with the explanation in the asked language.</summary>
    public async Task<WorksheetExportResponse> ExportAsync(WorksheetExportRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var format = request.Format is { ValueKind: JsonValueKind.String } f ? f.GetString()!.Trim().ToUpperInvariant() : "JSON";
        if (format is not ("CSV" or "JSON"))
        {
            throw new DomainException(DomainError.Of(ModuleCode.RAT, "ENVELOPE", "format must be CSV or JSON."));
        }

        var id = request.WorksheetId?.Value;
        var language = WorksheetReader.Language(request.Language);
        var worksheet = Parse(await LoadAsync(id, cancellationToken).ConfigureAwait(false));
        var explanation = WorksheetReader.Explain(worksheet, language);
        var csv = format == "CSV";
        return new WorksheetExportResponse
        {
            Worksheet = ToElement(worksheet),
            Explanation = ToElement(explanation),
            Document = ToElement(new JsonObject
            {
                ["format"] = format,
                ["contentType"] = csv ? "text/csv; charset=utf-8" : "application/json",
                ["fileName"] = $"worksheet-{id![..12]}.{(csv ? "csv" : "json")}",
                ["language"] = language,
                ["columns"] = csv ? new JsonArray(WorksheetReader.CsvColumns.Select(c => (JsonNode)c).ToArray()) : null,
                ["content"] = csv ? WorksheetReader.ToCsv(worksheet, language) : worksheet.ToJsonString(),
            }),
        };
    }

    /// <summary><c>rat.Worksheet.attach</c> (REQ-RAT-229): links worksheets to a bound policy transaction through <c>worksheet_index</c>. A replay changes nothing.</summary>
    public async Task<WorksheetAttachResponse> AttachAsync(WorksheetAttachRequest request, CommandOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var ids = request.WorksheetIds ?? [];
        if (ids.Count is 0 or > MaxAttach)
        {
            throw new DomainException(DomainError.Of(ModuleCode.RAT, "ENVELOPE", $"Send 1 to {MaxAttach} worksheet ids."));
        }

        var transactionId = TransactionId(request.TransactionRef);
        var legalEntity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var attached = new JsonArray();
        var already = new JsonArray();
        await using var transaction = await session.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        foreach (var id in ids.Select(i => i.Value).Distinct(StringComparer.Ordinal))
        {
            _ = await store.GetWorksheetAsync(id, legalEntity.Value, cancellationToken).ConfigureAwait(false)
                ?? throw new DomainException(DomainError.Of(ModuleCode.RAT, "WORKSHEET-NOT-FOUND", "The worksheet does not exist."));
            (await store.AttachWorksheetAsync(id, legalEntity.Value, transactionId, cancellationToken).ConfigureAwait(false) ? attached : already).Add(id);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        // TODO(hardening): policyRef is accepted and echoed but not stored (rat.worksheet_index has no policy column); add one with the first consumer.
        return new WorksheetAttachResponse
        {
            AttachmentResult = ToElement(new JsonObject
            {
                ["transactionId"] = transactionId,
                ["policyRef"] = request.PolicyRef is { } policy ? JsonNode.Parse(policy.GetRawText()) : null,
                ["attached"] = attached,
                ["alreadyAttached"] = already,
            }),
        };
    }

    private static Guid TransactionId(JsonElement? reference)
    {
        var text = reference switch
        {
            { ValueKind: JsonValueKind.String } s => s.GetString(),
            { ValueKind: JsonValueKind.Object } o when o.TryGetProperty("transactionId", out var t) && t.ValueKind == JsonValueKind.String => t.GetString(),
            _ => null,
        };
        return Guid.TryParse(text, out var id) && id != Guid.Empty
            ? id
            : throw new DomainException(DomainError.Of(ModuleCode.RAT, "ENVELOPE", "transactionRef must be a transaction id (a string, or an object with transactionId)."));
    }

    private async Task<string> LoadAsync(string? id, CancellationToken cancellationToken)
    {
        var legalEntity = legalEntities.Resolve(context.LegalEntity ?? throw new InvalidOperationException("The request context has no legal entity."));
        var body = id is not null && Sha256Hash.TryParse(id, out _) ? await store.GetWorksheetAsync(id, legalEntity.Value, cancellationToken).ConfigureAwait(false) : null;
        return body ?? throw new DomainException(DomainError.Of(ModuleCode.RAT, "WORKSHEET-NOT-FOUND", "The worksheet does not exist."));
    }

    private static JsonObject Parse(string body) => (JsonObject)JsonNode.Parse(body)!;

    private static JsonElement ToElement(JsonNode node) => JsonDocument.Parse(node.ToJsonString()).RootElement.Clone();
}
