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

-- SaaS Client Portal Onboarding State Machine, Isolated Admin Approval Settings & Software Distribution Catalog

ALTER TABLE public.tenant_owner_accounts
    ADD COLUMN IF NOT EXISTS email TEXT NULL,
    ADD COLUMN IF NOT EXISTS phone TEXT NULL,
    ADD COLUMN IF NOT EXISTS full_name TEXT NULL,
    ADD COLUMN IF NOT EXISTS role TEXT NOT NULL DEFAULT 'RESTAURANT_OWNER';

CREATE UNIQUE INDEX IF NOT EXISTS tenant_owner_accounts_email_uq
    ON public.tenant_owner_accounts (LOWER(email))
    WHERE email IS NOT NULL;

CREATE TABLE IF NOT EXISTS control_admin.platform_settings (
    settings_id INT PRIMARY KEY DEFAULT 1 CHECK (settings_id = 1),
    approval_mode TEXT NOT NULL DEFAULT 'MANUAL' CHECK (approval_mode IN ('MANUAL', 'AUTO')),
    auto_approve_paid BOOLEAN NOT NULL DEFAULT TRUE,
    auto_approve_trial BOOLEAN NOT NULL DEFAULT TRUE,
    default_trial_days INT NOT NULL DEFAULT 14 CHECK (default_trial_days BETWEEN 1 AND 90),
    session_timeout_minutes INT NOT NULL DEFAULT 20 CHECK (session_timeout_minutes BETWEEN 5 AND 120),
    admin_ip_allowlist TEXT[] NOT NULL DEFAULT ARRAY[]::TEXT[],
    updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

INSERT INTO control_admin.platform_settings
    (settings_id, approval_mode, auto_approve_paid, auto_approve_trial, default_trial_days, session_timeout_minutes)
VALUES (1, 'MANUAL', TRUE, TRUE, 14, 20)
ON CONFLICT (settings_id) DO NOTHING;

REVOKE ALL ON TABLE control_admin.platform_settings FROM PUBLIC;

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'pinnacle_app_runtime') THEN
        REVOKE ALL ON TABLE control_admin.platform_settings FROM pinnacle_app_runtime;
    END IF;
END
$$;

CREATE TABLE IF NOT EXISTS public.license_requests (
    request_id UUID PRIMARY KEY,
    tenant_id UUID NOT NULL REFERENCES public.tenants(tenant_id) ON DELETE CASCADE,
    outlet_id UUID NOT NULL REFERENCES public.outlets(outlet_id) ON DELETE CASCADE,
    owner_account_id UUID NULL REFERENCES public.tenant_owner_accounts(account_id) ON DELETE SET NULL,
    pos_profile TEXT NOT NULL DEFAULT 'FULL_DINE_IN_TABLE',
    requested_modules TEXT[] NOT NULL DEFAULT ARRAY['pos_core','kds','menu_media','qr_ordering','ebill']::TEXT[],
    terminal_counts_json JSONB NOT NULL DEFAULT '{"Owner":1,"Manager":2,"Cashier":2,"Captain":4,"KitchenStaff":2,"Employee":15}'::jsonb,
    requirements_notes TEXT NULL,
    plan_type TEXT NOT NULL DEFAULT 'UNSELECTED' CHECK (plan_type IN ('UNSELECTED', 'FREE_TRIAL', 'PAID_PREMIUM')),
    billing_cycle TEXT NOT NULL DEFAULT 'MONTHLY',
    payment_gateway TEXT NULL,
    payment_reference TEXT NULL,
    payment_amount_minor BIGINT NOT NULL DEFAULT 0,
    payment_status TEXT NOT NULL DEFAULT 'UNPAID' CHECK (payment_status IN ('UNPAID', 'PAID', 'TRIAL_ACTIVE', 'REFUNDED')),
    refund_status TEXT NOT NULL DEFAULT 'NONE' CHECK (refund_status IN ('NONE', 'REFUND_TRIGGERED', 'REFUNDED')),
    status TEXT NOT NULL DEFAULT 'DRAFT' CHECK (status IN (
        'DRAFT',
        'PENDING_PAYMENT',
        'PENDING_APPROVAL',
        'REJECTED',
        'APPROVED_AWAITING_ACTIVATION',
        'ACTIVE',
        'SUSPENDED',
        'EXPIRED'
    )),
    license_key TEXT NULL UNIQUE,
    rejection_reason TEXT NULL,
    review_notes TEXT NULL,
    reviewed_by_admin_id UUID NULL,
    trial_days INT NOT NULL DEFAULT 14,
    approved_at_utc TIMESTAMPTZ NULL,
    activated_at_utc TIMESTAMPTZ NULL,
    expires_at_utc TIMESTAMPTZ NULL,
    bound_device_name TEXT NULL,
    bound_device_fingerprint TEXT NULL,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.software_releases_catalog (
    artifact_id TEXT PRIMARY KEY,
    platform TEXT NOT NULL,
    display_name TEXT NOT NULL,
    description TEXT NOT NULL,
    version TEXT NOT NULL,
    file_name TEXT NOT NULL,
    download_path TEXT NOT NULL,
    sha256_hex TEXT NULL,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

INSERT INTO public.software_releases_catalog
    (artifact_id, platform, display_name, description, version, file_name, download_path)
VALUES
    ('desktop-master-setup', 'windows-desktop', 'PINNACLE Local PC Master POS Installer (Windows)', 'Complete offline counter server, Master POS, Menu Studio, Guest QR host & Windows ViewModels.', '2026.2.0', 'PINNACLE-Restaurant-Client-Setup.zip', '/downloads/PINNACLE-Restaurant-Client-Setup.zip'),
    ('android-captain', 'android-apk', 'Captain Waiter Ordering App (Android APK)', 'Table ordering, KOT firing & split check Android app paired with your Local PC Master server.', '1.0.0', 'app-captain-release-signed.apk', '/apks/app-captain-release-signed.apk'),
    ('android-kds', 'android-apk', 'Kitchen Display System - KDS (Android APK)', 'Real-time kitchen ticket bumping, course timing & prep alerts.', '1.0.0', 'app-kds-release-signed.apk', '/apks/app-kds-release-signed.apk'),
    ('android-owner', 'android-apk', 'Owner Companion App (Android APK)', 'Remote outlet overview, menu management & owner PIN tools.', '1.0.1', 'app-owner-release-signed.apk', '/apks/app-owner-release-signed.apk'),
    ('android-manager', 'android-apk', 'Floor Manager App (Android APK)', 'Shift approvals, table override & floor control for outlet managers.', '1.0.0', 'app-manager-release-signed.apk', '/apks/app-manager-release-signed.apk'),
    ('android-attendance', 'android-apk', 'Staff Biometric Attendance Kiosk (Android APK)', 'Daily shift clock-in/clock-out app synced with your Master PC.', '1.0.0', 'app-attendance-release-signed.apk', '/apks/app-attendance-release-signed.apk')
ON CONFLICT (artifact_id) DO NOTHING;

DO $$
DECLARE
    tbl TEXT;
BEGIN
    FOREACH tbl IN ARRAY ARRAY['license_requests']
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
        GRANT SELECT, INSERT, UPDATE, DELETE ON public.license_requests TO pinnacle_app_runtime;
        GRANT SELECT ON public.software_releases_catalog TO pinnacle_app_runtime;
    END IF;
END
$$;
