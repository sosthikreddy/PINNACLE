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

-- Step 4.4: Zero-Trust Exceptional Support Grants (Zero Standing Access, Outbound-Only Relay, Instant Revoke)

CREATE TABLE IF NOT EXISTS public.support_grants (
    grant_id UUID PRIMARY KEY,
    tenant_id UUID NOT NULL,
    outlet_id UUID NOT NULL,
    issued_by_owner_user_id UUID NOT NULL,
    engineer_identity TEXT NOT NULL,
    granted_scope TEXT NOT NULL,
    duration_minutes INT NOT NULL CHECK (duration_minutes IN (15, 30, 60)),
    valid_from_utc TIMESTAMPTZ NOT NULL,
    valid_until_utc TIMESTAMPTZ NOT NULL,
    outbound_tunnel_token_hash TEXT NOT NULL,
    is_revoked BOOLEAN NOT NULL DEFAULT FALSE,
    revoked_at_utc TIMESTAMPTZ NULL,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);
