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

-- P0 Security Remediation (5.2): Per-outlet provider webhook verification keys, strict claim bindings,
-- guest pay-at-table intent consumption lock, and append-only payment webhook audit history.

ALTER TABLE public.payment_provider_configs
    ADD COLUMN IF NOT EXISTS signature_scheme TEXT NOT NULL DEFAULT 'HMAC_SHA256',
    ADD COLUMN IF NOT EXISTS webhook_secret_enc BYTEA NULL,
    ADD COLUMN IF NOT EXISTS ed25519_public_key_b64 TEXT NULL,
    ADD COLUMN IF NOT EXISTS replay_window_seconds INT NOT NULL DEFAULT 300;

ALTER TABLE public.payment_terminal_intents
    ADD COLUMN IF NOT EXISTS tenant_id UUID NULL,
    ADD COLUMN IF NOT EXISTS settled_event_id TEXT NULL,
    ADD COLUMN IF NOT EXISTS settled_at_utc TIMESTAMPTZ NULL,
    ADD COLUMN IF NOT EXISTS consumed_by_invoice_id UUID NULL;

ALTER TABLE public.payment_webhook_events
    ADD COLUMN IF NOT EXISTS terminal_txn_id UUID NULL,
    ADD COLUMN IF NOT EXISTS invoice_id UUID NULL,
    ADD COLUMN IF NOT EXISTS amount_minor BIGINT NULL,
    ADD COLUMN IF NOT EXISTS currency_code TEXT NULL;

CREATE TABLE IF NOT EXISTS public.payment_webhook_history (
    audit_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    provider_id TEXT NOT NULL,
    event_id TEXT NULL,
    terminal_txn_id UUID NULL,
    invoice_id UUID NULL,
    verification_outcome TEXT NOT NULL,
    http_status INT NOT NULL,
    payload_sha256 TEXT NULL,
    detail TEXT NOT NULL,
    received_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS ix_payment_webhook_history_outlet
    ON public.payment_webhook_history (outlet_id, received_at_utc DESC);

CREATE INDEX IF NOT EXISTS ix_payment_webhook_history_txn
    ON public.payment_webhook_history (terminal_txn_id, received_at_utc DESC)
    WHERE terminal_txn_id IS NOT NULL;
