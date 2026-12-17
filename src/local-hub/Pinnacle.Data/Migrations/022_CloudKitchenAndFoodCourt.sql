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

-- Slice 5: Cloud Kitchen Multi-Brand Virtual Menus & Food Court Multi-Stall KOT Routing / Settlement Ledger

CREATE TABLE IF NOT EXISTS public.virtual_brands (
    brand_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    brand_code TEXT NOT NULL,
    brand_name TEXT NOT NULL,
    logo_url TEXT NULL,
    receipt_header_line1 TEXT NOT NULL,
    receipt_header_line2 TEXT NULL,
    gstin_override TEXT NULL,
    aggregator_store_ids_json JSONB NOT NULL DEFAULT '{}'::jsonb,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (outlet_id, brand_code)
);

CREATE TABLE IF NOT EXISTS public.virtual_brand_menu_items (
    mapping_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    brand_id UUID NOT NULL REFERENCES public.virtual_brands(brand_id) ON DELETE CASCADE,
    master_item_id UUID NOT NULL REFERENCES public.menu_items(item_id) ON DELETE CASCADE,
    brand_display_name TEXT NOT NULL,
    brand_price_minor BIGINT NOT NULL CHECK (brand_price_minor >= 0),
    kitchen_station_override TEXT NULL,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    UNIQUE (outlet_id, brand_id, master_item_id)
);

CREATE TABLE IF NOT EXISTS public.vendor_stalls (
    stall_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    stall_code TEXT NOT NULL,
    stall_name TEXT NOT NULL,
    kot_station_id TEXT NOT NULL,
    kot_printer_ip TEXT NULL,
    commission_bps INT NOT NULL DEFAULT 1500 CHECK (commission_bps >= 0 AND commission_bps <= 10000),
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (outlet_id, stall_code)
);

CREATE TABLE IF NOT EXISTS public.menu_item_vendor_stalls (
    outlet_id UUID NOT NULL,
    item_id UUID NOT NULL REFERENCES public.menu_items(item_id) ON DELETE CASCADE,
    stall_id UUID NOT NULL REFERENCES public.vendor_stalls(stall_id) ON DELETE CASCADE,
    PRIMARY KEY (outlet_id, item_id)
);

CREATE TABLE IF NOT EXISTS public.vendor_settlement_ledger (
    entry_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    stall_id UUID NOT NULL REFERENCES public.vendor_stalls(stall_id),
    order_id UUID NOT NULL REFERENCES public.pos_orders(order_id),
    invoice_id UUID NOT NULL REFERENCES public.invoices(invoice_id),
    shift_id UUID NULL REFERENCES public.register_shifts(shift_id),
    gross_sales_minor BIGINT NOT NULL CHECK (gross_sales_minor >= 0),
    commission_bps_applied INT NOT NULL CHECK (commission_bps_applied >= 0 AND commission_bps_applied <= 10000),
    platform_commission_minor BIGINT NOT NULL CHECK (platform_commission_minor >= 0),
    net_vendor_payable_minor BIGINT NOT NULL CHECK (net_vendor_payable_minor >= 0),
    idempotency_key UUID NOT NULL,
    occurred_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CHECK (gross_sales_minor = platform_commission_minor + net_vendor_payable_minor),
    UNIQUE (outlet_id, idempotency_key, stall_id)
);

CREATE OR REPLACE FUNCTION public.fn_block_vendor_settlement_mutation()
RETURNS TRIGGER
LANGUAGE plpgsql
AS $$
BEGIN
    RAISE EXCEPTION 'VENDOR_SETTLEMENT_IMMUTABLE: Vendor settlement ledger entries cannot be edited or deleted.'
        USING ERRCODE = '42501';
END;
$$;

DROP TRIGGER IF EXISTS trg_vendor_settlement_immutable ON public.vendor_settlement_ledger;
CREATE TRIGGER trg_vendor_settlement_immutable
    BEFORE UPDATE OR DELETE ON public.vendor_settlement_ledger
    FOR EACH ROW
    EXECUTE FUNCTION public.fn_block_vendor_settlement_mutation();
