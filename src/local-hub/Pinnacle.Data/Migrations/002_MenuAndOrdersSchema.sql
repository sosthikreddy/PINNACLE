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

CREATE TABLE IF NOT EXISTS public.menu_categories (
    category_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    name_guest_lang TEXT NOT NULL,
    name_kitchen_lang TEXT NOT NULL,
    sort_order INT NOT NULL DEFAULT 0,
    is_active BOOLEAN NOT NULL DEFAULT TRUE
);

CREATE TABLE IF NOT EXISTS public.menu_items (
    item_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    category_id UUID NOT NULL REFERENCES public.menu_categories(category_id),
    short_code TEXT NOT NULL,
    sku TEXT NOT NULL,
    primary_media_id UUID NULL,
    gallery_media_ids UUID[] NOT NULL DEFAULT ARRAY[]::UUID[],
    name_guest_lang TEXT NOT NULL,
    name_kitchen_lang TEXT NOT NULL,
    dietary_type TEXT NOT NULL,
    allergen_tags TEXT[] NOT NULL DEFAULT ARRAY[]::TEXT[],
    tax_group_id TEXT NOT NULL,
    hsn_sac_code TEXT NOT NULL,
    kitchen_station_id TEXT NOT NULL,
    is_timed_item BOOLEAN NOT NULL DEFAULT FALSE,
    fractional_pricing_mode TEXT NOT NULL DEFAULT 'NONE',
    allow_discount BOOLEAN NOT NULL DEFAULT TRUE,
    auto_86_from_stock BOOLEAN NOT NULL DEFAULT FALSE,
    stock_countdown_qty INT NULL,
    is_available BOOLEAN NOT NULL DEFAULT TRUE,
    governance_lock TEXT NOT NULL DEFAULT 'OUTLET_LOCAL',
    base_price_minor BIGINT NOT NULL,
    is_tax_inclusive BOOLEAN NOT NULL DEFAULT FALSE
);

CREATE TABLE IF NOT EXISTS public.modifier_groups (
    modifier_group_id UUID PRIMARY KEY,
    item_id UUID NOT NULL REFERENCES public.menu_items(item_id) ON DELETE CASCADE,
    name TEXT NOT NULL,
    min_selections INT NOT NULL DEFAULT 0,
    max_selections INT NOT NULL DEFAULT 1
);

CREATE TABLE IF NOT EXISTS public.modifier_options (
    modifier_option_id UUID PRIMARY KEY,
    modifier_group_id UUID NOT NULL REFERENCES public.modifier_groups(modifier_group_id) ON DELETE CASCADE,
    name TEXT NOT NULL,
    price_delta_minor BIGINT NOT NULL DEFAULT 0
);

CREATE TABLE IF NOT EXISTS public.dining_tables (
    table_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    table_code TEXT NOT NULL,
    floor_zone TEXT NOT NULL,
    seat_capacity INT NOT NULL,
    status TEXT NOT NULL DEFAULT 'VACANT',
    UNIQUE (outlet_id, table_code)
);

CREATE TABLE IF NOT EXISTS public.register_shifts (
    shift_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    terminal_id UUID NOT NULL,
    opened_by_user_id UUID NOT NULL,
    opening_float_minor BIGINT NOT NULL,
    counted_cash_minor BIGINT NULL,
    expected_cash_minor BIGINT NULL,
    variance_minor BIGINT NULL,
    blind_close BOOLEAN NOT NULL DEFAULT TRUE,
    status TEXT NOT NULL DEFAULT 'OPEN',
    opened_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    closed_at_utc TIMESTAMPTZ NULL
);

CREATE TABLE IF NOT EXISTS public.pos_orders (
    order_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    order_number TEXT NOT NULL,
    table_id UUID NULL REFERENCES public.dining_tables(table_id),
    channel TEXT NOT NULL,
    status TEXT NOT NULL DEFAULT 'OPEN',
    subtotal_minor BIGINT NOT NULL DEFAULT 0,
    tax_total_minor BIGINT NOT NULL DEFAULT 0,
    grand_total_minor BIGINT NOT NULL DEFAULT 0,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.pos_order_lines (
    order_line_id UUID PRIMARY KEY,
    order_id UUID NOT NULL REFERENCES public.pos_orders(order_id) ON DELETE CASCADE,
    item_id UUID NOT NULL REFERENCES public.menu_items(item_id),
    item_name_snapshot TEXT NOT NULL,
    quantity INT NOT NULL,
    unit_price_minor BIGINT NOT NULL,
    tax_rate_bps INT NOT NULL,
    hsn_sac_code TEXT NOT NULL,
    modifier_snapshot_json JSONB NOT NULL,
    kitchen_station_id TEXT NOT NULL,
    kot_fired BOOLEAN NOT NULL DEFAULT FALSE
);

CREATE TABLE IF NOT EXISTS public.kitchen_tickets (
    kot_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    order_id UUID NOT NULL REFERENCES public.pos_orders(order_id),
    station_id TEXT NOT NULL,
    kot_number INT NOT NULL,
    lines_snapshot_json JSONB NOT NULL,
    status TEXT NOT NULL DEFAULT 'FIRED',
    fired_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- PCI-DSS v4.0 compliant tenders table (ZERO raw PAN, CVV, PIN block, or magnetic track columns)
CREATE TABLE IF NOT EXISTS public.payments (
    payment_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    invoice_id UUID NOT NULL REFERENCES public.invoices(invoice_id),
    shift_id UUID NOT NULL REFERENCES public.register_shifts(shift_id),
    tender_mode TEXT NOT NULL,
    amount_minor BIGINT NOT NULL,
    gateway_reference TEXT NOT NULL,
    masked_last4 TEXT NULL,
    recorded_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.idempotency_ledger (
    idempotency_key UUID PRIMARY KEY,
    operation_type TEXT NOT NULL,
    resource_id UUID NOT NULL,
    response_json JSONB NOT NULL,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);
