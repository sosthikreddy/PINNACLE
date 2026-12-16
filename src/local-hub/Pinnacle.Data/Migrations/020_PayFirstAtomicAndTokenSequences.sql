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

-- Slice 2: Atomic PAY_FIRST Sequences, Live Token Display Queue & Shift Advance Cash Tracking

CREATE TABLE IF NOT EXISTS public.token_daily_sequences (
    outlet_id UUID NOT NULL,
    business_date DATE NOT NULL,
    last_sequence_no INT NOT NULL DEFAULT 0,
    updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (outlet_id, business_date)
);

CREATE TABLE IF NOT EXISTS public.token_display_queue (
    token_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    order_id UUID NOT NULL REFERENCES public.pos_orders(order_id) ON DELETE CASCADE,
    invoice_id UUID NOT NULL REFERENCES public.invoices(invoice_id),
    business_date DATE NOT NULL,
    token_number INT NOT NULL,
    token_display_number TEXT NOT NULL,
    status TEXT NOT NULL DEFAULT 'PREPARING' CHECK (status IN ('PREPARING', 'READY', 'COLLECTED')),
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    ready_at_utc TIMESTAMPTZ NULL,
    collected_at_utc TIMESTAMPTZ NULL,
    UNIQUE (outlet_id, business_date, token_number)
);

CREATE INDEX IF NOT EXISTS idx_token_display_queue_active
    ON public.token_display_queue (outlet_id, business_date, status, token_number);

ALTER TABLE public.pos_orders
    ADD COLUMN IF NOT EXISTS token_display_number TEXT NULL;

ALTER TABLE public.register_shifts
    ADD COLUMN IF NOT EXISTS cash_advance_deposits_minor BIGINT NOT NULL DEFAULT 0;

ALTER TABLE public.deferred_revenue_ledger
    ADD COLUMN IF NOT EXISTS shift_id UUID NULL,
    ADD COLUMN IF NOT EXISTS tender_mode TEXT NULL DEFAULT 'CASH';
