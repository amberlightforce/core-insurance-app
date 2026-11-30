namespace CoreIns.Modules.Billing.Persistence;

/// <summary>
/// BO-BIL-02: the ledger rules of a term move (<c>TERM_MOVED</c>: per ledger account a leg through the inter-account clearing LA-20, qualifier
/// <c>OUT:LA-xx</c> debits LA-20 and credits the account, <c>IN:LA-xx</c> debits the account and credits LA-20) and the guarded way to re-point the
/// invoices of a term: the invoice's account is frozen, except while <c>bil.repoint_term_invoices</c> runs (it sets the transaction-local flag
/// <c>bil.term_move</c> for the one statement).
/// </summary>
internal static class TermMoveSql
{
    /// <summary>Ledger accounts whose term balance can move with a term (the others refuse the move).</summary>
    public static readonly string[] MovableAccounts = ["LA-01", "LA-02", "LA-04", "LA-05", "LA-06", "LA-07", "LA-27"];

    public const string Up = """
        INSERT INTO bil.ledger_rule (rule_id, version, event_type, charge_category, bill_mode, jurisdiction, qualifier,
            debit_account, credit_account, amount_expression, valid_from, valid_to, source)
        SELECT 'BLR-TERM-MOVE-OUT-' || c, 1, 'TERM_MOVED', '*', 'DIRECT_BILL', '*', 'OUT:' || c, 'LA-20', c, 'AMOUNT', DATE '2000-01-01', NULL::date,
               'BO-BIL-02 (term move: the account balance leaves through the transfer clearing)'
        FROM unnest(ARRAY['LA-01','LA-02','LA-04','LA-05','LA-06','LA-07','LA-27']) AS c
        UNION ALL
        SELECT 'BLR-TERM-MOVE-IN-' || c, 1, 'TERM_MOVED', '*', 'DIRECT_BILL', '*', 'IN:' || c, c, 'LA-20', 'AMOUNT', DATE '2000-01-01', NULL::date,
               'BO-BIL-02 (term move: the account balance arrives from the transfer clearing)'
        FROM unnest(ARRAY['LA-01','LA-02','LA-04','LA-05','LA-06','LA-07','LA-27']) AS c;

        CREATE OR REPLACE FUNCTION bil.freeze_invoice() RETURNS trigger LANGUAGE plpgsql AS $fn$
        BEGIN
            IF (NEW.total, NEW.currency, NEW.invoice_number, NEW.transaction_id, NEW.kind, NEW.original_invoice_id)
               IS DISTINCT FROM (OLD.total, OLD.currency, OLD.invoice_number, OLD.transaction_id, OLD.kind, OLD.original_invoice_id)
               OR (NEW.billing_account_id IS DISTINCT FROM OLD.billing_account_id AND COALESCE(current_setting('bil.term_move', true), '') <> 'on') THEN
                RAISE EXCEPTION 'bil.invoice amounts and numbers are frozen once written' USING ERRCODE = 'BL004';
            END IF;
            RETURN NEW;
        END
        $fn$;

        CREATE FUNCTION bil.repoint_term_invoices(p_term uuid, p_from uuid, p_to uuid) RETURNS integer LANGUAGE plpgsql AS $fn$
        DECLARE
            moved integer;
        BEGIN
            PERFORM set_config('bil.term_move', 'on', true);
            UPDATE bil.invoice SET billing_account_id = p_to, record_version = record_version + 1, updated_at = now()
            WHERE term_id = p_term AND billing_account_id = p_from;
            GET DIAGNOSTICS moved = ROW_COUNT;
            PERFORM set_config('bil.term_move', 'off', true);
            RETURN moved;
        END
        $fn$;
        """;

    public const string Down = """
        DROP FUNCTION IF EXISTS bil.repoint_term_invoices(uuid, uuid, uuid);
        CREATE OR REPLACE FUNCTION bil.freeze_invoice() RETURNS trigger LANGUAGE plpgsql AS $fn$
        BEGIN
            IF (NEW.total, NEW.currency, NEW.invoice_number, NEW.billing_account_id, NEW.transaction_id, NEW.kind, NEW.original_invoice_id)
               IS DISTINCT FROM (OLD.total, OLD.currency, OLD.invoice_number, OLD.billing_account_id, OLD.transaction_id, OLD.kind, OLD.original_invoice_id) THEN
                RAISE EXCEPTION 'bil.invoice amounts and numbers are frozen once written' USING ERRCODE = 'BL004';
            END IF;
            RETURN NEW;
        END
        $fn$;
        DELETE FROM bil.ledger_rule WHERE rule_id LIKE 'BLR-TERM-MOVE-%';
        """;
}
