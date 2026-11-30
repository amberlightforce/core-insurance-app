using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreIns.Modules.Documents.Persistence.Migrations
{
    /// <summary>
    /// Seeds the cover note (DT-PROOF-OF-COVER) and the IPID (DT-IPID) templates (BO-DOC-08): data only, the model is unchanged. The texts are
    /// illustrative drafts, not approved legal wording.
    /// </summary>
    [DbContext(typeof(DocumentsDbContext))]
    [Migration("20261129100000_SeedProofOfCoverAndIpidTemplates")]
    public partial class SeedProofOfCoverAndIpidTemplates : Microsoft.EntityFrameworkCore.Migrations.Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                INSERT INTO doc.document_type (document_type, default_medium, title_el, title_en, required_fields, customer_visible)
                VALUES ('DT-PROOF-OF-COVER', 'EMAIL', $q$Βεβαίωση ασφαλιστικής κάλυψης$q$, $q$Proof of cover$q$, ARRAY['policyNumber','productCode','termFrom','termTo','currency','total','issuedOn'], true),
                       ('DT-IPID', 'EMAIL', $q$Ενημερωτικό έγγραφο προϊόντος (IPID)$q$, $q$Insurance product information document (IPID)$q$, ARRAY['productCode','productVersion','offering','issuedOn'], true);
                """);
            migrationBuilder.Sql("""
                INSERT INTO doc.template (template_id, document_type, version, status, valid_from, title_el, body_el, title_en, body_en, approved_at, approved_by)
                VALUES (gen_random_uuid(), 'DT-PROOF-OF-COVER', 1, 'APPROVED', DATE '2000-01-01', $q$Βεβαίωση ασφαλιστικής κάλυψης$q$, $q$<p>Βεβαιώνεται ότι το ασφαλιστήριο {{policyNumber}} (προϊόν {{productCode}}, έκδοση {{productVersion}}) καλύπτει από {{termFrom}} έως {{termTo}} (περίοδος {{termNumber}}). Συνολικό ποσό: {{total}} {{currency}}.</p><p>Εκδόθηκε στις {{issuedOn}}.</p>$q$, $q$Proof of cover$q$, $q$<p>This certifies that policy {{policyNumber}} (product {{productCode}}, version {{productVersion}}) provides cover from {{termFrom}} to {{termTo}} (term {{termNumber}}). Total: {{total}} {{currency}}.</p><p>Issued on {{issuedOn}}.</p>$q$, now(), 'seed'),
                       (gen_random_uuid(), 'DT-IPID', 1, 'APPROVED', DATE '2000-01-01', $q$Ενημερωτικό έγγραφο προϊόντος (IPID)$q$, $q$<p>Προϊόν {{productCode}}, έκδοση {{productVersion}}, προσφορά {{offering}}.</p><p>Σύντομη περιγραφή του προϊόντος, των καλύψεων και των εξαιρέσεων. Εκδόθηκε στις {{issuedOn}}.</p>$q$, $q$Insurance product information document (IPID)$q$, $q$<p>Product {{productCode}}, version {{productVersion}}, offering {{offering}}.</p><p>Summary of the product, its cover and exclusions. Issued on {{issuedOn}}.</p>$q$, now(), 'seed');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM doc.template WHERE document_type IN ('DT-PROOF-OF-COVER', 'DT-IPID');");
            migrationBuilder.Sql("DELETE FROM doc.document_type WHERE document_type IN ('DT-PROOF-OF-COVER', 'DT-IPID');");
        }
    }
}
