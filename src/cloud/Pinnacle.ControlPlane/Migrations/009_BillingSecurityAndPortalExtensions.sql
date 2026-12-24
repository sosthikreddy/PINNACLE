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

-- Phase 6: Verified Payment Orders, Webhook Idempotency, Immutable Admin Audit Logs & Portal Extensions

CREATE TABLE IF NOT EXISTS public.payment_orders (
    order_id UUID PRIMARY KEY,
    tenant_id UUID NOT NULL REFERENCES public.tenants(tenant_id) ON DELETE CASCADE,
    request_id UUID NOT NULL REFERENCES public.license_requests(request_id) ON DELETE CASCADE,
    invoice_number TEXT NOT NULL UNIQUE,
    plan_type TEXT NOT NULL,
    billing_cycle TEXT NOT NULL CHECK (billing_cycle IN ('MONTHLY', 'ANNUAL')),
    gateway TEXT NOT NULL,
    gateway_order_ref TEXT NOT NULL UNIQUE,
    amount_minor BIGINT NOT NULL CHECK (amount_minor > 0),
    currency_code TEXT NOT NULL,
    status TEXT NOT NULL DEFAULT 'CREATED' CHECK (status IN ('CREATED', 'PAID', 'FAILED')),
    webhook_verified_at_utc TIMESTAMPTZ NULL,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_payment_orders_tenant_created
    ON public.payment_orders (tenant_id, created_at_utc DESC);

CREATE TABLE IF NOT EXISTS control_admin.payment_webhook_events (
    event_pk UUID PRIMARY KEY,
    provider TEXT NOT NULL,
    event_id TEXT NOT NULL,
    gateway_order_ref TEXT NULL,
    event_type TEXT NOT NULL,
    signature_verified BOOLEAN NOT NULL,
    payload_sha256 TEXT NOT NULL,
    received_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (provider, event_id)
);

CREATE TABLE IF NOT EXISTS control_admin.admin_audit_logs (
    audit_id UUID PRIMARY KEY,
    admin_username TEXT NOT NULL,
    action TEXT NOT NULL,
    target_tenant_id UUID NULL,
    metadata_json JSONB NOT NULL DEFAULT '{}'::jsonb,
    source_ip TEXT NULL,
    occurred_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_admin_audit_logs_occurred
    ON control_admin.admin_audit_logs (occurred_at_utc DESC);

ALTER TABLE public.device_certificates_meta
    ADD COLUMN IF NOT EXISTS issued_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW();

ALTER TABLE public.outlets
    ADD COLUMN IF NOT EXISTS pos_profile TEXT NOT NULL DEFAULT 'FULL_DINE_IN_TABLE';

ALTER TABLE public.payment_orders ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.payment_orders FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS tenant_isolation_policy ON public.payment_orders;
CREATE POLICY tenant_isolation_policy ON public.payment_orders
    USING (tenant_id = NULLIF(current_setting('app.current_tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.current_tenant_id', true), '')::uuid);

REVOKE ALL ON TABLE control_admin.payment_webhook_events FROM PUBLIC;
REVOKE ALL ON TABLE control_admin.admin_audit_logs FROM PUBLIC;

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'pinnacle_app_runtime') THEN
        REVOKE ALL ON TABLE control_admin.payment_webhook_events FROM pinnacle_app_runtime;
        REVOKE ALL ON TABLE control_admin.admin_audit_logs FROM pinnacle_app_runtime;
        GRANT SELECT, INSERT, UPDATE ON public.payment_orders TO pinnacle_app_runtime;
    END IF;
END
$$;
