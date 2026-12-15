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

-- Step 4.3: Local Hub Opt-In Sync Consent Contracts & Signed Erasure Certificates

CREATE TABLE IF NOT EXISTS public.sync_consent_contracts (
    outlet_id UUID PRIMARY KEY,
    tenant_id UUID NOT NULL,
    data_boundary_mode INT NOT NULL DEFAULT 0, -- 0 = Mode A Strict Local-Only Default
    is_paused BOOLEAN NOT NULL DEFAULT FALSE,
    consent_version INT NOT NULL DEFAULT 1,
    signed_by_owner_user_id UUID NOT NULL,
    dek_key_id TEXT NULL,
    signed_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    dek_shredded_at_utc TIMESTAMPTZ NULL
);

CREATE TABLE IF NOT EXISTS public.sync_erasure_certificates (
    certificate_id UUID PRIMARY KEY,
    tenant_id UUID NOT NULL,
    outlet_id UUID NOT NULL,
    cloud_rows_deleted INT NOT NULL,
    dek_shredded BOOLEAN NOT NULL,
    signature_hex TEXT NOT NULL,
    issued_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);
