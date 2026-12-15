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

-- Physically separate Platform Admin schema (zero access for tenant app runtime role)
CREATE SCHEMA IF NOT EXISTS control_admin;

CREATE TABLE IF NOT EXISTS control_admin.platform_admins (
    admin_id UUID PRIMARY KEY,
    username TEXT NOT NULL UNIQUE,
    display_name TEXT NOT NULL,
    password_hash TEXT NOT NULL,
    password_salt TEXT NOT NULL,
    mfa_required BOOLEAN NOT NULL DEFAULT TRUE,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.schema_migrations (
    migration_id TEXT PRIMARY KEY,
    applied_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- Declarative Jurisdiction & Compliance Catalog (selected explicitly during signup)
CREATE TABLE IF NOT EXISTS public.jurisdiction_packs (
    pack_id TEXT PRIMARY KEY,
    version TEXT NOT NULL,
    country_code TEXT NOT NULL,
    display_name TEXT NOT NULL,
    currency_code TEXT NOT NULL,
    privacy_regime TEXT NOT NULL,
    food_safety_label TEXT NOT NULL,
    pack_definition_json JSONB NOT NULL,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- Extensible Payment Terminal & Gateway Catalog (regional & compliance mapped)
CREATE TABLE IF NOT EXISTS public.payment_provider_catalog (
    provider_id TEXT PRIMARY KEY,
    display_name TEXT NOT NULL,
    supported_jurisdictions TEXT[] NOT NULL,
    supported_modes TEXT[] NOT NULL,
    api_docs_url TEXT NOT NULL,
    driver_type TEXT NOT NULL,
    requires_online_relay BOOLEAN NOT NULL DEFAULT FALSE,
    compliance_notes TEXT NOT NULL,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- Extensible Food Delivery Aggregator Catalog
CREATE TABLE IF NOT EXISTS public.aggregator_catalog (
    aggregator_id TEXT PRIMARY KEY,
    display_name TEXT NOT NULL,
    supported_jurisdictions TEXT[] NOT NULL,
    api_docs_url TEXT NOT NULL,
    adapter_type TEXT NOT NULL,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- Tenant-Scoped Control Plane Tables (STRICT ENABLE + FORCE ROW LEVEL SECURITY)
-- NOTE: Zero restaurant operational tables (bills, menus, food media, attendance, Khata, customer PII) exist here.

CREATE TABLE IF NOT EXISTS public.tenants (
    tenant_id UUID PRIMARY KEY,
    legal_name TEXT NOT NULL,
    brand_name TEXT NOT NULL,
    country_code TEXT NOT NULL,
    state_or_region TEXT NOT NULL,
    jurisdiction_pack_id TEXT NOT NULL REFERENCES public.jurisdiction_packs(pack_id),
    compliance_accepted_at_utc TIMESTAMPTZ NOT NULL,
    data_boundary_mode TEXT NOT NULL DEFAULT 'MODE_A',
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.outlets (
    outlet_id UUID PRIMARY KEY,
    tenant_id UUID NOT NULL REFERENCES public.tenants(tenant_id) ON DELETE CASCADE,
    outlet_code TEXT NOT NULL,
    display_name TEXT NOT NULL,
    country_code TEXT NOT NULL,
    state_or_region TEXT NOT NULL,
    jurisdiction_pack_id TEXT NOT NULL REFERENCES public.jurisdiction_packs(pack_id),
    tax_registration_ref TEXT NULL,
    food_safety_license_ref TEXT NULL,
    status TEXT NOT NULL DEFAULT 'ACTIVE',
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (tenant_id, outlet_code)
);

CREATE TABLE IF NOT EXISTS public.outlet_payment_configs (
    config_id UUID PRIMARY KEY,
    tenant_id UUID NOT NULL REFERENCES public.tenants(tenant_id) ON DELETE CASCADE,
    outlet_id UUID NOT NULL REFERENCES public.outlets(outlet_id) ON DELETE CASCADE,
    provider_id TEXT NOT NULL REFERENCES public.payment_provider_catalog(provider_id),
    payment_mode TEXT NOT NULL,
    merchant_ref_masked TEXT NOT NULL,
    is_enabled BOOLEAN NOT NULL DEFAULT TRUE,
    updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (outlet_id, provider_id, payment_mode)
);

CREATE TABLE IF NOT EXISTS public.outlet_aggregator_configs (
    config_id UUID PRIMARY KEY,
    tenant_id UUID NOT NULL REFERENCES public.tenants(tenant_id) ON DELETE CASCADE,
    outlet_id UUID NOT NULL REFERENCES public.outlets(outlet_id) ON DELETE CASCADE,
    aggregator_id TEXT NOT NULL REFERENCES public.aggregator_catalog(aggregator_id),
    store_external_ref TEXT NOT NULL,
    is_enabled BOOLEAN NOT NULL DEFAULT FALSE,
    updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (outlet_id, aggregator_id)
);

CREATE TABLE IF NOT EXISTS public.entitlement_bundles (
    bundle_id UUID PRIMARY KEY,
    tenant_id UUID NOT NULL REFERENCES public.tenants(tenant_id) ON DELETE CASCADE,
    outlet_id UUID NOT NULL REFERENCES public.outlets(outlet_id) ON DELETE CASCADE,
    payload_json JSONB NOT NULL,
    ed25519_signature TEXT NOT NULL,
    issued_at_utc TIMESTAMPTZ NOT NULL,
    valid_until_utc TIMESTAMPTZ NOT NULL
);

CREATE TABLE IF NOT EXISTS public.device_certificates_meta (
    device_id UUID PRIMARY KEY,
    tenant_id UUID NOT NULL REFERENCES public.tenants(tenant_id) ON DELETE CASCADE,
    outlet_id UUID NOT NULL REFERENCES public.outlets(outlet_id) ON DELETE CASCADE,
    staff_role TEXT NOT NULL,
    cert_thumbprint_sha256 TEXT NOT NULL,
    is_revoked BOOLEAN NOT NULL DEFAULT FALSE,
    revoked_at_utc TIMESTAMPTZ NULL
);

CREATE TABLE IF NOT EXISTS public.license_heartbeats (
    heartbeat_id UUID PRIMARY KEY,
    tenant_id UUID NOT NULL REFERENCES public.tenants(tenant_id) ON DELETE CASCADE,
    outlet_id UUID NOT NULL REFERENCES public.outlets(outlet_id) ON DELETE CASCADE,
    app_version TEXT NOT NULL,
    data_boundary_mode TEXT NOT NULL,
    received_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.support_ticket_headers (
    ticket_id UUID PRIMARY KEY,
    tenant_id UUID NOT NULL REFERENCES public.tenants(tenant_id) ON DELETE CASCADE,
    outlet_id UUID NOT NULL REFERENCES public.outlets(outlet_id) ON DELETE CASCADE,
    subject TEXT NOT NULL,
    severity TEXT NOT NULL,
    status TEXT NOT NULL DEFAULT 'OPEN',
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- Enable & Force Row-Level Security on ALL tenant-scoped tables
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
        'support_ticket_headers'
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

-- Seed Jurisdiction Packs
INSERT INTO public.jurisdiction_packs (pack_id, version, country_code, display_name, currency_code, privacy_regime, food_safety_label, pack_definition_json)
VALUES
    ('IN-GST-DPDP', '2026.1.0', 'IN', 'India — GST, FSSAI & DPDP Act 2023', 'INR', 'DPDP_ACT_2023', 'FSSAI License No.', '{"regime":"GST","requiresHsnSac":true}'::jsonb),
    ('US-SALES-TAX', '2026.1.0', 'US', 'United States — Multi-Tier Sales Tax, FDA Food Code & CCPA/CPRA', 'USD', 'CCPA_CPRA', 'Health Permit / FDA Food Code', '{"regime":"MULTI_TIER_SALES_TAX","requiresHsnSac":false}'::jsonb),
    ('EU-GDPR-TSE', '2026.1.0', 'EU', 'European Union — VAT, GDPR, KassenSichV/TSE & NF525', 'EUR', 'EU_GDPR', 'EU FIC 1169/2011 Registration', '{"regime":"VAT","fiscalSignerHook":"TSE_NF525_READY"}'::jsonb),
    ('GCC-ZATCA', '2026.1.0', 'SA', 'GCC / Saudi Arabia — VAT & ZATCA Phase 2 TLV QR / UBL XML', 'SAR', 'PDPL', 'SFDA / Municipal Food License', '{"regime":"VAT","fiscalSignerHook":"ZATCA_TLV_UBL_READY"}'::jsonb)
ON CONFLICT (pack_id) DO NOTHING;

-- Seed Priority Payment Providers (extensible via Control Plane Admin API)
INSERT INTO public.payment_provider_catalog (provider_id, display_name, supported_jurisdictions, supported_modes, api_docs_url, driver_type, requires_online_relay, compliance_notes)
VALUES
    ('MANUAL_DYNAMIC_UPI', 'Manual Tender + Dynamic UPI QR', ARRAY['IN-GST-DPDP','US-SALES-TAX','EU-GDPR-TSE','GCC-ZATCA'], ARRAY['CASH','EXTERNAL_CARD_REF','DYNAMIC_UPI_QR','BANK_TRANSFER'], 'https://www.npci.org.in/what-we-do/upi/product-overview', 'Pinnacle.Hal.Payments.ManualDynamicUpiDriver', FALSE, 'Zero raw PAN/CVV; NPCI UPI deep-link compatible'),
    ('PINE_LABS', 'Pine Labs Plutus / Cloud POS', ARRAY['IN-GST-DPDP'], ARRAY['P2PE_EDC_CARD','DYNAMIC_UPI_EDC','EMI'], 'https://developer.pinelabs.com/', 'Pinnacle.Hal.Payments.PineLabsTerminalDriver', FALSE, 'External P2PE EDC; stores masked last-4 + gateway ref only'),
    ('RAZORPAY_POS', 'Razorpay POS (Ezetap)', ARRAY['IN-GST-DPDP'], ARRAY['P2PE_EDC_CARD','DYNAMIC_UPI_EDC','BHARAT_QR'], 'https://razorpay.com/docs/payments/pos/', 'Pinnacle.Hal.Payments.RazorpayPosTerminalDriver', FALSE, 'PCI-DSS P2PE terminal delegation'),
    ('PAYTM_POS', 'Paytm All-in-One POS / Dynamic QR', ARRAY['IN-GST-DPDP'], ARRAY['P2PE_EDC_CARD','DYNAMIC_UPI_EDC','PAYTM_WALLET'], 'https://business.paytm.com/docs/', 'Pinnacle.Hal.Payments.PaytmPosTerminalDriver', FALSE, 'Signed webhook + EDC reference only'),
    ('STRIPE_TERMINAL', 'Stripe Terminal (S700 / WisePOS E)', ARRAY['US-SALES-TAX','EU-GDPR-TSE','GCC-ZATCA'], ARRAY['P2PE_EDC_CARD','CONTACTLESS_NFC'], 'https://docs.stripe.com/terminal', 'Pinnacle.Hal.Payments.StripeTerminalDriver', FALSE, 'PCI-DSS v4.0 SAQ-B-IP / P2PE scoped')
ON CONFLICT (provider_id) DO NOTHING;

-- Seed Priority Aggregators
INSERT INTO public.aggregator_catalog (aggregator_id, display_name, supported_jurisdictions, api_docs_url, adapter_type)
VALUES
    ('ZOMATO', 'Zomato', ARRAY['IN-GST-DPDP','GCC-ZATCA'], 'https://developers.zomato.com/', 'Pinnacle.Integrations.Aggregators.ZomatoAdapter'),
    ('SWIGGY', 'Swiggy', ARRAY['IN-GST-DPDP'], 'https://partner.swiggy.com/', 'Pinnacle.Integrations.Aggregators.SwiggyAdapter'),
    ('ONDC', 'ONDC Beckn Retail/F&B', ARRAY['IN-GST-DPDP'], 'https://ondc.org/protocol-specifications/', 'Pinnacle.Integrations.Aggregators.OndcAdapter'),
    ('UBER_EATS', 'Uber Eats', ARRAY['US-SALES-TAX','EU-GDPR-TSE','GCC-ZATCA'], 'https://developer.uber.com/docs/eats/introduction', 'Pinnacle.Integrations.Aggregators.UberEatsAdapter'),
    ('DOORDASH', 'DoorDash Marketplace', ARRAY['US-SALES-TAX'], 'https://developer.doordash.com/', 'Pinnacle.Integrations.Aggregators.DoorDashAdapter')
ON CONFLICT (aggregator_id) DO NOTHING;

-- Strict Least-Privilege Grants for Non-BYPASSRLS Runtime Role
REVOKE ALL ON SCHEMA control_admin FROM PUBLIC;
REVOKE ALL ON ALL TABLES IN SCHEMA control_admin FROM PUBLIC;

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'pinnacle_app_runtime') THEN
        REVOKE ALL ON SCHEMA control_admin FROM pinnacle_app_runtime;
        REVOKE ALL ON ALL TABLES IN SCHEMA control_admin FROM pinnacle_app_runtime;

        GRANT USAGE ON SCHEMA public TO pinnacle_app_runtime;
        GRANT SELECT ON public.jurisdiction_packs, public.payment_provider_catalog, public.aggregator_catalog TO pinnacle_app_runtime;
        GRANT SELECT, INSERT, UPDATE, DELETE ON
            public.tenants,
            public.outlets,
            public.outlet_payment_configs,
            public.outlet_aggregator_configs,
            public.entitlement_bundles,
            public.device_certificates_meta,
            public.license_heartbeats,
            public.support_ticket_headers
        TO pinnacle_app_runtime;
    END IF;
END
$$;
