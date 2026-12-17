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

-- Slice 6: Bar Open Tabs, Liquor ml-to-Bottle FEFO Stock & Dip Variance, Dual Tax Profiles,
--          Catering Events/Milestones & Cycle-Scoped Mess Subscriptions

ALTER TABLE public.menu_items
    ADD COLUMN IF NOT EXISTS tax_profile TEXT NOT NULL DEFAULT 'FOOD_GST';

ALTER TABLE public.prepaid_meal_packs
    ADD COLUMN IF NOT EXISTS valid_until_utc TIMESTAMPTZ NULL,
    ADD COLUMN IF NOT EXISTS phone_hash_sha256 TEXT NULL;

CREATE TABLE IF NOT EXISTS public.bar_open_tabs (
    tab_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    tab_label TEXT NOT NULL,
    guest_name TEXT NULL,
    dining_table_id UUID NULL REFERENCES public.dining_tables(table_id),
    order_id UUID NOT NULL REFERENCES public.pos_orders(order_id),
    shift_id UUID NOT NULL REFERENCES public.register_shifts(shift_id),
    status TEXT NOT NULL DEFAULT 'OPEN' CHECK (status IN ('OPEN', 'CLOSED')),
    opened_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    closed_at_utc TIMESTAMPTZ NULL
);

CREATE INDEX IF NOT EXISTS idx_bar_open_tabs_active
    ON public.bar_open_tabs (outlet_id, status, opened_at_utc);

CREATE TABLE IF NOT EXISTS public.bar_tab_line_settlements (
    order_line_id UUID PRIMARY KEY REFERENCES public.pos_order_lines(order_line_id) ON DELETE CASCADE,
    tab_id UUID NOT NULL REFERENCES public.bar_open_tabs(tab_id) ON DELETE CASCADE,
    invoice_id UUID NOT NULL REFERENCES public.invoices(invoice_id),
    settled_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.liquor_bottles (
    bottle_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    stock_item_id UUID NOT NULL REFERENCES public.stock_items(stock_item_id),
    bottle_serial_or_lot TEXT NOT NULL,
    bottle_capacity_ml INT NOT NULL DEFAULT 750 CHECK (bottle_capacity_ml > 0),
    remaining_ml INT NOT NULL CHECK (remaining_ml >= 0),
    bottle_state TEXT NOT NULL DEFAULT 'SEALED' CHECK (bottle_state IN ('SEALED', 'OPEN', 'EMPTY')),
    expires_at_utc TIMESTAMPTZ NULL,
    received_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    opened_at_utc TIMESTAMPTZ NULL,
    emptied_at_utc TIMESTAMPTZ NULL
);

CREATE INDEX IF NOT EXISTS idx_liquor_bottles_fefo
    ON public.liquor_bottles (outlet_id, stock_item_id, bottle_state, expires_at_utc, received_at_utc);

CREATE TABLE IF NOT EXISTS public.liquor_pour_movements (
    movement_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    bottle_id UUID NOT NULL REFERENCES public.liquor_bottles(bottle_id),
    order_id UUID NULL REFERENCES public.pos_orders(order_id),
    pour_type TEXT NOT NULL CHECK (pour_type IN ('PEG_SALE', 'COCKTAIL_RECIPE', 'SHIFT_DIP_ADJUSTMENT')),
    delta_ml INT NOT NULL,
    balance_after_ml INT NOT NULL CHECK (balance_after_ml >= 0),
    reason TEXT NULL,
    idempotency_key UUID NOT NULL,
    occurred_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (outlet_id, idempotency_key, bottle_id, movement_id)
);

CREATE TABLE IF NOT EXISTS public.menu_item_liquor_recipes (
    recipe_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    menu_item_id UUID NOT NULL REFERENCES public.menu_items(item_id) ON DELETE CASCADE,
    stock_item_id UUID NOT NULL REFERENCES public.stock_items(stock_item_id),
    pour_ml INT NOT NULL CHECK (pour_ml > 0),
    UNIQUE (outlet_id, menu_item_id, stock_item_id)
);

CREATE TABLE IF NOT EXISTS public.catering_receipt_sequences (
    outlet_id UUID PRIMARY KEY,
    series_prefix TEXT NOT NULL DEFAULT 'CAT',
    last_sequence_no BIGINT NOT NULL DEFAULT 0
);

CREATE TABLE IF NOT EXISTS public.catering_events (
    event_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    customer_id UUID NULL REFERENCES public.customers(customer_id),
    event_name TEXT NOT NULL,
    event_date_utc TIMESTAMPTZ NOT NULL,
    headcount INT NOT NULL CHECK (headcount > 0),
    quoted_total_minor BIGINT NOT NULL CHECK (quoted_total_minor >= 0),
    advance_collected_minor BIGINT NOT NULL DEFAULT 0 CHECK (advance_collected_minor >= 0),
    status TEXT NOT NULL DEFAULT 'CONFIRMED' CHECK (status IN ('QUOTED', 'CONFIRMED', 'COMPLETED', 'CANCELLED')),
    final_invoice_id UUID NULL REFERENCES public.invoices(invoice_id),
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.catering_event_items (
    line_id UUID PRIMARY KEY,
    event_id UUID NOT NULL REFERENCES public.catering_events(event_id) ON DELETE CASCADE,
    outlet_id UUID NOT NULL,
    menu_item_id UUID NOT NULL REFERENCES public.menu_items(item_id),
    per_guest_qty NUMERIC(10, 4) NOT NULL CHECK (per_guest_qty > 0)
);

CREATE TABLE IF NOT EXISTS public.catering_milestones (
    milestone_id UUID PRIMARY KEY,
    event_id UUID NOT NULL REFERENCES public.catering_events(event_id) ON DELETE CASCADE,
    outlet_id UUID NOT NULL,
    milestone_label TEXT NOT NULL,
    receipt_number TEXT NOT NULL UNIQUE,
    amount_minor BIGINT NOT NULL CHECK (amount_minor > 0),
    tender_mode TEXT NOT NULL DEFAULT 'CASH',
    shift_id UUID NOT NULL REFERENCES public.register_shifts(shift_id),
    idempotency_key UUID NOT NULL UNIQUE,
    paid_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);
