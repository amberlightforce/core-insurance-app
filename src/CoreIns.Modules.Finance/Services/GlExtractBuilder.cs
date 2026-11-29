using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CoreIns.Modules.Finance.Domain;

namespace CoreIns.Modules.Finance.Services;

/// <summary>One summarised line of an extract: the book and account with a debit and a credit amount (both non-negative, at most one non-zero in a corrective line).</summary>
internal readonly record struct GlLine(string Book, string Account, decimal Debit, decimal Credit);

/// <summary>The target systems a GL extract can be made for (BO-FIN-13). Only the neutral summary layout is ours; every other layout is not verified against a real GL system and is Unverified, which Production refuses (fail closed).</summary>
internal static class GlTargets
{
    public const string SummaryCsv = "SUMMARY_CSV";
    public const string ErpJournalV1 = "ERP_JOURNAL_V1";

    public const string NotExternal = "NotExternal";
    public const string Unverified = "Unverified";

    // TODO(hardening): the ERP layout is a placeholder with no target system behind it; replace it with the real GL import layout once one is chosen (survey question 2).
    public static string? LegalStatusOf(string target) => target switch
    {
        SummaryCsv => NotExternal,
        ErpJournalV1 => Unverified,
        _ => null,
    };

    public static string ContentTypeOf(string target) => target == ErpJournalV1 ? "text/plain; charset=utf-8" : "text/csv; charset=utf-8";
}

/// <summary>
/// Builds the bytes of a GL extract (BO-FIN-13). The file depends on nothing but its arguments (no clock, no culture, lines ordered by book and account),
/// so the same extract always yields the same bytes and the same SHA-256; a replay is returned from the stored bytes anyway.
/// </summary>
internal static class GlExtractBuilder
{
    public static byte[] Build(string target, string period, string kind, int sequence, string currency, IReadOnlyList<GlLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var ordered = lines.OrderBy(l => l.Book, StringComparer.Ordinal).ThenBy(l => l.Account, StringComparer.Ordinal).ToList();
        var debit = ordered.Sum(l => l.Debit);
        var credit = ordered.Sum(l => l.Credit);
        var text = new StringBuilder();
        var seq = sequence.ToString(CultureInfo.InvariantCulture);
        if (target == GlTargets.ErpJournalV1)
        {
            text.Append("HDR;").Append(period).Append(';').Append(kind).Append(';').Append(seq).Append(';').Append(currency).Append('\n');
            foreach (var l in ordered)
            {
                if (l.Debit != 0m)
                {
                    text.Append("LN;").Append(Field(l.Book, ';')).Append(';').Append(Field(l.Account, ';')).Append(";D;").Append(Reconciliation.Text(l.Debit)).Append('\n');
                }

                if (l.Credit != 0m)
                {
                    text.Append("LN;").Append(Field(l.Book, ';')).Append(';').Append(Field(l.Account, ';')).Append(";C;").Append(Reconciliation.Text(l.Credit)).Append('\n');
                }
            }

            text.Append("TRL;").Append(ordered.Count.ToString(CultureInfo.InvariantCulture)).Append(';').Append(Reconciliation.Text(debit)).Append(';').Append(Reconciliation.Text(credit)).Append('\n');
        }
        else
        {
            text.Append("#GLEXTRACT,SUMMARY,v1,").Append(period).Append(',').Append(kind).Append(',').Append(seq).Append(',').Append(currency).Append('\n');
            text.Append("book,account,debit,credit\n");
            foreach (var l in ordered)
            {
                text.Append(Field(l.Book, ',')).Append(',').Append(Field(l.Account, ',')).Append(',').Append(Reconciliation.Text(l.Debit)).Append(',').Append(Reconciliation.Text(l.Credit)).Append('\n');
            }

            text.Append("#TOTAL,").Append(ordered.Count.ToString(CultureInfo.InvariantCulture)).Append(',').Append(Reconciliation.Text(debit)).Append(',').Append(Reconciliation.Text(credit)).Append('\n');
        }

        return new UTF8Encoding(false).GetBytes(text.ToString());
    }

    public static string Hash(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    public static string FileName(string target, string period, string kind, int sequence) =>
        string.Create(CultureInfo.InvariantCulture, $"gl-{period}-{(kind == "CORRECTIVE" ? "corr" : "init")}-{sequence:000}.{(target == GlTargets.ErpJournalV1 ? "txt" : "csv")}");

    /// <summary>A field of the file; the separator, a quote and a line break are escaped so the layout cannot be broken by an account code.</summary>
    internal static string Field(string value, char separator) =>
        value.IndexOfAny([separator, '"', '\n', '\r']) < 0 ? value : "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
}
