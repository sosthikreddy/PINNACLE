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

-- Step 2.4: Double-Entry Khata Credit Ledger, Invoice Allocations, Settlement Receipts & Aging

CREATE TABLE IF NOT EXISTS public.khata_accounts (
    khata_account_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    customer_id UUID NOT NULL REFERENCES public.customers(customer_id),
    credit_limit_minor BIGINT NOT NULL CHECK (credit_limit_minor >= 0),
    current_balance_minor BIGINT NOT NULL DEFAULT 0 CHECK (current_balance_minor >= 0),
    payment_terms_days INT NOT NULL DEFAULT 30,
    status TEXT NOT NULL DEFAULT 'ACTIVE',
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (outlet_id, customer_id)
);

CREATE TABLE IF NOT EXISTS public.khata_settlement_sequences (
    outlet_id UUID PRIMARY KEY,
    series_prefix TEXT NOT NULL DEFAULT 'KH',
    last_sequence_no BIGINT NOT NULL DEFAULT 0
);

CREATE TABLE IF NOT EXISTS public.khata_ledger_entries (
    entry_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    khata_account_id UUID NOT NULL REFERENCES public.khata_accounts(khata_account_id),
    invoice_id UUID NULL REFERENCES public.invoices(invoice_id),
    credit_note_id UUID NULL REFERENCES public.credit_notes(credit_note_id),
    shift_id UUID NULL REFERENCES public.register_shifts(shift_id),
    entry_type TEXT NOT NULL,
    delta_minor BIGINT NOT NULL,
    balance_after_minor BIGINT NOT NULL,
    receipt_number TEXT NULL UNIQUE,
    tender_mode TEXT NULL,
    override_approval_id TEXT NULL,
    idempotency_key UUID NOT NULL UNIQUE,
    occurred_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.khata_invoice_allocations (
    allocation_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    khata_account_id UUID NOT NULL REFERENCES public.khata_accounts(khata_account_id),
    invoice_id UUID NOT NULL REFERENCES public.invoices(invoice_id),
    original_debit_minor BIGINT NOT NULL CHECK (original_debit_minor > 0),
    settled_minor BIGINT NOT NULL DEFAULT 0 CHECK (settled_minor >= 0),
    reversed_minor BIGINT NOT NULL DEFAULT 0 CHECK (reversed_minor >= 0),
    invoiced_at_utc TIMESTAMPTZ NOT NULL
);

CREATE OR REPLACE FUNCTION public.fn_block_khata_ledger_mutation()
RETURNS TRIGGER
LANGUAGE plpgsql
AS $$
BEGIN
    RAISE EXCEPTION 'KHATA_LEDGER_IMMUTABLE: Double-entry Khata ledger entries cannot be altered or deleted.'
        USING ERRCODE = '42501';
END;
$$;

DROP TRIGGER IF EXISTS trg_khata_ledger_immutable ON public.khata_ledger_entries;
CREATE TRIGGER trg_khata_ledger_immutable
    BEFORE UPDATE OR DELETE ON public.khata_ledger_entries
    FOR EACH ROW
    EXECUTE FUNCTION public.fn_block_khata_ledger_mutation();
