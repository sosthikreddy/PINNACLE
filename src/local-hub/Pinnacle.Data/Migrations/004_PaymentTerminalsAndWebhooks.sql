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

-- Step 2.2: Pluggable Payment Terminal Configs, Intents & Replay-Proof Webhook Ledger (Zero PAN/CVV Storage)

CREATE TABLE IF NOT EXISTS public.payment_provider_configs (
    outlet_id UUID NOT NULL,
    provider_id TEXT NOT NULL,
    merchant_vpa_or_mid TEXT NOT NULL,
    is_enabled BOOLEAN NOT NULL DEFAULT TRUE,
    requires_online_relay BOOLEAN NOT NULL DEFAULT FALSE,
    updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (outlet_id, provider_id)
);

CREATE TABLE IF NOT EXISTS public.payment_terminal_intents (
    terminal_txn_id UUID PRIMARY KEY,
    idempotency_key UUID NOT NULL UNIQUE,
    outlet_id UUID NOT NULL,
    invoice_id UUID NOT NULL REFERENCES public.invoices(invoice_id),
    provider_id TEXT NOT NULL,
    amount_minor BIGINT NOT NULL CHECK (amount_minor > 0),
    currency_code TEXT NOT NULL,
    status TEXT NOT NULL DEFAULT 'PENDING',
    qr_payload TEXT NULL,
    gateway_reference TEXT NULL,
    masked_last4 TEXT NULL CHECK (masked_last4 IS NULL OR masked_last4 ~ '^[0-9]{4}$'),
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.payment_webhook_events (
    provider_id TEXT NOT NULL,
    event_id TEXT NOT NULL,
    outlet_id UUID NOT NULL,
    timestamp_unix BIGINT NOT NULL,
    payload_sha256 TEXT NOT NULL,
    status TEXT NOT NULL,
    received_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (provider_id, event_id)
);
