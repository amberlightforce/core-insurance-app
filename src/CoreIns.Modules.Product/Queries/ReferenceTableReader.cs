using CoreIns.Modules.Product.Contracts;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Results;

namespace CoreIns.Modules.Product.Queries;

/// <summary><see cref="IReferenceTableReader"/> over <see cref="ReferenceTableQueries"/> (the same lookup as <c>pfc.ReferenceTable.get</c>).</summary>
internal sealed class ReferenceTableReader(ReferenceTableQueries queries) : IReferenceTableReader
{
    public async Task<Result<ReferenceTableData>> GetAsync(string code, BusinessDate validAt, CancellationToken cancellationToken = default)
    {
        var result = await queries.GetTableAsync(code, null, validAt, cancellationToken).ConfigureAwait(false);
        if (result.IsFailure)
        {
            return result.Error;
        }

        var t = result.Value;
        return new ReferenceTableData(t.Code, t.Version, t.Hash.ToString(), [.. t.Rows.Select(r => new ReferenceTableEntry(r.Key, r.Values))]);
    }
}
