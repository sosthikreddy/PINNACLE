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

-- Step 3.1: Inventory Items, FEFO Stock Batches, Immutable Stock Movements, BOMs, Draft POs & AvT

CREATE TABLE IF NOT EXISTS public.stock_items (
    stock_item_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    sku TEXT NOT NULL,
    name TEXT NOT NULL,
    base_unit TEXT NOT NULL,
    purchase_unit TEXT NOT NULL,
    conversion_factor NUMERIC(18, 4) NOT NULL CHECK (conversion_factor > 0),
    valuation_method TEXT NOT NULL DEFAULT 'FIFO',
    min_level_qty NUMERIC(18, 4) NOT NULL DEFAULT 0,
    par_level_qty NUMERIC(18, 4) NOT NULL DEFAULT 0,
    unit_cost_minor BIGINT NOT NULL DEFAULT 0,
    is_perishable BOOLEAN NOT NULL DEFAULT FALSE,
    current_qty NUMERIC(18, 4) NOT NULL DEFAULT 0 CHECK (current_qty >= 0),
    UNIQUE (outlet_id, sku)
);

CREATE TABLE IF NOT EXISTS public.stock_batches (
    batch_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    stock_item_id UUID NOT NULL REFERENCES public.stock_items(stock_item_id),
    batch_code TEXT NOT NULL,
    received_qty NUMERIC(18, 4) NOT NULL CHECK (received_qty >= 0),
    remaining_qty NUMERIC(18, 4) NOT NULL CHECK (remaining_qty >= 0),
    unit_cost_minor BIGINT NOT NULL DEFAULT 0,
    expiry_utc TIMESTAMPTZ NULL,
    received_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.stock_movements (
    movement_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    stock_item_id UUID NOT NULL REFERENCES public.stock_items(stock_item_id),
    batch_id UUID NULL REFERENCES public.stock_batches(batch_id),
    order_id UUID NULL,
    movement_type TEXT NOT NULL,
    delta_qty NUMERIC(18, 4) NOT NULL,
    unit_cost_minor BIGINT NOT NULL DEFAULT 0,
    reason TEXT NULL,
    idempotency_key UUID NOT NULL UNIQUE,
    occurred_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.menu_boms (
    bom_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    menu_item_id UUID NOT NULL REFERENCES public.menu_items(item_id),
    stock_item_id UUID NOT NULL REFERENCES public.stock_items(stock_item_id),
    quantity_base_units NUMERIC(18, 4) NOT NULL CHECK (quantity_base_units > 0),
    channel_filter TEXT NOT NULL DEFAULT 'ALL'
);

CREATE TABLE IF NOT EXISTS public.draft_purchase_orders (
    draft_po_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    stock_item_id UUID NOT NULL REFERENCES public.stock_items(stock_item_id),
    suggested_qty NUMERIC(18, 4) NOT NULL CHECK (suggested_qty > 0),
    status TEXT NOT NULL DEFAULT 'DRAFT',
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE OR REPLACE FUNCTION public.fn_block_stock_movement_mutation()
RETURNS TRIGGER
LANGUAGE plpgsql
AS $$
BEGIN
    RAISE EXCEPTION 'STOCK_LEDGER_IMMUTABLE: Append-only stock_movements cannot be updated or deleted.'
        USING ERRCODE = '42501';
END;
$$;

DROP TRIGGER IF EXISTS trg_stock_movements_immutable ON public.stock_movements;
CREATE TRIGGER trg_stock_movements_immutable
    BEFORE UPDATE OR DELETE ON public.stock_movements
    FOR EACH ROW
    EXECUTE FUNCTION public.fn_block_stock_movement_mutation();
