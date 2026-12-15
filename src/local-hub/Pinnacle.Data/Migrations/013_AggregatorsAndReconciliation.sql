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

-- Step 5.1: Opt-In Aggregator Gateway (Zomato, Swiggy, ONDC, UberEats, DoorDash), SKU Quarantine, 86/Busy Sync & Payout Reconciliation

CREATE TABLE IF NOT EXISTS public.outlet_aggregator_settings (
    outlet_id UUID NOT NULL,
    aggregator_id TEXT NOT NULL,
    is_enabled BOOLEAN NOT NULL DEFAULT FALSE,
    busy_mode_until_utc TIMESTAMPTZ NULL,
    commission_rate_bps INT NOT NULL DEFAULT 2200 CHECK (commission_rate_bps >= 0 AND commission_rate_bps <= 10000),
    updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (outlet_id, aggregator_id)
);

CREATE TABLE IF NOT EXISTS public.aggregator_sku_mappings (
    outlet_id UUID NOT NULL,
    aggregator_id TEXT NOT NULL,
    external_sku_id TEXT NOT NULL,
    internal_menu_item_id UUID NOT NULL,
    PRIMARY KEY (outlet_id, aggregator_id, external_sku_id)
);

CREATE TABLE IF NOT EXISTS public.aggregator_webhook_replay_guard (
    aggregator_id TEXT NOT NULL,
    delivery_id TEXT NOT NULL,
    payload_sha256 TEXT NOT NULL,
    received_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (aggregator_id, delivery_id)
);

CREATE TABLE IF NOT EXISTS public.aggregator_orders (
    agg_order_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    aggregator_id TEXT NOT NULL,
    external_order_id TEXT NOT NULL,
    status TEXT NOT NULL,
    rider_pickup_otp TEXT NOT NULL,
    gross_total_minor BIGINT NOT NULL CHECK (gross_total_minor >= 0),
    expected_commission_minor BIGINT NOT NULL DEFAULT 0,
    expected_net_payout_minor BIGINT NOT NULL,
    raw_payload_json JSONB NOT NULL,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (outlet_id, aggregator_id, external_order_id)
);

CREATE TABLE IF NOT EXISTS public.aggregator_payout_reconciliations (
    recon_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    aggregator_id TEXT NOT NULL,
    external_order_id TEXT NOT NULL,
    expected_net_minor BIGINT NOT NULL,
    reported_payout_minor BIGINT NOT NULL,
    discrepancy_minor BIGINT NOT NULL,
    status TEXT NOT NULL,
    reconciled_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);
