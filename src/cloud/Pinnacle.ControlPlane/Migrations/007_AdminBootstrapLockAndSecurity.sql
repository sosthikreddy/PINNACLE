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

-- P0 Security Remediation (5.3): Atomic single-use first-admin bootstrap lock & DB-level safeguard.

ALTER TABLE control_admin.platform_admins
    ADD COLUMN IF NOT EXISTS is_bootstrap_admin BOOLEAN NOT NULL DEFAULT FALSE,
    ADD COLUMN IF NOT EXISTS created_by_bootstrap_hash TEXT NULL;

CREATE UNIQUE INDEX IF NOT EXISTS ux_platform_admins_single_bootstrap
    ON control_admin.platform_admins ((1))
    WHERE is_bootstrap_admin = TRUE;

CREATE TABLE IF NOT EXISTS control_admin.admin_bootstrap_state (
    lock_id SMALLINT PRIMARY KEY CHECK (lock_id = 1),
    initialized BOOLEAN NOT NULL DEFAULT FALSE,
    bootstrapped_admin_id UUID NULL,
    bootstrap_token_sha256 TEXT NULL,
    bootstrapped_at_utc TIMESTAMPTZ NULL
);

INSERT INTO control_admin.admin_bootstrap_state (lock_id, initialized)
VALUES (1, FALSE)
ON CONFLICT (lock_id) DO NOTHING;

UPDATE control_admin.admin_bootstrap_state
SET initialized = TRUE,
    bootstrapped_at_utc = COALESCE(bootstrapped_at_utc, NOW())
WHERE lock_id = 1
  AND EXISTS (SELECT 1 FROM control_admin.platform_admins WHERE is_bootstrap_admin = TRUE);
