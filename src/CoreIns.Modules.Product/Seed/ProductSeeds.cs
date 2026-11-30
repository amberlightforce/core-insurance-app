using System.Reflection;
using CoreIns.Modules.Product.Commands;
using CoreIns.Modules.Product.Contracts.Api;
using CoreIns.SharedKernel.Json;

namespace CoreIns.Modules.Product;

/// <summary>
/// Product definitions shipped as data. Each is a product source document in the exact shape the import path accepts
/// (<c>pfc.ProductVersion.import</c>), so loading a seed and authoring a version use the same code.
/// </summary>
public static class ProductSeeds
{
    private const string MotorResource = "CoreIns.Modules.Product.Seed.motor-gr.product.json";
    private const string Motor11Resource = "CoreIns.Modules.Product.Seed.motor-gr-1.1.product.json";

    /// <summary>The raw JSON of "Motor Private Car" (MOTOR-GR 1.0, legal entity GR-TEST): MTPL, own damage and windscreen.</summary>
    public static string MotorPrivateCarJson() => ReadResource(MotorResource);

    /// <summary>
    /// The raw JSON of MOTOR-GR 1.1 (SL3-PFC-MOTOR11): a new write-once version, effective from 2026-01-01. It adds the
    /// TERM_RATIO day count (provisional), refund methods per cancellation source and mid-term change permissions. 1.0 is never edited.
    /// </summary>
    public static string MotorPrivateCar11Json() => ReadResource(Motor11Resource);

    /// <summary>The import request that loads and locks MOTOR-GR 1.1.</summary>
    public static ProductVersionImportRequest MotorPrivateCar11Import(bool lockVersion = true) => new()
    {
        Definition = System.Text.Json.JsonSerializer.Deserialize<ProductArtefact>(MotorPrivateCar11Json(), SharedKernelJson.Options)
            ?? throw new InvalidOperationException("The motor 1.1 seed is empty."),
        Lock = lockVersion,
    };

    /// <summary>Code of the seeded reference table: vehicle make to rating group for MOTOR-GR (REQ-PFC-063).</summary>
    public const string MotorMakeGroupsTableCode = "MOTOR-GR.VEHICLE-MAKE-GROUPS";

    /// <summary>Rows of <see cref="MotorMakeGroupsTableCode"/> version 2026.1 (illustrative groups, TODO(hardening): real rating groups from the actuarial team).</summary>
    public static IReadOnlyList<ReferenceTableRowInput> MotorMakeGroupRows() =>
    [
        new("TOYOTA", new Dictionary<string, string> { ["group"] = "A", ["origin"] = "JP" }),
        new("VOLKSWAGEN", new Dictionary<string, string> { ["group"] = "B", ["origin"] = "DE" }),
        new("BMW", new Dictionary<string, string> { ["group"] = "C", ["origin"] = "DE" }),
        new("FERRARI", new Dictionary<string, string> { ["group"] = "E", ["origin"] = "IT" }),
    ];

    /// <summary>Code of the reference table of base values per make group, read by UW valuation (BO-UW-10).</summary>
    public const string MotorGroupValuesTableCode = "MOTOR-GR.VEHICLE-GROUP-VALUES";

    /// <summary>
    /// Rows of <see cref="MotorGroupValuesTableCode"/> version 2026.1: per make group, the new-vehicle value (<c>baseValue</c>), the yearly
    /// depreciation rate and the residual floor as a share of the base value. TODO(hardening): illustrative figures, real ones from the actuarial team.
    /// </summary>
    public static IReadOnlyList<ReferenceTableRowInput> MotorGroupValueRows() =>
    [
        new("A", new Dictionary<string, string> { ["baseValue"] = "20000.00", ["annualDepreciation"] = "0.12", ["residualFloor"] = "0.15" }),
        new("B", new Dictionary<string, string> { ["baseValue"] = "28000.00", ["annualDepreciation"] = "0.13", ["residualFloor"] = "0.15" }),
        new("C", new Dictionary<string, string> { ["baseValue"] = "45000.00", ["annualDepreciation"] = "0.15", ["residualFloor"] = "0.12" }),
        new("E", new Dictionary<string, string> { ["baseValue"] = "220000.00", ["annualDepreciation"] = "0.08", ["residualFloor"] = "0.30" }),
    ];

    /// <summary>Legacy (scheme, code) to core code mappings for MOTOR-GR (REQ-PFC-241).</summary>
    public static IReadOnlyList<LegacyXrefInput> MotorLegacyXrefs() =>
    [
        new("LEGACY-POLICY-ADMIN", "MTR01", "MOTOR-GR", null),
        new("LEGACY-POLICY-ADMIN", "MTR01-TPL", "MOTOR-GR", "MTPL"),
        new("LEGACY-POLICY-ADMIN", "MTR01-OD", "MOTOR-GR", "OWN_DAMAGE"),
    ];

    /// <summary>
    /// The MOTOR-GR POG (REQ-PFC-007). Loaded DRAFT: the wording is illustrative until product governance approves it
    /// (TODO(hardening): real target market definition from the product owner).
    /// </summary>
    public static PogSeed MotorPog() => new(
        "GR",
        "MOTOR-GR",
        new PogMarket { Summary = "Private individuals who own or lease a private passenger car registered in Greece and use it for private purposes.", CustomerTypes = ["INDIVIDUAL"] },
        new PogMarket { Summary = "Commercial use, taxis, rental, racing and vehicles registered abroad are outside the target market.", CustomerTypes = ["COMPANY"] },
        "Sold through tied agents, brokers and the direct online channel; own damage is offered with advice, MTPL on request.",
        12);

    /// <summary>
    /// Regulatory codes of MOTOR-GR coverages. Every row is Unverified (nothing here is a settled regulatory value, D-USR-19):
    /// the Solvency II line of business numbers are the intended codes but no legal opinion confirms the mapping yet, so Production refuses them.
    /// </summary>
    public static IReadOnlyList<RegulatoryMappingInput> MotorRegulatoryMappings() =>
    [
        new("MOTOR-GR", "MTPL", "SOLVENCY_II", "LOB", "2026.1", "4", "Unverified"),
        new("MOTOR-GR", "OWN_DAMAGE", "SOLVENCY_II", "LOB", "2026.1", "5", "Unverified"),
    ];

    private static string ReadResource(string name)
    {
        using var stream = typeof(ProductSeeds).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Embedded resource {name} is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>The import request that loads and locks "Motor Private Car".</summary>
    public static ProductVersionImportRequest MotorPrivateCarImport(bool lockVersion = true) => new()
    {
        Definition = System.Text.Json.JsonSerializer.Deserialize<ProductArtefact>(MotorPrivateCarJson(), SharedKernelJson.Options)
            ?? throw new InvalidOperationException("The motor seed is empty."),
        Lock = lockVersion,
    };
}
