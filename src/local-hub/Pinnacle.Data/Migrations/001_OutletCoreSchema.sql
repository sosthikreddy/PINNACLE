-- Copyright (c) 2026 PINNACLE Software Technologies Pvt. Ltd. All Rights Reserved.
-- Proprietary and Confidential. This software, including its native executables, source code, database schemas,
-- Protobuf protocols, hardware driver abstractions, UI/UX designs, icons, documentation, and cryptographic
-- licensing mechanisms ("PINNACLE Platform"), is protected under applicable national copyright laws (including the
-- Indian Copyright Act, 1957, the U.S. Copyright Act / DMCA, and international treaties under the Berne
-- Convention and WIPO).
--
-- Strict Prohibitions: Except as explicitly authorized in a signed commercial license agreement with PINNACLE,
-- no party may copy, reproduce, distribute, sublicense, rent, lease, decompile, disassemble, reverse-engineer,
-- bypass licensing/TPM/Ed25519 protections, scrape protocols, or create derivative works from any part of the
-- PINNACLE Platform. Unauthorized use, piracy, or infringement will be prosecuted to the fullest extent of civil and
-- criminal law.

CREATE TABLE IF NOT EXISTS public.invoice_sequences (
    outlet_id UUID PRIMARY KEY,
    series_prefix TEXT NOT NULL,
    last_sequence_no BIGINT NOT NULL DEFAULT 0
);

CREATE TABLE IF NOT EXISTS public.invoices (
    invoice_id UUID PRIMARY KEY,
    tenant_id UUID NOT NULL,
    outlet_id UUID NOT NULL,
    sequence_no BIGINT NOT NULL,
    invoice_number TEXT NOT NULL UNIQUE,
    order_id UUID NOT NULL,
    shift_id UUID NOT NULL,
    jurisdiction_pack_id TEXT NOT NULL,
    currency_code TEXT NOT NULL,
    subtotal_minor BIGINT NOT NULL,
    discount_minor BIGINT NOT NULL,
    tax_total_minor BIGINT NOT NULL,
    grand_total_minor BIGINT NOT NULL,
    tax_breakdown_json JSONB NOT NULL,
    canonical_payload TEXT NOT NULL,
    prev_invoice_hash TEXT NOT NULL,
    invoice_hash TEXT NOT NULL,
    fiscal_signer_name TEXT NOT NULL,
    fiscal_payload TEXT NOT NULL,
    status TEXT NOT NULL DEFAULT 'CLOSED',
    issued_at_utc TIMESTAMPTZ NOT NULL,
    UNIQUE (outlet_id, sequence_no)
);

CREATE TABLE IF NOT EXISTS public.invoice_lines (
    line_id UUID PRIMARY KEY,
    invoice_id UUID NOT NULL REFERENCES public.invoices(invoice_id),
    item_name TEXT NOT NULL,
    hsn_sac_code TEXT NOT NULL,
    quantity INT NOT NULL,
    unit_price_minor BIGINT NOT NULL,
    taxable_minor BIGINT NOT NULL,
    tax_total_minor BIGINT NOT NULL,
    line_gross_total_minor BIGINT NOT NULL
);

CREATE TABLE IF NOT EXISTS public.credit_notes (
    credit_note_id UUID PRIMARY KEY,
    tenant_id UUID NOT NULL,
    outlet_id UUID NOT NULL,
    original_invoice_id UUID NOT NULL REFERENCES public.invoices(invoice_id),
    credit_note_number TEXT NOT NULL UNIQUE,
    reason TEXT NOT NULL,
    refund_total_minor BIGINT NOT NULL,
    issued_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.audit_events (
    event_id UUID PRIMARY KEY,
    tenant_id UUID NOT NULL,
    outlet_id UUID NOT NULL,
    actor_user_id UUID NOT NULL,
    actor_device_id UUID NOT NULL,
    action TEXT NOT NULL,
    resource_type TEXT NOT NULL,
    resource_id TEXT NOT NULL,
    details_json JSONB NOT NULL,
    occurred_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- Database triggers enforcing closed invoice immutability and append-only audit_events
CREATE OR REPLACE FUNCTION public.fn_block_closed_invoice_mutation()
RETURNS TRIGGER
LANGUAGE plpgsql
AS $$
BEGIN
    RAISE EXCEPTION 'CLOSED_INVOICE_IMMUTABLE: Closed invoices cannot be modified or deleted; issue an audited Credit Note instead.'
        USING ERRCODE = '42501';
END;
$$;

DROP TRIGGER IF EXISTS trg_invoices_immutable ON public.invoices;
CREATE TRIGGER trg_invoices_immutable
    BEFORE UPDATE OR DELETE ON public.invoices
    FOR EACH ROW
    EXECUTE FUNCTION public.fn_block_closed_invoice_mutation();

CREATE OR REPLACE FUNCTION public.fn_block_audit_event_mutation()
RETURNS TRIGGER
LANGUAGE plpgsql
AS $$
BEGIN
    RAISE EXCEPTION 'AUDIT_LOG_APPEND_ONLY: Audit events are strictly immutable.'
        USING ERRCODE = '42501';
END;
$$;

DROP TRIGGER IF EXISTS trg_audit_events_append_only ON public.audit_events;
CREATE TRIGGER trg_audit_events_append_only
    BEFORE UPDATE OR DELETE ON public.audit_events
    FOR EACH ROW
    EXECUTE FUNCTION public.fn_block_audit_event_mutation();
