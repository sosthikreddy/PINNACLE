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

-- SaaS Licensing Controls (POS Type, Feature Approvals, Kill-Switch Revocation) & Cloud Owner Multi-Outlet Sync (Strict RLS)

ALTER TABLE public.tenants
    ADD COLUMN IF NOT EXISTS license_status TEXT NOT NULL DEFAULT 'ACTIVE',
    ADD COLUMN IF NOT EXISTS revoked_at_utc TIMESTAMPTZ NULL,
    ADD COLUMN IF NOT EXISTS revocation_reason TEXT NULL;

ALTER TABLE public.outlets
    ADD COLUMN IF NOT EXISTS pos_profile TEXT NOT NULL DEFAULT 'FULL_DINE_IN_TABLE';

ALTER TABLE public.entitlement_bundles
    ADD COLUMN IF NOT EXISTS pos_profile TEXT NOT NULL DEFAULT 'FULL_DINE_IN_TABLE',
    ADD COLUMN IF NOT EXISTS offline_max_days INT NOT NULL DEFAULT 7,
    ADD COLUMN IF NOT EXISTS is_revoked BOOLEAN NOT NULL DEFAULT FALSE,
    ADD COLUMN IF NOT EXISTS revoked_at_utc TIMESTAMPTZ NULL,
    ADD COLUMN IF NOT EXISTS revocation_reason TEXT NULL;

CREATE TABLE IF NOT EXISTS public.tenant_owner_accounts (
    account_id UUID PRIMARY KEY,
    tenant_id UUID NOT NULL REFERENCES public.tenants(tenant_id) ON DELETE CASCADE,
    username TEXT NOT NULL UNIQUE,
    display_name TEXT NOT NULL,
    password_hash TEXT NOT NULL,
    password_salt TEXT NOT NULL,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.cloud_outlet_live_status (
    outlet_id UUID PRIMARY KEY REFERENCES public.outlets(outlet_id) ON DELETE CASCADE,
    tenant_id UUID NOT NULL REFERENCES public.tenants(tenant_id) ON DELETE CASCADE,
    outlet_name TEXT NOT NULL,
    pos_profile TEXT NOT NULL,
    app_version TEXT NOT NULL,
    license_state TEXT NOT NULL,
    menu_item_count INT NOT NULL DEFAULT 0,
    active_tables_count INT NOT NULL DEFAULT 0,
    pending_outbox_count INT NOT NULL DEFAULT 0,
    today_orders_count INT NOT NULL DEFAULT 0,
    today_gross_sales_minor BIGINT NOT NULL DEFAULT 0,
    today_tax_minor BIGINT NOT NULL DEFAULT 0,
    last_heartbeat_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    last_sync_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.cloud_synced_order_ledger (
    sync_record_id UUID PRIMARY KEY,
    tenant_id UUID NOT NULL REFERENCES public.tenants(tenant_id) ON DELETE CASCADE,
    outlet_id UUID NOT NULL REFERENCES public.outlets(outlet_id) ON DELETE CASCADE,
    local_order_ref TEXT NOT NULL,
    channel TEXT NOT NULL,
    order_total_minor BIGINT NOT NULL DEFAULT 0,
    tax_minor BIGINT NOT NULL DEFAULT 0,
    item_count INT NOT NULL DEFAULT 1,
    status TEXT NOT NULL DEFAULT 'SETTLED',
    occurred_at_utc TIMESTAMPTZ NOT NULL,
    synced_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (outlet_id, local_order_ref)
);

DO $$
DECLARE
    tbl TEXT;
BEGIN
    FOREACH tbl IN ARRAY ARRAY[
        'tenant_owner_accounts',
        'cloud_outlet_live_status',
        'cloud_synced_order_ledger'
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

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'pinnacle_app_runtime') THEN
        GRANT SELECT, INSERT, UPDATE, DELETE ON
            public.tenant_owner_accounts,
            public.cloud_outlet_live_status,
            public.cloud_synced_order_ledger
        TO pinnacle_app_runtime;
    END IF;
END
$$;
