using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CoreIns.Modules.Finance.Services;

/// <summary>One account of the period trial balance (functional currency; amounts as invariant two-place decimal text).</summary>
internal sealed record EvidenceBalance(string Book, string Account, string Debit, string Credit, string Balance);

/// <summary>A close task sign-off of the period.</summary>
internal sealed record EvidenceSignOff(string Task, string Status, string? SignedOffBy, string? SignedOffAt, string? Reason, bool BreakAccepted);

/// <summary>A reconciliation run of the period.</summary>
internal sealed record EvidenceReconRun(string Definition, int RunNo, string State, string RanBy, string RanAt, int OpenBreaks, string Totals);

/// <summary>A reconciliation break of the period with its decision.</summary>
internal sealed record EvidenceReconBreak(
    string Definition, string Currency, string Kind, string State, string SourceAmount, string LedgerAmount, string CreatedAt, string? DecidedBy, string? DecidedAt, string? Reason, string? Resolution);

/// <summary>One line of a manual journal dated in the period (the journal's fields repeat on each line).</summary>
internal sealed record EvidenceManualJournalLine(
    string Number, string Status, string Book, string AccountingDate, string Currency, string Description, string EvidenceRef, string CreatedBy, string CreatedAt,
    string? DecidedBy, string? DecidedAt, string? DecisionReason, int LineNo, string Account, string Side, string Amount);

/// <summary>Everything an evidence pack holds. It contains no clock and no caller: the same facts give the same archive bytes.</summary>
internal sealed record EvidenceInput(
    string Period, string Currency, IReadOnlyList<EvidenceBalance> Balances, IReadOnlyList<EvidenceSignOff> SignOffs, IReadOnlyList<EvidenceReconRun> ReconRuns,
    IReadOnlyList<EvidenceReconBreak> ReconBreaks, IReadOnlyList<EvidenceManualJournalLine> ManualJournals);

/// <summary>A file inside the archive.</summary>
internal sealed record EvidenceEntry(string Name, string Sha256, int Rows);

/// <summary>The archive bytes with their hash and the per-file hashes.</summary>
internal sealed record EvidenceArchive(byte[] Content, string Sha256, IReadOnlyList<EvidenceEntry> Entries)
{
    public static string FileName(string period) => $"close-evidence-{period}.zip";
}

/// <summary>
/// Builds the close evidence archive of one period (BO-FIN-05): a ZIP of CSV files (trial balance, sign-offs, reconciliation runs and breaks, manual journals) and a
/// manifest with the hash of each. Rows are ordered ordinally, entries have a fixed timestamp and are stored uncompressed, so the bytes and the SHA-256 depend on the facts alone.
/// </summary>
internal static class EvidencePackBuilder
{
    public const string ContentType = "application/zip";

    private static readonly DateTimeOffset FixedTime = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static EvidenceArchive Build(EvidenceInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var files = new List<(string Name, byte[] Bytes, int Rows)>
        {
            Csv("trial-balance.csv", ["book", "account", "debit", "credit", "balance"],
                [.. input.Balances.OrderBy(b => b.Book, StringComparer.Ordinal).ThenBy(b => b.Account, StringComparer.Ordinal).Select(b => (string?[])[b.Book, b.Account, b.Debit, b.Credit, b.Balance])]),
            Csv("signoffs.csv", ["task", "status", "signedOffBy", "signedOffAt", "reason", "breakAccepted"],
                [.. input.SignOffs.OrderBy(s => s.Task, StringComparer.Ordinal).Select(s => (string?[])[s.Task, s.Status, s.SignedOffBy, s.SignedOffAt, s.Reason, s.BreakAccepted ? "true" : "false"])]),
            Csv("reconciliation-runs.csv", ["definition", "runNo", "state", "ranBy", "ranAt", "openBreaks", "totals"],
                [.. input.ReconRuns.OrderBy(r => r.Definition, StringComparer.Ordinal).ThenBy(r => r.RunNo)
                    .Select(r => (string?[])[r.Definition, r.RunNo.ToString(CultureInfo.InvariantCulture), r.State, r.RanBy, r.RanAt, r.OpenBreaks.ToString(CultureInfo.InvariantCulture), r.Totals])]),
            Csv("reconciliation-breaks.csv", ["definition", "currency", "kind", "state", "sourceAmount", "ledgerAmount", "createdAt", "decidedBy", "decidedAt", "reason", "resolution"],
                [.. input.ReconBreaks.OrderBy(b => b.Definition, StringComparer.Ordinal).ThenBy(b => b.Currency, StringComparer.Ordinal).ThenBy(b => b.CreatedAt, StringComparer.Ordinal).ThenBy(b => b.Kind, StringComparer.Ordinal)
                    .Select(b => (string?[])[b.Definition, b.Currency, b.Kind, b.State, b.SourceAmount, b.LedgerAmount, b.CreatedAt, b.DecidedBy, b.DecidedAt, b.Reason, b.Resolution])]),
            Csv("manual-journals.csv", ["number", "status", "book", "accountingDate", "currency", "description", "evidenceRef", "createdBy", "createdAt", "decidedBy", "decidedAt", "decisionReason", "lineNo", "account", "side", "amount"],
                [.. input.ManualJournals.OrderBy(m => m.Number, StringComparer.Ordinal).ThenBy(m => m.LineNo)
                    .Select(m => (string?[])[m.Number, m.Status, m.Book, m.AccountingDate, m.Currency, m.Description, m.EvidenceRef, m.CreatedBy, m.CreatedAt, m.DecidedBy, m.DecidedAt, m.DecisionReason, m.LineNo.ToString(CultureInfo.InvariantCulture), m.Account, m.Side, m.Amount])]),
        };

        var entries = files.Select(f => new EvidenceEntry(f.Name, Hash(f.Bytes), f.Rows)).ToList();
        var manifest = JsonSerializer.SerializeToUtf8Bytes(new
        {
            kind = "FIN_CLOSE_EVIDENCE",
            period = input.Period,
            currency = input.Currency,
            files = entries.Select(e => new { name = e.Name, sha256 = e.Sha256, rows = e.Rows }).ToList(),
        });
        files.Add(("manifest.json", manifest, entries.Count));

        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, bytes, _) in files)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
                entry.LastWriteTime = FixedTime;
                using var target = entry.Open();
                target.Write(bytes);
            }
        }

        var content = stream.ToArray();
        return new EvidenceArchive(content, Hash(content), entries);
    }

    public static string Hash(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    private static (string Name, byte[] Bytes, int Rows) Csv(string name, string[] header, List<string?[]> rows)
    {
        var text = new StringBuilder();
        text.Append(string.Join(',', header)).Append('\n');
        foreach (var row in rows)
        {
            text.Append(string.Join(',', row.Select(Cell))).Append('\n');
        }

        return (name, new UTF8Encoding(false).GetBytes(text.ToString()), rows.Count);
    }

    private static string Cell(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        // A leading formula character is neutralised for spreadsheet readers (numbers keep their sign); the cell is quoted when it holds a separator, quote or line break.
        var formula = value[0] is '=' or '+' or '-' or '@' && !decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out _);
        var safe = formula ? "'" + value : value;
        return safe.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? "\"" + safe.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : safe;
    }
}
