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

-- Step 2.1: Visual Floor Plan Editor, Courses, Scheduled Menus, Combos, Splits, Khata Debits & Audited Credit Notes

ALTER TABLE public.dining_tables
    ADD COLUMN IF NOT EXISTS canvas_x INT NOT NULL DEFAULT 0,
    ADD COLUMN IF NOT EXISTS canvas_y INT NOT NULL DEFAULT 0,
    ADD COLUMN IF NOT EXISTS width_px INT NOT NULL DEFAULT 120,
    ADD COLUMN IF NOT EXISTS height_px INT NOT NULL DEFAULT 120,
    ADD COLUMN IF NOT EXISTS shape TEXT NOT NULL DEFAULT 'RECT',
    ADD COLUMN IF NOT EXISTS occupied_since_utc TIMESTAMPTZ NULL,
    ADD COLUMN IF NOT EXISTS target_turn_minutes INT NOT NULL DEFAULT 60;

ALTER TABLE public.pos_orders
    ADD COLUMN IF NOT EXISTS vip_allergy_banner TEXT NULL,
    ADD COLUMN IF NOT EXISTS merged_into_order_id UUID NULL;

ALTER TABLE public.pos_order_lines
    ADD COLUMN IF NOT EXISTS course_number INT NOT NULL DEFAULT 1,
    ADD COLUMN IF NOT EXISTS course_hold_status TEXT NOT NULL DEFAULT 'ACTIVE',
    ADD COLUMN IF NOT EXISTS seat_number INT NOT NULL DEFAULT 1,
    ADD COLUMN IF NOT EXISTS fractional_pair_sku TEXT NULL;

ALTER TABLE public.credit_notes
    ADD COLUMN IF NOT EXISTS credit_note_type TEXT NOT NULL DEFAULT 'PARTIAL',
    ADD COLUMN IF NOT EXISTS replacement_invoice_id UUID NULL REFERENCES public.invoices(invoice_id),
    ADD COLUMN IF NOT EXISTS actor_user_id UUID NOT NULL DEFAULT '00000000-0000-0000-0000-000000000000',
    ADD COLUMN IF NOT EXISTS override_approval_token TEXT NULL;

CREATE TABLE IF NOT EXISTS public.menu_schedules (
    schedule_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    name TEXT NOT NULL,
    start_local_time TIME NOT NULL,
    end_local_time TIME NOT NULL,
    active_days_mask INT NOT NULL DEFAULT 127,
    priority_order INT NOT NULL DEFAULT 0,
    is_active BOOLEAN NOT NULL DEFAULT TRUE
);

CREATE TABLE IF NOT EXISTS public.combo_definitions (
    combo_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    name TEXT NOT NULL,
    sell_price_minor BIGINT NOT NULL CHECK (sell_price_minor >= 0),
    is_active BOOLEAN NOT NULL DEFAULT TRUE
);

CREATE TABLE IF NOT EXISTS public.combo_components (
    component_id UUID PRIMARY KEY,
    combo_id UUID NOT NULL REFERENCES public.combo_definitions(combo_id) ON DELETE CASCADE,
    item_id UUID NOT NULL REFERENCES public.menu_items(item_id),
    standalone_price_minor BIGINT NOT NULL CHECK (standalone_price_minor >= 0),
    tax_group_id TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS public.credit_note_sequences (
    outlet_id UUID PRIMARY KEY,
    series_prefix TEXT NOT NULL DEFAULT 'CN',
    last_sequence_no BIGINT NOT NULL DEFAULT 0
);

CREATE TABLE IF NOT EXISTS public.credit_note_refunds (
    refund_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    credit_note_id UUID NOT NULL REFERENCES public.credit_notes(credit_note_id),
    shift_id UUID NOT NULL REFERENCES public.register_shifts(shift_id),
    tender_mode TEXT NOT NULL,
    amount_minor BIGINT NOT NULL CHECK (amount_minor > 0),
    gateway_reference TEXT NOT NULL,
    recorded_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.khata_invoice_debits (
    debit_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    invoice_id UUID NOT NULL REFERENCES public.invoices(invoice_id),
    khata_account_id UUID NOT NULL,
    amount_minor BIGINT NOT NULL CHECK (amount_minor > 0),
    reversed_minor BIGINT NOT NULL DEFAULT 0 CHECK (reversed_minor >= 0),
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.pickup_display_queue (
    order_id UUID PRIMARY KEY REFERENCES public.pos_orders(order_id),
    outlet_id UUID NOT NULL,
    order_number TEXT NOT NULL,
    status TEXT NOT NULL DEFAULT 'PREPARING',
    hero_media_id UUID NULL,
    updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);
