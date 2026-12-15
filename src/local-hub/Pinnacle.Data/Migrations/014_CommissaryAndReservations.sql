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

-- Step 5.2: Commissary / Central Kitchen Pipeline, Franchise Locks & Reservations with VIP/Allergy KOT Flags

CREATE TABLE IF NOT EXISTS public.commissary_indents (
    indent_id UUID PRIMARY KEY,
    requesting_outlet_id UUID NOT NULL,
    commissary_outlet_id UUID NOT NULL,
    item_name TEXT NOT NULL,
    requested_qty NUMERIC(12,3) NOT NULL CHECK (requested_qty > 0),
    status TEXT NOT NULL,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.commissary_production_batches (
    batch_id UUID PRIMARY KEY,
    indent_id UUID NOT NULL REFERENCES public.commissary_indents(indent_id),
    commissary_outlet_id UUID NOT NULL,
    produced_qty NUMERIC(12,3) NOT NULL CHECK (produced_qty > 0),
    unit_transfer_cost_minor BIGINT NOT NULL CHECK (unit_transfer_cost_minor >= 0),
    produced_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.commissary_dispatches (
    dispatch_id UUID PRIMARY KEY,
    indent_id UUID NOT NULL REFERENCES public.commissary_indents(indent_id),
    batch_id UUID NOT NULL REFERENCES public.commissary_production_batches(batch_id),
    dispatched_qty NUMERIC(12,3) NOT NULL CHECK (dispatched_qty > 0),
    dispatched_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.commissary_receipts (
    receipt_id UUID PRIMARY KEY,
    indent_id UUID NOT NULL REFERENCES public.commissary_indents(indent_id),
    dispatch_id UUID NOT NULL REFERENCES public.commissary_dispatches(dispatch_id),
    received_qty NUMERIC(12,3) NOT NULL CHECK (received_qty >= 0),
    variance_qty NUMERIC(12,3) NOT NULL,
    recon_status TEXT NOT NULL,
    received_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.franchise_menu_governance (
    item_id UUID PRIMARY KEY,
    tenant_id UUID NOT NULL,
    outlet_id UUID NOT NULL,
    item_name TEXT NOT NULL,
    governance_mode TEXT NOT NULL CHECK (governance_mode IN ('CORPORATE_LOCKED', 'PRICE_FLEXIBLE', 'OUTLET_LOCAL')),
    base_price_minor BIGINT NOT NULL CHECK (base_price_minor >= 0),
    updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.guest_reservations (
    reservation_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    guest_name_masked TEXT NOT NULL,
    party_size INT NOT NULL CHECK (party_size > 0),
    reserved_for_utc TIMESTAMPTZ NOT NULL,
    status TEXT NOT NULL,
    vip_tier TEXT NULL,
    dietary_allergy_flags TEXT NULL,
    kot_banner_alert TEXT NULL,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);
