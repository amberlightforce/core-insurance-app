using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Documents.Persistence.Migrations
{
    /// <summary>
    /// Seeds the claim conversation message (BO-CLM-12): the free-text message CLM sends to a claim party by e-mail, SMS or letter. Data only,
    /// the model is unchanged. The text is an illustrative draft, not approved legal wording.
    /// </summary>
    [DbContext(typeof(DocumentsDbContext))]
    [Migration("20261129120000_SeedClaimMessageTemplate")]
    public partial class SeedClaimMessageTemplate : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                INSERT INTO doc.document_type (document_type, default_medium, title_el, title_en, required_fields, customer_visible)
                VALUES ('DT-CLM-MESSAGE', 'EMAIL', $q$Μήνυμα για την αποζημίωσή σας$q$, $q$Message about your claim$q$, ARRAY['claimNumber','content'], true);
                """);
            migrationBuilder.Sql("""
                INSERT INTO doc.template (template_id, document_type, version, status, valid_from, title_el, body_el, title_en, body_en, approved_at, approved_by)
                VALUES (gen_random_uuid(), 'DT-CLM-MESSAGE', 1, 'APPROVED', DATE '2000-01-01', $q$Μήνυμα για την αποζημίωσή σας$q$, $q$<p>Ζημία {{claimNumber}}.</p><p>{{content}}</p>$q$, $q$Message about your claim$q$, $q$<p>Claim {{claimNumber}}.</p><p>{{content}}</p>$q$, now(), 'seed');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM doc.template WHERE document_type = 'DT-CLM-MESSAGE';");
            migrationBuilder.Sql("DELETE FROM doc.document_type WHERE document_type = 'DT-CLM-MESSAGE';");
        }
    }
}
