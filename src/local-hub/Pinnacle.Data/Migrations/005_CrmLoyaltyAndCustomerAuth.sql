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

-- Step 2.3: Privacy-First CRM, Loyalty Ledger & Physically Isolated Customer Auth Store

CREATE TABLE IF NOT EXISTS public.customers (
    customer_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    phone_hash_sha256 TEXT NOT NULL,
    encrypted_phone_blob BYTEA NOT NULL,
    encrypted_email_blob BYTEA NULL,
    encrypted_full_name_blob BYTEA NOT NULL,
    masked_phone TEXT NOT NULL,
    masked_name TEXT NOT NULL,
    masked_email TEXT NULL,
    dob_month_day TEXT NULL,
    anniversary_month_day TEXT NULL,
    dietary_allergy_notes TEXT NULL,
    loyalty_tier_id TEXT NOT NULL DEFAULT 'BRONZE',
    points_balance BIGINT NOT NULL DEFAULT 0 CHECK (points_balance >= 0),
    wallet_balance_minor BIGINT NOT NULL DEFAULT 0 CHECK (wallet_balance_minor >= 0),
    visit_count INT NOT NULL DEFAULT 0,
    lifetime_spend_minor BIGINT NOT NULL DEFAULT 0,
    is_anonymized BOOLEAN NOT NULL DEFAULT FALSE,
    merged_into_customer_id UUID NULL,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (outlet_id, phone_hash_sha256)
);

CREATE TABLE IF NOT EXISTS public.customer_consents (
    consent_id UUID PRIMARY KEY,
    customer_id UUID NOT NULL REFERENCES public.customers(customer_id) ON DELETE CASCADE,
    consent_type TEXT NOT NULL,
    granted BOOLEAN NOT NULL,
    updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (customer_id, consent_type)
);

CREATE TABLE IF NOT EXISTS public.loyalty_ledger (
    entry_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    customer_id UUID NOT NULL REFERENCES public.customers(customer_id),
    order_id UUID NULL,
    invoice_id UUID NULL,
    entry_type TEXT NOT NULL,
    points_delta BIGINT NOT NULL,
    verification_proof TEXT NULL,
    idempotency_key UUID NOT NULL UNIQUE,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- Physically separate Customer Authentication tables (aud="pinnacle-customer", isolated from staff_accounts)
CREATE TABLE IF NOT EXISTS public.customer_identities (
    customer_identity_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    customer_id UUID NOT NULL UNIQUE REFERENCES public.customers(customer_id),
    phone_hash_sha256 TEXT NOT NULL,
    passkey_credential_id TEXT NULL,
    last_login_utc TIMESTAMPTZ NULL,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (outlet_id, phone_hash_sha256)
);

CREATE TABLE IF NOT EXISTS public.customer_otp_challenges (
    challenge_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    customer_id UUID NULL,
    phone_hash_sha256 TEXT NOT NULL,
    otp_salt_hex TEXT NOT NULL,
    otp_hash_sha256 TEXT NOT NULL,
    flow_type TEXT NOT NULL,
    attempts INT NOT NULL DEFAULT 0,
    expires_at_utc TIMESTAMPTZ NOT NULL,
    consumed BOOLEAN NOT NULL DEFAULT FALSE,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.customer_otp_rate_limits (
    bucket_key TEXT PRIMARY KEY,
    window_start_utc TIMESTAMPTZ NOT NULL,
    request_count INT NOT NULL
);
