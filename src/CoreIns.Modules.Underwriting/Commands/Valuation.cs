using System.Globalization;
using CoreIns.Modules.Product.Contracts;
using CoreIns.Modules.Underwriting.Contracts.Api;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Time;
using CoreIns.Rules;
using CoreIns.SharedKernel;
using FluentValidation;
using Microsoft.Extensions.Configuration;

namespace CoreIns.Modules.Underwriting.Commands;

/// <summary><c>uw.Valuation.compute</c>: the value of a vehicle from the PFC reference tables (REQ-UW-208..212).</summary>
internal sealed record ComputeValuation(ValuationComputeRequest Request) : ICommand<ValuationComputeResponse>;

internal sealed class ComputeValuationValidator : AbstractValidator<ComputeValuation>
{
    public ComputeValuationValidator()
    {
        RuleFor(c => c.Request.Inputs.Make).NotEmpty().Must(m => !string.IsNullOrWhiteSpace(m)).MaximumLength(100);
        RuleFor(c => c.Request.Inputs.ModelYear).InclusiveBetween(1900, 2200);
        RuleFor(c => c.Request.Inputs.Currency).Must(c => c is null || Currency.TryFromCode(c, out _)).WithMessage("currency must be an ISO 4217 code.");
    }
}

/// <summary>
/// Value = base value of the make's rating group x (1 - yearly depreciation) ^ age, never below the residual floor share of the base value, rounded
/// to the currency's minor unit. The make group comes from <c>Underwriting:Valuation:MakeGroupsTable</c> (default <c>MOTOR-GR.VEHICLE-MAKE-GROUPS</c>), the
/// base value, depreciation and floor from <c>Underwriting:Valuation:GroupValuesTable</c> (default <c>MOTOR-GR.VEHICLE-GROUP-VALUES</c>), both as effective
/// on the valuation date. A missing table, make or group is UW-ERR-TABLE-UNRESOLVED; nothing is guessed.
/// </summary>
internal sealed class ComputeValuationHandler(IReferenceTableReader tables, IClock clock, IConfiguration configuration) : ICommandHandler<ComputeValuation, ValuationComputeResponse>
{
    public const string DefaultMakeGroupsTable = "MOTOR-GR.VEHICLE-MAKE-GROUPS";

    public const string DefaultGroupValuesTable = "MOTOR-GR.VEHICLE-GROUP-VALUES";

    public async Task<Result<ValuationComputeResponse>> HandleAsync(ComputeValuation command, CancellationToken cancellationToken)
    {
        var inputs = command.Request.Inputs;
        var today = DateOnly.FromDateTime(clock.Now.ToUtcDateTime());
        var date = inputs.ValuationDate?.Value ?? today;
        var age = date.Year - inputs.ModelYear;
        if (age < -1)
        {
            return DomainError.Of(ModuleCode.UW, "VALIDATION", "modelYear is later than the valuation year.");
        }

        age = Math.Max(0, age);
        var currency = Currency.FromCode(inputs.Currency ?? "EUR");

        var groupsCode = configuration["Underwriting:Valuation:MakeGroupsTable"] ?? DefaultMakeGroupsTable;
        var makeGroups = await tables.GetAsync(groupsCode, new BusinessDate(date), cancellationToken).ConfigureAwait(false);
        if (makeGroups.IsFailure)
        {
            return Unresolved($"Reference table {groupsCode} is not available for {date:yyyy-MM-dd}.");
        }

        var make = inputs.Make.Trim().ToUpperInvariant();
        if (makeGroups.Value.Rows.FirstOrDefault(r => string.Equals(r.Key, make, StringComparison.OrdinalIgnoreCase)) is not { } makeRow
            || !makeRow.Values.TryGetValue("group", out var group))
        {
            return Unresolved($"The make {inputs.Make} has no rating group in {groupsCode} {makeGroups.Value.Version}.");
        }

        var valuesCode = configuration["Underwriting:Valuation:GroupValuesTable"] ?? DefaultGroupValuesTable;
        var groupValues = await tables.GetAsync(valuesCode, new BusinessDate(date), cancellationToken).ConfigureAwait(false);
        if (groupValues.IsFailure)
        {
            return Unresolved($"Reference table {valuesCode} is not available for {date:yyyy-MM-dd}.");
        }

        if (groupValues.Value.Rows.FirstOrDefault(r => string.Equals(r.Key, group, StringComparison.OrdinalIgnoreCase)) is not { } valueRow
            || !TryRate(valueRow.Values, "baseValue", out var baseValue) || !TryRate(valueRow.Values, "annualDepreciation", out var depreciation)
            || !TryRate(valueRow.Values, "residualFloor", out var floor) || baseValue <= 0 || depreciation is < 0 or >= 1 || floor is < 0 or > 1)
        {
            return Unresolved($"Rating group {group} has no valid base value in {valuesCode} {groupValues.Value.Version}.");
        }

        var value = baseValue;
        for (var year = 0; year < age; year++)
        {
            value *= 1m - depreciation;
        }

        value = Math.Max(value, baseValue * floor);
        return new ValuationComputeResponse
        {
            Amount = new Money(DecimalRounding.RoundTo(value, currency.MinorUnits, DecimalRounding.DefaultMoneyMode), currency),
            TableVersion = $"{makeGroups.Value.Code}@{makeGroups.Value.Version};{groupValues.Value.Code}@{groupValues.Value.Version}",
            MakeGroup = group,
            AgeYears = age,
        };
    }

    private static DomainError Unresolved(string message) => DomainError.Of(ModuleCode.UW, "TABLE-UNRESOLVED", message);

    private static bool TryRate(IReadOnlyDictionary<string, string> values, string key, out decimal value)
    {
        value = 0m;
        return values.TryGetValue(key, out var text) && decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
    }
}

/// <summary>Audit facts of a valuation: what was valued, no object (nothing is stored).</summary>
internal sealed class ValuationAuditor : ICommandAuditor<ComputeValuation, ValuationComputeResponse>
{
    public CommandAuditFacts Describe(ComputeValuation command, Result<ValuationComputeResponse>? result) => new()
    {
        ObjectRef = null,
        BusinessKeys = BusinessKeys.Empty,
        Changes = Platform.Audit.AuditDiff.Compute(new { }, new { action = "VALUE", make = command.Request.Inputs.Make, modelYear = command.Request.Inputs.ModelYear }),
    };
}
