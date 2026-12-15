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

ALTER TABLE control_admin.platform_admins
    ADD COLUMN IF NOT EXISTS totp_secret_base32 TEXT NOT NULL DEFAULT '';

CREATE TABLE IF NOT EXISTS control_admin.release_artifacts (
    release_id UUID PRIMARY KEY,
    channel TEXT NOT NULL,
    platform TEXT NOT NULL,
    version TEXT NOT NULL,
    sha256_hex TEXT NOT NULL,
    ed25519_signature TEXT NOT NULL,
    published_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (channel, platform, version)
);

REVOKE ALL ON TABLE control_admin.release_artifacts FROM PUBLIC;
DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'pinnacle_app_runtime') THEN
        REVOKE ALL ON TABLE control_admin.release_artifacts FROM pinnacle_app_runtime;
    END IF;
END
$$;
