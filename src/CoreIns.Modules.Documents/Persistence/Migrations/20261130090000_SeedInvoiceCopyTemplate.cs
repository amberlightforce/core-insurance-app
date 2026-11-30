using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Documents.Persistence.Migrations
{
    /// <summary>Seeds the invoice copy letter (BO-BIL-05): data only, the model is unchanged. The text is an illustrative draft, not approved legal wording.</summary>
    [DbContext(typeof(DocumentsDbContext))]
    [Migration("20261130090000_SeedInvoiceCopyTemplate")]
    public partial class SeedInvoiceCopyTemplate : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                INSERT INTO doc.document_type (document_type, default_medium, title_el, title_en, required_fields, customer_visible)
                VALUES ('DT-INVOICE-COPY', 'EMAIL', $q$Αντίγραφο τιμολογίου$q$, $q$Invoice copy$q$, ARRAY['customerName','invoiceNumber','issueDate','dueDate','total','currency'], true);
                """);
            migrationBuilder.Sql("""
                INSERT INTO doc.template (template_id, document_type, version, status, valid_from, title_el, body_el, title_en, body_en, approved_at, approved_by)
                VALUES (gen_random_uuid(), 'DT-INVOICE-COPY', 1, 'APPROVED', DATE '2000-01-01', $q$Αντίγραφο τιμολογίου$q$, $q$<p>{{customerName}}, επισυνάπτεται αντίγραφο του τιμολογίου {{invoiceNumber}} (ασφαλιστήριο {{policyNo}}), έκδοση {{issueDate}}, λήξη {{dueDate}}, ποσό {{total}} {{currency}}.</p>$q$, $q$Invoice copy$q$, $q$<p>{{customerName}}, this is a copy of invoice {{invoiceNumber}} (policy {{policyNo}}), issued {{issueDate}}, due {{dueDate}}, amount {{total}} {{currency}}.</p>$q$, now(), 'seed');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM doc.template WHERE document_type = 'DT-INVOICE-COPY';");
            migrationBuilder.Sql("DELETE FROM doc.document_type WHERE document_type = 'DT-INVOICE-COPY';");
        }
    }
}
