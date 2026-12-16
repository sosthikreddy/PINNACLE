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

-- Phase 2 & Phase 3 Unified Schema Upgrade:
-- Menu Pricing Depth (Combos, Time/Happy-Hour Schedules, Channels, Weight/Open Price),
-- Vendors, POs, GRN Receiving, Live Dish Costing & Margin Alerts,
-- Sub-Recipes/Prep Batches, Inter-Outlet Stock Transfers,
-- B2B GSTIN & Accounting Exports, Owner Mobile Pulse & Remote Approvals,
-- KDS Expo Pacing & Kitchen Load Throttling, QR Pay-at-Table, WhatsApp Automation,
-- Commission-Free Direct Ordering & Hyperlocal Logistics,
-- Waitlist Queue & Deposit Reservations, Gift Cards & Prepaid Meal Packs,
-- Staff Training Sandbox Mode & Manager Local Module Self-Toggles.

-- 1. Menu Pricing Depth (Phase 2 #6)
ALTER TABLE public.menu_items
    ADD COLUMN IF NOT EXISTS is_weight_based BOOLEAN NOT NULL DEFAULT FALSE,
    ADD COLUMN IF NOT EXISTS weight_unit TEXT NOT NULL DEFAULT 'KG',
    ADD COLUMN IF NOT EXISTS is_open_price BOOLEAN NOT NULL DEFAULT FALSE,
    ADD COLUMN IF NOT EXISTS target_margin_bps INT NOT NULL DEFAULT 6500 CHECK (target_margin_bps >= 0 AND target_margin_bps <= 10000),
    ADD COLUMN IF NOT EXISTS prep_time_seconds INT NOT NULL DEFAULT 480 CHECK (prep_time_seconds > 0),
    ADD COLUMN IF NOT EXISTS course_category TEXT NOT NULL DEFAULT 'MAIN';

ALTER TABLE public.menu_schedules
    ADD COLUMN IF NOT EXISTS promo_discount_bps INT NOT NULL DEFAULT 0 CHECK (promo_discount_bps >= 0 AND promo_discount_bps <= 9000),
    ADD COLUMN IF NOT EXISTS target_item_ids UUID[] NULL;

CREATE TABLE IF NOT EXISTS public.combo_groups (
    combo_group_id UUID PRIMARY KEY,
    combo_id UUID NOT NULL REFERENCES public.combo_definitions(combo_id) ON DELETE CASCADE,
    outlet_id UUID NOT NULL,
    group_name TEXT NOT NULL,
    min_select INT NOT NULL DEFAULT 1 CHECK (min_select >= 0),
    max_select INT NOT NULL DEFAULT 1 CHECK (max_select >= min_select)
);

CREATE TABLE IF NOT EXISTS public.combo_group_options (
    option_id UUID PRIMARY KEY,
    combo_group_id UUID NOT NULL REFERENCES public.combo_groups(combo_group_id) ON DELETE CASCADE,
    item_id UUID NOT NULL REFERENCES public.menu_items(item_id),
    extra_price_minor BIGINT NOT NULL DEFAULT 0 CHECK (extra_price_minor >= 0),
    UNIQUE (combo_group_id, item_id)
);

CREATE TABLE IF NOT EXISTS public.menu_channel_prices (
    outlet_id UUID NOT NULL,
    item_id UUID NOT NULL REFERENCES public.menu_items(item_id) ON DELETE CASCADE,
    channel_code TEXT NOT NULL, -- DINE_IN | TAKEAWAY | SWIGGY | ZOMATO | ONDC | UBER_EATS | DOORDASH | DIRECT_WEB
    price_minor BIGINT NOT NULL CHECK (price_minor >= 0),
    is_available BOOLEAN NOT NULL DEFAULT TRUE,
    updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (outlet_id, item_id, channel_code)
);

-- 2. Suppliers, POs, GRN Receiving, Live Costing & Margin Alerts (Phase 2 #7, #8)
CREATE TABLE IF NOT EXISTS public.vendors (
    vendor_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    name TEXT NOT NULL,
    tax_gstin TEXT NULL,
    phone_masked TEXT NULL,
    email TEXT NULL,
    payment_terms_days INT NOT NULL DEFAULT 15 CHECK (payment_terms_days >= 0),
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (outlet_id, name)
);

CREATE TABLE IF NOT EXISTS public.purchase_orders (
    po_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    vendor_id UUID NOT NULL REFERENCES public.vendors(vendor_id),
    po_number TEXT NOT NULL UNIQUE,
    status TEXT NOT NULL DEFAULT 'DRAFT', -- DRAFT | ISSUED | PARTIAL | RECEIVED | CANCELLED
    total_expected_minor BIGINT NOT NULL DEFAULT 0 CHECK (total_expected_minor >= 0),
    created_by_user_id UUID NOT NULL,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    issued_at_utc TIMESTAMPTZ NULL
);

CREATE TABLE IF NOT EXISTS public.purchase_order_lines (
    po_line_id UUID PRIMARY KEY,
    po_id UUID NOT NULL REFERENCES public.purchase_orders(po_id) ON DELETE CASCADE,
    stock_item_id UUID NOT NULL REFERENCES public.stock_items(stock_item_id),
    ordered_qty NUMERIC(18, 4) NOT NULL CHECK (ordered_qty > 0),
    received_qty NUMERIC(18, 4) NOT NULL DEFAULT 0 CHECK (received_qty >= 0),
    unit_cost_minor BIGINT NOT NULL CHECK (unit_cost_minor >= 0)
);

CREATE TABLE IF NOT EXISTS public.grn_receipts (
    grn_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    po_id UUID NULL REFERENCES public.purchase_orders(po_id),
    vendor_id UUID NOT NULL REFERENCES public.vendors(vendor_id),
    grn_number TEXT NOT NULL UNIQUE,
    vendor_invoice_no TEXT NOT NULL,
    received_by_user_id UUID NOT NULL,
    idempotency_key UUID NOT NULL UNIQUE,
    received_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.grn_lines (
    grn_line_id UUID PRIMARY KEY,
    grn_id UUID NOT NULL REFERENCES public.grn_receipts(grn_id) ON DELETE CASCADE,
    stock_item_id UUID NOT NULL REFERENCES public.stock_items(stock_item_id),
    ordered_qty NUMERIC(18, 4) NOT NULL DEFAULT 0,
    delivered_qty NUMERIC(18, 4) NOT NULL CHECK (delivered_qty >= 0),
    accepted_qty NUMERIC(18, 4) NOT NULL CHECK (accepted_qty >= 0),
    unit_cost_minor BIGINT NOT NULL CHECK (unit_cost_minor >= 0),
    batch_code TEXT NOT NULL,
    expiry_utc TIMESTAMPTZ NULL,
    variance_note TEXT NULL
);

CREATE TABLE IF NOT EXISTS public.dish_margin_alerts (
    alert_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    menu_item_id UUID NOT NULL REFERENCES public.menu_items(item_id),
    food_cost_minor BIGINT NOT NULL,
    sell_price_minor BIGINT NOT NULL,
    actual_margin_bps INT NOT NULL,
    target_margin_bps INT NOT NULL,
    trigger_source TEXT NOT NULL,
    acknowledged BOOLEAN NOT NULL DEFAULT FALSE,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- 3. Sub-Recipes / Prep Batches (Phase 2 #9)
ALTER TABLE public.stock_items
    ADD COLUMN IF NOT EXISTS is_semi_finished_prep BOOLEAN NOT NULL DEFAULT FALSE;

CREATE TABLE IF NOT EXISTS public.prep_recipes (
    prep_recipe_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    output_stock_item_id UUID NOT NULL REFERENCES public.stock_items(stock_item_id),
    name TEXT NOT NULL,
    yield_qty NUMERIC(18, 4) NOT NULL CHECK (yield_qty > 0),
    shelf_life_hours INT NOT NULL DEFAULT 48 CHECK (shelf_life_hours > 0),
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    UNIQUE (outlet_id, name)
);

CREATE TABLE IF NOT EXISTS public.prep_recipe_ingredients (
    ingredient_id UUID PRIMARY KEY,
    prep_recipe_id UUID NOT NULL REFERENCES public.prep_recipes(prep_recipe_id) ON DELETE CASCADE,
    raw_stock_item_id UUID NOT NULL REFERENCES public.stock_items(stock_item_id),
    qty_required NUMERIC(18, 4) NOT NULL CHECK (qty_required > 0)
);

CREATE TABLE IF NOT EXISTS public.prep_production_batches (
    production_batch_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    prep_recipe_id UUID NOT NULL REFERENCES public.prep_recipes(prep_recipe_id),
    output_batch_id UUID NOT NULL REFERENCES public.stock_batches(batch_id),
    produced_qty NUMERIC(18, 4) NOT NULL CHECK (produced_qty > 0),
    total_batch_cost_minor BIGINT NOT NULL DEFAULT 0,
    expiry_utc TIMESTAMPTZ NOT NULL,
    produced_by_user_id UUID NOT NULL,
    idempotency_key UUID NOT NULL UNIQUE,
    produced_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- 4. Inter-Outlet Stock Transfers (Phase 2 #10)
CREATE TABLE IF NOT EXISTS public.inter_outlet_transfers (
    transfer_id UUID PRIMARY KEY,
    from_outlet_id UUID NOT NULL,
    to_outlet_id UUID NOT NULL,
    transfer_number TEXT NOT NULL UNIQUE,
    status TEXT NOT NULL DEFAULT 'INDENTED', -- INDENTED | DISPATCHED_IN_TRANSIT | RECEIVED_EXACT | RECEIVED_DISCREPANCY
    requested_by_user_id UUID NOT NULL,
    dispatched_by_user_id UUID NULL,
    received_by_user_id UUID NULL,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    dispatched_at_utc TIMESTAMPTZ NULL,
    received_at_utc TIMESTAMPTZ NULL
);

CREATE TABLE IF NOT EXISTS public.inter_outlet_transfer_lines (
    line_id UUID PRIMARY KEY,
    transfer_id UUID NOT NULL REFERENCES public.inter_outlet_transfers(transfer_id) ON DELETE CASCADE,
    from_stock_item_id UUID NOT NULL,
    to_stock_item_id UUID NULL,
    sku TEXT NOT NULL,
    item_name TEXT NOT NULL,
    requested_qty NUMERIC(18, 4) NOT NULL CHECK (requested_qty > 0),
    dispatched_qty NUMERIC(18, 4) NOT NULL DEFAULT 0 CHECK (dispatched_qty >= 0),
    received_qty NUMERIC(18, 4) NOT NULL DEFAULT 0 CHECK (received_qty >= 0),
    unit_cost_minor BIGINT NOT NULL DEFAULT 0 CHECK (unit_cost_minor >= 0),
    discrepancy_qty NUMERIC(18, 4) NOT NULL DEFAULT 0,
    discrepancy_reason TEXT NULL
);

-- 5. B2B GSTIN & Remote Approval Requests (Phase 2 #11, #12)
ALTER TABLE public.invoices
    ADD COLUMN IF NOT EXISTS customer_b2b_gstin TEXT NULL,
    ADD COLUMN IF NOT EXISTS customer_b2b_legal_name TEXT NULL,
    ADD COLUMN IF NOT EXISTS customer_b2b_address TEXT NULL;

CREATE TABLE IF NOT EXISTS public.remote_approval_requests (
    approval_id UUID PRIMARY KEY,
    tenant_id UUID NOT NULL,
    outlet_id UUID NOT NULL,
    request_type TEXT NOT NULL, -- POST_KOT_VOID | HIGH_DISCOUNT | CREDIT_NOTE | PETTY_CASH_HIGH
    permission_code TEXT NOT NULL,
    requested_by_user_id UUID NOT NULL,
    requested_by_name TEXT NOT NULL,
    order_id UUID NULL,
    invoice_id UUID NULL,
    requested_amount_minor BIGINT NOT NULL DEFAULT 0,
    requested_discount_bps INT NOT NULL DEFAULT 0,
    reason TEXT NOT NULL,
    status TEXT NOT NULL DEFAULT 'PENDING', -- PENDING | APPROVED | REJECTED | EXPIRED
    approved_by_user_id UUID NULL,
    signed_override_token TEXT NULL,
    expires_at_utc TIMESTAMPTZ NOT NULL,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    resolved_at_utc TIMESTAMPTZ NULL
);

-- 6. KDS Expo Pacing & Kitchen Load Throttling (Phase 3 #13, #14)
CREATE TABLE IF NOT EXISTS public.kitchen_station_throttle_configs (
    outlet_id UUID NOT NULL,
    station_id TEXT NOT NULL,
    max_pending_kots INT NOT NULL DEFAULT 6 CHECK (max_pending_kots > 0),
    extra_prep_minutes INT NOT NULL DEFAULT 15 CHECK (extra_prep_minutes >= 0),
    auto_throttle_aggregators BOOLEAN NOT NULL DEFAULT TRUE,
    updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (outlet_id, station_id)
);

CREATE TABLE IF NOT EXISTS public.kitchen_expo_state (
    order_id UUID PRIMARY KEY REFERENCES public.pos_orders(order_id) ON DELETE CASCADE,
    outlet_id UUID NOT NULL,
    table_label TEXT NOT NULL,
    course_number INT NOT NULL DEFAULT 1,
    pacing_status TEXT NOT NULL DEFAULT 'HOLDING_FAST_ITEMS', -- HOLDING_FAST_ITEMS | RELEASED_TO_FIRE | READY_FOR_PICKUP | SERVED
    longest_item_prep_seconds INT NOT NULL DEFAULT 480,
    fast_items_release_after_utc TIMESTAMPTZ NULL,
    ready_for_waiter_ping_at_utc TIMESTAMPTZ NULL,
    updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- 7. WhatsApp Automation & Commission-Free Direct Ordering Logistics (Phase 3 #16, #17)
CREATE TABLE IF NOT EXISTS public.whatsapp_dispatch_logs (
    dispatch_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    customer_id UUID NOT NULL REFERENCES public.customers(customer_id),
    campaign_type TEXT NOT NULL, -- EBILL | KHATA_REMINDER | BIRTHDAY_VOUCHER | ANNIVERSARY_VOUCHER | WIN_BACK
    recipient_masked TEXT NOT NULL,
    consent_verified BOOLEAN NOT NULL,
    provider_message_id TEXT NULL,
    status TEXT NOT NULL,
    idempotency_key UUID NOT NULL UNIQUE,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.direct_web_orders (
    direct_order_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    pos_order_id UUID NOT NULL REFERENCES public.pos_orders(order_id),
    order_number TEXT NOT NULL UNIQUE,
    fulfillment_mode TEXT NOT NULL, -- TAKEAWAY | DELIVERY
    customer_phone_masked TEXT NOT NULL,
    delivery_address_masked TEXT NULL,
    rider_provider TEXT NOT NULL DEFAULT 'SELF', -- PORTER | SHADOWFAX | ONDC_LOGISTICS | SELF
    external_rider_task_id TEXT NULL,
    rider_status TEXT NOT NULL DEFAULT 'PENDING_ASSIGNMENT',
    grand_total_minor BIGINT NOT NULL CHECK (grand_total_minor >= 0),
    idempotency_key UUID NOT NULL UNIQUE,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- 8. Waitlist Queue & Deposit-Backed Reservations (Phase 3 #18)
ALTER TABLE public.guest_reservations
    ADD COLUMN IF NOT EXISTS quoted_wait_minutes INT NOT NULL DEFAULT 15,
    ADD COLUMN IF NOT EXISTS ready_pinged_at_utc TIMESTAMPTZ NULL,
    ADD COLUMN IF NOT EXISTS deposit_amount_minor BIGINT NOT NULL DEFAULT 0 CHECK (deposit_amount_minor >= 0),
    ADD COLUMN IF NOT EXISTS deposit_payment_ref TEXT NULL,
    ADD COLUMN IF NOT EXISTS applied_to_invoice_id UUID NULL;

-- 9. Gift Cards & Prepaid Meal Packs with Deferred Revenue Accounting (Phase 3 #19)
CREATE TABLE IF NOT EXISTS public.gift_cards (
    card_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    card_code TEXT NOT NULL UNIQUE,
    customer_id UUID NULL,
    initial_value_minor BIGINT NOT NULL CHECK (initial_value_minor > 0),
    remaining_balance_minor BIGINT NOT NULL CHECK (remaining_balance_minor >= 0),
    status TEXT NOT NULL DEFAULT 'ACTIVE', -- ACTIVE | DEPLETED | EXPIRED | VOIDED
    expires_at_utc TIMESTAMPTZ NULL,
    issued_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.prepaid_meal_packs (
    pack_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    pack_code TEXT NOT NULL UNIQUE,
    customer_id UUID NULL,
    pack_name TEXT NOT NULL,
    total_meals INT NOT NULL CHECK (total_meals > 0),
    remaining_meals INT NOT NULL CHECK (remaining_meals >= 0),
    purchase_price_minor BIGINT NOT NULL CHECK (purchase_price_minor > 0),
    status TEXT NOT NULL DEFAULT 'ACTIVE',
    issued_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.deferred_revenue_ledger (
    entry_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    instrument_type TEXT NOT NULL, -- GIFT_CARD | MEAL_PACK | RESERVATION_DEPOSIT
    instrument_id UUID NOT NULL,
    invoice_id UUID NULL,
    entry_type TEXT NOT NULL, -- DEFERRED_ISSUED | REALIZED_REDEEMED
    amount_minor BIGINT NOT NULL,
    idempotency_key UUID NOT NULL UNIQUE,
    occurred_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE OR REPLACE FUNCTION public.fn_block_deferred_ledger_mutation()
RETURNS TRIGGER
LANGUAGE plpgsql
AS $$
BEGIN
    RAISE EXCEPTION 'DEFERRED_LEDGER_IMMUTABLE: Deferred revenue entries are append-only.'
        USING ERRCODE = '42501';
END;
$$;

DROP TRIGGER IF EXISTS trg_deferred_revenue_immutable ON public.deferred_revenue_ledger;
CREATE TRIGGER trg_deferred_revenue_immutable
    BEFORE UPDATE OR DELETE ON public.deferred_revenue_ledger
    FOR EACH ROW
    EXECUTE FUNCTION public.fn_block_deferred_ledger_mutation();

-- 10. Staff Training Sandbox Mode & Manager Local Module Self-Toggles (Phase 3 #20, #21)
CREATE TABLE IF NOT EXISTS public.sandbox_training_orders (
    sandbox_order_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    operator_user_id UUID NOT NULL,
    table_label TEXT NOT NULL,
    kot_number INT NOT NULL,
    subtotal_minor BIGINT NOT NULL DEFAULT 0,
    tax_minor BIGINT NOT NULL DEFAULT 0,
    grand_total_minor BIGINT NOT NULL DEFAULT 0,
    lines_json JSONB NOT NULL,
    receipt_banner TEXT NOT NULL DEFAULT 'TRAINING - NOT A TAX INVOICE',
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.outlet_manager_module_overrides (
    outlet_id UUID NOT NULL,
    module_key TEXT NOT NULL,
    is_enabled_locally BOOLEAN NOT NULL DEFAULT TRUE,
    updated_by_user_id UUID NOT NULL,
    updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (outlet_id, module_key)
);
