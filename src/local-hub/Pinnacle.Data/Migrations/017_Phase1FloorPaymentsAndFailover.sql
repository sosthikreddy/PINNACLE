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

-- Phase 1 Upgrade: Dynamic UPI/EDC Fallbacks, Petty Cash Vouchers, Daily Reset KOT Sequences,
-- Offline Multi-Terminal Block Leasing, Fast PIN/NFC Operators & Role Caps, Printer Mapping & Stock Counts.

-- 1. Outlet Shift, KOT Rollover & Role Cap Policies
CREATE TABLE IF NOT EXISTS public.outlet_shift_policies (
    outlet_id UUID PRIMARY KEY,
    petty_cash_manager_threshold_minor BIGINT NOT NULL DEFAULT 50000 CHECK (petty_cash_manager_threshold_minor >= 0),
    kot_reset_hour_local INT NOT NULL DEFAULT 4 CHECK (kot_reset_hour_local >= 0 AND kot_reset_hour_local <= 23),
    outlet_timezone TEXT NOT NULL DEFAULT 'Asia/Kolkata',
    updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- 2. Daily Resetting KOT Sequences & Ticket Metadata
CREATE TABLE IF NOT EXISTS public.kot_daily_sequences (
    outlet_id UUID NOT NULL,
    business_date DATE NOT NULL,
    last_sequence_no INT NOT NULL DEFAULT 0,
    updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (outlet_id, business_date)
);

ALTER TABLE public.kitchen_tickets
    ADD COLUMN IF NOT EXISTS business_date DATE NOT NULL DEFAULT CURRENT_DATE,
    ADD COLUMN IF NOT EXISTS kot_display_number TEXT NOT NULL DEFAULT '';

CREATE INDEX IF NOT EXISTS idx_kitchen_tickets_outlet_bdate_num
    ON public.kitchen_tickets (outlet_id, business_date, kot_number);

-- 3. Multi-Terminal Offline Invoice Block Reservations & Series-Scoped Hash Chain Uniqueness
ALTER TABLE public.invoices
    ADD COLUMN IF NOT EXISTS series_prefix TEXT NOT NULL DEFAULT 'INV',
    ADD COLUMN IF NOT EXISTS issuing_terminal_id UUID NULL,
    ADD COLUMN IF NOT EXISTS sync_origin TEXT NOT NULL DEFAULT 'LAN_HUB';

DO $$
BEGIN
    IF EXISTS (
        SELECT 1
        FROM pg_constraint
        WHERE conname = 'invoices_outlet_id_sequence_no_key'
          AND conrelid = 'public.invoices'::regclass
    ) THEN
        ALTER TABLE public.invoices DROP CONSTRAINT invoices_outlet_id_sequence_no_key;
    END IF;
END $$;

CREATE UNIQUE INDEX IF NOT EXISTS ux_invoices_outlet_series_seq
    ON public.invoices (outlet_id, series_prefix, sequence_no);

CREATE TABLE IF NOT EXISTS public.terminal_invoice_blocks (
    block_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    terminal_id UUID NOT NULL,
    terminal_code TEXT NOT NULL,
    series_prefix TEXT NOT NULL,
    range_start BIGINT NOT NULL CHECK (range_start >= 1),
    range_end BIGINT NOT NULL CHECK (range_end >= range_start),
    next_sequence_no BIGINT NOT NULL CHECK (next_sequence_no >= range_start),
    status TEXT NOT NULL DEFAULT 'ACTIVE',
    leased_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    expires_at_utc TIMESTAMPTZ NOT NULL
);

CREATE INDEX IF NOT EXISTS idx_terminal_invoice_blocks_lookup
    ON public.terminal_invoice_blocks (outlet_id, terminal_id, status);

-- 4. Dynamic UPI QR, EDC Settlement & Audited Offline UTR Fallback
DO $$
BEGIN
    IF to_regclass('public.payment_terminal_intents') IS NOT NULL THEN
        ALTER TABLE public.payment_terminal_intents
            ADD COLUMN IF NOT EXISTS shift_id UUID NULL REFERENCES public.register_shifts(shift_id),
            ADD COLUMN IF NOT EXISTS qr_expires_at_utc TIMESTAMPTZ NULL,
            ADD COLUMN IF NOT EXISTS qr_provider_order_id TEXT NULL,
            ADD COLUMN IF NOT EXISTS fallback_utr_reference TEXT NULL,
            ADD COLUMN IF NOT EXISTS fallback_recorded_by_user_id UUID NULL,
            ADD COLUMN IF NOT EXISTS fallback_reason TEXT NULL;

        CREATE UNIQUE INDEX IF NOT EXISTS ux_intents_outlet_utr
            ON public.payment_terminal_intents (outlet_id, fallback_utr_reference)
            WHERE fallback_utr_reference IS NOT NULL;
    END IF;
END $$;

ALTER TABLE public.payments
    ADD COLUMN IF NOT EXISTS terminal_txn_id UUID NULL,
    ADD COLUMN IF NOT EXISTS is_offline_utr_fallback BOOLEAN NOT NULL DEFAULT FALSE,
    ADD COLUMN IF NOT EXISTS verified_by_webhook BOOLEAN NOT NULL DEFAULT FALSE;

CREATE UNIQUE INDEX IF NOT EXISTS ux_payments_terminal_txn
    ON public.payments (outlet_id, terminal_txn_id)
    WHERE terminal_txn_id IS NOT NULL;

-- 5. Petty Cash & Drawer Payout Vouchers + Shift Snapshot Columns
CREATE TABLE IF NOT EXISTS public.petty_cash_sequences (
    outlet_id UUID PRIMARY KEY,
    series_prefix TEXT NOT NULL DEFAULT 'PCV',
    last_sequence_no BIGINT NOT NULL DEFAULT 0
);

CREATE TABLE IF NOT EXISTS public.petty_cash_vouchers (
    voucher_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    shift_id UUID NOT NULL REFERENCES public.register_shifts(shift_id),
    voucher_number TEXT NOT NULL,
    expense_category TEXT NOT NULL,
    amount_minor BIGINT NOT NULL CHECK (amount_minor > 0),
    reason TEXT NOT NULL,
    receipt_media_id UUID NULL,
    created_by_user_id UUID NOT NULL,
    created_by_device_id UUID NOT NULL,
    approval_status TEXT NOT NULL DEFAULT 'AUTO_APPROVED',
    approved_by_user_id UUID NULL,
    override_approval_id TEXT NULL,
    idempotency_key UUID NOT NULL UNIQUE,
    occurred_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (outlet_id, voucher_number)
);

CREATE OR REPLACE FUNCTION public.fn_block_petty_cash_voucher_mutation()
RETURNS TRIGGER
LANGUAGE plpgsql
AS $$
BEGIN
    RAISE EXCEPTION 'PETTY_CASH_IMMUTABLE: Petty cash vouchers cannot be edited or deleted after issuance.'
        USING ERRCODE = '42501';
END;
$$;

DROP TRIGGER IF EXISTS trg_petty_cash_vouchers_immutable ON public.petty_cash_vouchers;
CREATE TRIGGER trg_petty_cash_vouchers_immutable
    BEFORE UPDATE OR DELETE ON public.petty_cash_vouchers
    FOR EACH ROW
    EXECUTE FUNCTION public.fn_block_petty_cash_voucher_mutation();

ALTER TABLE public.register_shifts
    ADD COLUMN IF NOT EXISTS cash_sales_minor BIGINT NOT NULL DEFAULT 0,
    ADD COLUMN IF NOT EXISTS khata_cash_collected_minor BIGINT NOT NULL DEFAULT 0,
    ADD COLUMN IF NOT EXISTS cash_refunds_minor BIGINT NOT NULL DEFAULT 0,
    ADD COLUMN IF NOT EXISTS petty_cash_payouts_minor BIGINT NOT NULL DEFAULT 0;

-- 6. Fast Staff Switching (4-Digit PIN & NFC Badge) + Granular Role Caps
CREATE TABLE IF NOT EXISTS public.staff_operators (
    user_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    full_name TEXT NOT NULL,
    staff_role TEXT NOT NULL,
    pin_hash TEXT NOT NULL,
    pin_salt TEXT NOT NULL,
    nfc_badge_uid_sha256 TEXT NULL,
    max_discount_bps INT NOT NULL DEFAULT 500 CHECK (max_discount_bps >= 0 AND max_discount_bps <= 10000),
    max_refund_minor BIGINT NOT NULL DEFAULT 0 CHECK (max_refund_minor >= -1),
    failed_pin_attempts INT NOT NULL DEFAULT 0,
    pin_locked_until_utc TIMESTAMPTZ NULL,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_staff_operators_outlet_nfc
    ON public.staff_operators (outlet_id, nfc_badge_uid_sha256)
    WHERE nfc_badge_uid_sha256 IS NOT NULL;

CREATE TABLE IF NOT EXISTS public.outlet_role_cap_defaults (
    outlet_id UUID NOT NULL,
    staff_role TEXT NOT NULL,
    max_discount_bps INT NOT NULL CHECK (max_discount_bps >= 0 AND max_discount_bps <= 10000),
    max_refund_minor BIGINT NOT NULL CHECK (max_refund_minor >= -1),
    can_void_pre_kot BOOLEAN NOT NULL DEFAULT TRUE,
    can_void_post_kot BOOLEAN NOT NULL DEFAULT FALSE,
    updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (outlet_id, staff_role)
);

-- 7. Printer Devices & Kitchen/Billing Station IP Mapping (Batch 1 Screen)
CREATE TABLE IF NOT EXISTS public.printer_devices (
    printer_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    friendly_name TEXT NOT NULL,
    connection_type TEXT NOT NULL DEFAULT 'LAN_TCP_9100',
    ip_address TEXT NOT NULL,
    port INT NOT NULL DEFAULT 9100 CHECK (port > 0 AND port <= 65535),
    paper_width_mm INT NOT NULL DEFAULT 80 CHECK (paper_width_mm IN (58, 80)),
    printer_profile TEXT NOT NULL DEFAULT 'EPSON_ESC_POS',
    is_enabled BOOLEAN NOT NULL DEFAULT TRUE,
    last_test_status TEXT NOT NULL DEFAULT 'UNTESTED',
    last_tested_at_utc TIMESTAMPTZ NULL,
    updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (outlet_id, friendly_name)
);

CREATE TABLE IF NOT EXISTS public.station_printer_routes (
    route_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    route_type TEXT NOT NULL, -- KDS_KOT_STATION | BILLING_COUNTER
    station_or_counter_key TEXT NOT NULL,
    primary_printer_id UUID NOT NULL REFERENCES public.printer_devices(printer_id),
    fallback_printer_id UUID NULL REFERENCES public.printer_devices(printer_id),
    copies INT NOT NULL DEFAULT 1 CHECK (copies >= 1 AND copies <= 5),
    auto_cut BOOLEAN NOT NULL DEFAULT TRUE,
    updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (outlet_id, route_type, station_or_counter_key)
);

-- 8. Physical Stock Count Entry Sheets (Batch 1 Screen feeding AvT Variance)
CREATE TABLE IF NOT EXISTS public.stock_count_sessions (
    count_session_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    counted_by_user_id UUID NOT NULL,
    counted_by_device_id UUID NOT NULL,
    status TEXT NOT NULL DEFAULT 'POSTED',
    notes TEXT NULL,
    idempotency_key UUID NOT NULL UNIQUE,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    posted_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.stock_count_lines (
    line_id UUID PRIMARY KEY,
    count_session_id UUID NOT NULL REFERENCES public.stock_count_sessions(count_session_id) ON DELETE CASCADE,
    outlet_id UUID NOT NULL,
    stock_item_id UUID NOT NULL,
    theoretical_qty NUMERIC(18, 4) NOT NULL,
    counted_qty NUMERIC(18, 4) NOT NULL CHECK (counted_qty >= 0),
    variance_qty NUMERIC(18, 4) NOT NULL,
    unit_cost_minor BIGINT NOT NULL DEFAULT 0,
    variance_cost_minor BIGINT NOT NULL DEFAULT 0,
    reason TEXT NULL
);
