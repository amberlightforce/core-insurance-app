using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Results;

namespace CoreIns.Modules.Product.Contracts;

/// <summary>One row of a reference table: its key and the named string values.</summary>
/// <param name="Key">Row key, e.g. a vehicle make.</param>
/// <param name="Values">Named values of the row.</param>
public sealed record ReferenceTableEntry(string Key, IReadOnlyDictionary<string, string> Values);

/// <summary>A reference table version as another module reads it.</summary>
/// <param name="Code">Table code, e.g. <c>MOTOR-GR.VEHICLE-MAKE-GROUPS</c>.</param>
/// <param name="Version">Version label.</param>
/// <param name="Hash">Content hash of the version (SHA-256 hex).</param>
/// <param name="Rows">The rows.</param>
public sealed record ReferenceTableData(string Code, string Version, string Hash, IReadOnlyList<ReferenceTableEntry> Rows);

/// <summary>
/// <c>pfc.ReferenceTable.get</c> in-process (D-ARC-16) for modules that look values up in a versioned table (UW valuation, BO-UW-10).
/// The legal entity is the caller's. A table that does not exist for the date is the error <c>PFC-ERR-UNKNOWN-REFERENCE-TABLE</c>.
/// </summary>
public interface IReferenceTableReader
{
    /// <summary>The version of table <paramref name="code"/> effective on <paramref name="validAt"/>.</summary>
    Task<Result<ReferenceTableData>> GetAsync(string code, BusinessDate validAt, CancellationToken cancellationToken = default);
}
