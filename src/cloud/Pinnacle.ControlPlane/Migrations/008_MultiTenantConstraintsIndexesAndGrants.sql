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

-- Phase 4 (Section 8): Multi-Tenant Composite Foreign Keys, RLS Sweep, Indexes & Least-Privilege Grants

-- 1. Composite identity key on public.outlets so child tables cannot link Tenant A's tenant_id to Tenant B's outlet_id
DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'uq_outlets_tenant_outlet'
    ) THEN
        ALTER TABLE public.outlets
            ADD CONSTRAINT uq_outlets_tenant_outlet UNIQUE (tenant_id, outlet_id);
    END IF;
END
$$;

-- 2. Enforce composite (tenant_id, outlet_id) foreign keys on ALL outlet-scoped tables
DO $$
DECLARE
    tbl TEXT;
    cname TEXT;
BEGIN
    FOREACH tbl IN ARRAY ARRAY[
        'outlet_payment_configs',
        'outlet_aggregator_configs',
        'entitlement_bundles',
        'device_certificates_meta',
        'license_heartbeats',
        'support_ticket_headers',
        'cloud_outlet_live_status',
        'cloud_synced_order_ledger',
        'license_requests',
        'cloud_owner_pulse_metrics',
        'cloud_remote_approval_queue',
        'store_profile_config',
        'store_profile_audit_logs'
    ]
    LOOP
        cname := 'fk_' || tbl || '_tenant_outlet';
        IF NOT EXISTS (
            SELECT 1 FROM pg_constraint WHERE conname = cname
        ) THEN
            EXECUTE format(
                'ALTER TABLE public.%I ADD CONSTRAINT %I FOREIGN KEY (tenant_id, outlet_id) REFERENCES public.outlets(tenant_id, outlet_id) ON DELETE CASCADE;',
                tbl, cname
            );
        END IF;
    END LOOP;
END
$$;

-- 3. Prevent cross-tenant owner_account_id association on license_requests
CREATE OR REPLACE FUNCTION public.fn_enforce_license_request_owner_tenant()
RETURNS TRIGGER
LANGUAGE plpgsql
AS $$
BEGIN
    IF NEW.owner_account_id IS NOT NULL THEN
        IF NOT EXISTS (
            SELECT 1
            FROM public.tenant_owner_accounts a
            WHERE a.account_id = NEW.owner_account_id
              AND a.tenant_id = NEW.tenant_id
        ) THEN
            RAISE EXCEPTION 'CROSS_TENANT_OWNER_ACCOUNT: owner_account_id % does not belong to tenant_id %',
                NEW.owner_account_id, NEW.tenant_id
                USING ERRCODE = '23503';
        END IF;
    END IF;
    RETURN NEW;
END;
$$;

DROP TRIGGER IF EXISTS trg_license_requests_owner_tenant ON public.license_requests;
CREATE TRIGGER trg_license_requests_owner_tenant
    BEFORE INSERT OR UPDATE ON public.license_requests
    FOR EACH ROW
    EXECUTE FUNCTION public.fn_enforce_license_request_owner_tenant();

-- 4. Guarantees ENABLE + FORCE ROW LEVEL SECURITY + tenant_isolation_policy on EVERY tenant-scoped table
DO $$
DECLARE
    tbl TEXT;
BEGIN
    FOREACH tbl IN ARRAY ARRAY[
        'tenants',
        'outlets',
        'outlet_payment_configs',
        'outlet_aggregator_configs',
        'entitlement_bundles',
        'device_certificates_meta',
        'license_heartbeats',
        'support_ticket_headers',
        'tenant_owner_accounts',
        'cloud_outlet_live_status',
        'cloud_synced_order_ledger',
        'license_requests',
        'cloud_owner_pulse_metrics',
        'cloud_remote_approval_queue',
        'store_profile_config',
        'store_profile_audit_logs'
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
END
$$;

-- 5. Least-Privilege Runtime Role Grants & Explicit Control-Admin Revocation
REVOKE ALL ON SCHEMA control_admin FROM PUBLIC;
REVOKE ALL ON ALL TABLES IN SCHEMA control_admin FROM PUBLIC;

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'pinnacle_app_runtime') THEN
        REVOKE ALL ON SCHEMA control_admin FROM pinnacle_app_runtime;
        REVOKE ALL ON ALL TABLES IN SCHEMA control_admin FROM pinnacle_app_runtime;

        GRANT USAGE ON SCHEMA public TO pinnacle_app_runtime;
        GRANT SELECT ON
            public.jurisdiction_packs,
            public.payment_provider_catalog,
            public.aggregator_catalog,
            public.software_releases_catalog
        TO pinnacle_app_runtime;

        GRANT SELECT, INSERT, UPDATE, DELETE ON
            public.tenants,
            public.outlets,
            public.outlet_payment_configs,
            public.outlet_aggregator_configs,
            public.entitlement_bundles,
            public.device_certificates_meta,
            public.license_heartbeats,
            public.support_ticket_headers,
            public.tenant_owner_accounts,
            public.cloud_outlet_live_status,
            public.cloud_synced_order_ledger,
            public.license_requests,
            public.cloud_owner_pulse_metrics,
            public.cloud_remote_approval_queue
        TO pinnacle_app_runtime;

        GRANT SELECT, INSERT, UPDATE ON public.store_profile_config TO pinnacle_app_runtime;
        GRANT SELECT, INSERT ON public.store_profile_audit_logs TO pinnacle_app_runtime;
    END IF;
END
$$;

-- 6. Real-query composite indexes for multi-tenant ControlPlane access patterns
CREATE INDEX IF NOT EXISTS idx_outlets_tenant_created
    ON public.outlets (tenant_id, created_at_utc);

CREATE INDEX IF NOT EXISTS idx_license_requests_tenant_created
    ON public.license_requests (tenant_id, created_at_utc DESC);

CREATE INDEX IF NOT EXISTS idx_entitlement_bundles_tenant_outlet_issued
    ON public.entitlement_bundles (tenant_id, outlet_id, issued_at_utc DESC);

CREATE INDEX IF NOT EXISTS idx_license_heartbeats_tenant_received
    ON public.license_heartbeats (tenant_id, received_at_utc DESC);

CREATE INDEX IF NOT EXISTS idx_license_heartbeats_outlet_received
    ON public.license_heartbeats (outlet_id, received_at_utc DESC);

CREATE INDEX IF NOT EXISTS idx_cloud_synced_order_ledger_tenant_occ
    ON public.cloud_synced_order_ledger (tenant_id, occurred_at_utc DESC);

CREATE INDEX IF NOT EXISTS idx_cloud_remote_approval_queue_tenant_created
    ON public.cloud_remote_approval_queue (tenant_id, created_at_utc DESC);

CREATE INDEX IF NOT EXISTS idx_device_certificates_meta_tenant_outlet
    ON public.device_certificates_meta (tenant_id, outlet_id);
