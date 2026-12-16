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

-- Phase 2 (#12) Cloud Owner Live Pulse Metrics & One-Tap Remote Approvals Queue (Strict Tenant RLS)

CREATE TABLE IF NOT EXISTS public.cloud_owner_pulse_metrics (
    outlet_id UUID PRIMARY KEY REFERENCES public.outlets(outlet_id) ON DELETE CASCADE,
    tenant_id UUID NOT NULL REFERENCES public.tenants(tenant_id) ON DELETE CASCADE,
    cash_variance_minor BIGINT NOT NULL DEFAULT 0,
    void_count_today INT NOT NULL DEFAULT 0,
    refund_count_today INT NOT NULL DEFAULT 0,
    unacknowledged_margin_alerts INT NOT NULL DEFAULT 0,
    overloaded_kitchen_stations INT NOT NULL DEFAULT 0,
    updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.cloud_remote_approval_queue (
    approval_id UUID PRIMARY KEY,
    tenant_id UUID NOT NULL REFERENCES public.tenants(tenant_id) ON DELETE CASCADE,
    outlet_id UUID NOT NULL REFERENCES public.outlets(outlet_id) ON DELETE CASCADE,
    request_type TEXT NOT NULL,
    permission_code TEXT NOT NULL,
    requested_by_name TEXT NOT NULL,
    requested_amount_minor BIGINT NOT NULL DEFAULT 0,
    requested_discount_bps INT NOT NULL DEFAULT 0,
    reason TEXT NOT NULL,
    status TEXT NOT NULL DEFAULT 'PENDING',
    signed_override_token TEXT NULL,
    expires_at_utc TIMESTAMPTZ NOT NULL,
    resolved_at_utc TIMESTAMPTZ NULL,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

DO $$
DECLARE
    tbl TEXT;
BEGIN
    FOREACH tbl IN ARRAY ARRAY[
        'cloud_owner_pulse_metrics',
        'cloud_remote_approval_queue'
    ]
    LOOP
        EXECUTE format('ALTER TABLE public.%I ENABLE ROW LEVEL SECURITY;', tbl);
        EXECUTE format('ALTER TABLE public.%I FORCE ROW LEVEL SECURITY;', tbl);
        EXECUTE format('DROP POLICY IF EXISTS tenant_isolation_policy ON public.%I;', tbl);
        EXECUTE format(
            'CREATE POLICY tenant_isolation_policy ON public.%I USING (tenant_id = NULLIF(current_setting(''app.current_tenant_id'', true), '''')::uuid) WITH CHECK (tenant_id = NULLIF(current_setting(''app.current_tenant_id'', true), '''')::uuid);',
            tbl
        );
    END LOOP;
END $$;
