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

-- Step 3.2: Tip Pooling Ledger, Rider COD Settlements & Loss-Prevention Anomaly Registry

CREATE TABLE IF NOT EXISTS public.tip_pool_distributions (
    distribution_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    shift_id UUID NOT NULL REFERENCES public.register_shifts(shift_id),
    total_pool_minor BIGINT NOT NULL CHECK (total_pool_minor >= 0),
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.tip_pool_allocations (
    allocation_id UUID PRIMARY KEY,
    distribution_id UUID NOT NULL REFERENCES public.tip_pool_distributions(distribution_id) ON DELETE CASCADE,
    employee_user_id UUID NOT NULL,
    weight_units BIGINT NOT NULL CHECK (weight_units > 0),
    allocated_minor BIGINT NOT NULL CHECK (allocated_minor >= 0)
);

CREATE TABLE IF NOT EXISTS public.rider_cod_settlements (
    settlement_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    rider_user_id UUID NOT NULL,
    shift_id UUID NOT NULL REFERENCES public.register_shifts(shift_id),
    expected_cod_minor BIGINT NOT NULL CHECK (expected_cod_minor >= 0),
    collected_cod_minor BIGINT NOT NULL CHECK (collected_cod_minor >= 0),
    variance_minor BIGINT NOT NULL,
    settled_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.loss_prevention_anomalies (
    anomaly_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    anomaly_type TEXT NOT NULL,
    severity TEXT NOT NULL,
    actor_user_id UUID NULL,
    summary TEXT NOT NULL,
    detected_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);
