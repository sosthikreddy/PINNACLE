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

-- Slice 4: Bakery Pre-Orders, Deferred Advance Receipts, Scale Tare & Embedded Weight/Price Barcodes

CREATE TABLE IF NOT EXISTS public.advance_receipt_sequences (
    outlet_id UUID PRIMARY KEY,
    series_prefix TEXT NOT NULL DEFAULT 'ADV',
    last_sequence_no BIGINT NOT NULL DEFAULT 0
);

CREATE TABLE IF NOT EXISTS public.bakery_preorders (
    preorder_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    customer_id UUID NULL REFERENCES public.customers(customer_id),
    advance_receipt_number TEXT NOT NULL UNIQUE,
    pickup_datetime_utc TIMESTAMPTZ NOT NULL,
    custom_specs_json JSONB NOT NULL,
    estimated_total_minor BIGINT NOT NULL CHECK (estimated_total_minor >= 0),
    advance_paid_minor BIGINT NOT NULL DEFAULT 0 CHECK (advance_paid_minor >= 0),
    status TEXT NOT NULL DEFAULT 'BOOKED' CHECK (status IN ('BOOKED', 'IN_PREP', 'READY', 'FULFILLED', 'CANCELLED')),
    shift_id_booked UUID NULL REFERENCES public.register_shifts(shift_id),
    advance_tender_mode TEXT NOT NULL DEFAULT 'CASH',
    final_order_id UUID NULL REFERENCES public.pos_orders(order_id),
    final_invoice_id UUID NULL REFERENCES public.invoices(invoice_id),
    idempotency_key UUID NOT NULL UNIQUE,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_bakery_preorders_outlet_pickup
    ON public.bakery_preorders (outlet_id, status, pickup_datetime_utc);

CREATE TABLE IF NOT EXISTS public.scale_barcode_prefixes (
    prefix_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    prefix_digits TEXT NOT NULL,
    embedded_type TEXT NOT NULL CHECK (embedded_type IN ('WEIGHT_GRAMS', 'PRICE_MINOR')),
    sku_digits INT NOT NULL DEFAULT 5,
    value_digits INT NOT NULL DEFAULT 5,
    UNIQUE (outlet_id, prefix_digits)
);

ALTER TABLE public.menu_items
    ADD COLUMN IF NOT EXISTS price_per_kg_minor BIGINT NULL,
    ADD COLUMN IF NOT EXISTS default_tare_grams NUMERIC(10, 2) NOT NULL DEFAULT 0;
