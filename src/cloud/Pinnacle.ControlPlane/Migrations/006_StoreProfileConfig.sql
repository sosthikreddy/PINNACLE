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

-- Slice 1: Cloud Control Plane Additive Multi-Vertical Store Behavioral Configuration & Immutable Audit Log

CREATE TABLE IF NOT EXISTS public.store_profile_config (
    outlet_id UUID PRIMARY KEY REFERENCES public.outlets(outlet_id) ON DELETE CASCADE,
    tenant_id UUID NOT NULL REFERENCES public.tenants(tenant_id) ON DELETE CASCADE,
    business_profile TEXT NOT NULL DEFAULT 'FULL_DINING' CHECK (business_profile IN (
        'FULL_DINING', 'CAFE', 'BAKERY', 'QSR', 'TEA_SHOP', 'CLOUD_KITCHEN',
        'BAR_LOUNGE', 'FOOD_COURT', 'DESSERT_BAR', 'CATERING_MESS', 'MICRO_ANDROID'
    )),
    deployment_mode TEXT NOT NULL DEFAULT 'STORE_HUB_LAN' CHECK (deployment_mode IN ('STORE_HUB_LAN', 'STANDALONE_MOBILE')),
    billing_flow TEXT NOT NULL DEFAULT 'PAY_LATER' CHECK (billing_flow IN ('PAY_LATER', 'PAY_FIRST', 'HYBRID')),
    kot_trigger TEXT NOT NULL DEFAULT 'WAITER_CONFIRM' CHECK (kot_trigger IN ('WAITER_CONFIRM', 'AUTO_ON_PAID', 'AUTO_ON_ORDER', 'NONE')),
    ui_layout TEXT NOT NULL DEFAULT 'TABLE_FLOOR' CHECK (ui_layout IN ('TABLE_FLOOR', 'COUNTER_TOKEN', 'EXPRESS_ONE_TAP', 'DISPATCH_ONLY')),
    receipt_policy TEXT NOT NULL DEFAULT 'ALWAYS_PRINT' CHECK (receipt_policy IN ('ALWAYS_PRINT', 'ON_DEMAND', 'WHATSAPP_DIGITAL_ONLY')),
    token_display_enabled BOOLEAN NOT NULL DEFAULT FALSE,
    weighing_scale_enabled BOOLEAN NOT NULL DEFAULT FALSE,
    barcode_scan_enabled BOOLEAN NOT NULL DEFAULT FALSE,
    preorders_enabled BOOLEAN NOT NULL DEFAULT FALSE,
    multi_brand_enabled BOOLEAN NOT NULL DEFAULT FALSE,
    open_tabs_enabled BOOLEAN NOT NULL DEFAULT FALSE,
    liquor_ml_inventory_enabled BOOLEAN NOT NULL DEFAULT FALSE,
    vendor_split_enabled BOOLEAN NOT NULL DEFAULT FALSE,
    meal_subscriptions_enabled BOOLEAN NOT NULL DEFAULT FALSE,
    config_version INT NOT NULL DEFAULT 1 CHECK (config_version >= 1),
    updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.store_profile_audit_logs (
    audit_id UUID PRIMARY KEY,
    tenant_id UUID NOT NULL REFERENCES public.tenants(tenant_id) ON DELETE CASCADE,
    outlet_id UUID NOT NULL REFERENCES public.outlets(outlet_id) ON DELETE CASCADE,
    actor_user_id UUID NOT NULL,
    device_id UUID NOT NULL,
    trusted_store_timestamp TIMESTAMPTZ NOT NULL,
    action_type TEXT NOT NULL,
    before_json JSONB NOT NULL,
    after_json JSONB NOT NULL,
    reason TEXT NOT NULL,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_store_profile_audit_outlet
    ON public.store_profile_audit_logs (outlet_id, created_at_utc DESC);

CREATE OR REPLACE FUNCTION public.fn_block_store_profile_audit_mutation()
RETURNS TRIGGER
LANGUAGE plpgsql
AS $$
BEGIN
    RAISE EXCEPTION 'STORE_PROFILE_AUDIT_IMMUTABLE: Store profile audit logs are append-only.'
        USING ERRCODE = '42501';
END;
$$;

DROP TRIGGER IF EXISTS trg_store_profile_audit_immutable ON public.store_profile_audit_logs;
CREATE TRIGGER trg_store_profile_audit_immutable
    BEFORE UPDATE OR DELETE ON public.store_profile_audit_logs
    FOR EACH ROW
    EXECUTE FUNCTION public.fn_block_store_profile_audit_mutation();

-- Safe backfill: every existing outlet defaults cleanly to FULL_DINING + STORE_HUB_LAN v1
INSERT INTO public.store_profile_config (outlet_id, tenant_id)
SELECT outlet_id, tenant_id FROM public.outlets
ON CONFLICT (outlet_id) DO NOTHING;

DO $$
DECLARE
    tbl TEXT;
BEGIN
    FOREACH tbl IN ARRAY ARRAY[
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
END $$;

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'pinnacle_app_runtime') THEN
        GRANT SELECT, INSERT, UPDATE ON public.store_profile_config TO pinnacle_app_runtime;
        GRANT SELECT, INSERT ON public.store_profile_audit_logs TO pinnacle_app_runtime;
    END IF;
END $$;
