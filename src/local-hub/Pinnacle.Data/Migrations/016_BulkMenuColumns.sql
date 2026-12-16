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

-- Bulk Menu Upload / Download / Edit / Remove enrichment columns for imported_menu_records
ALTER TABLE public.imported_menu_records
    ADD COLUMN IF NOT EXISTS category TEXT NOT NULL DEFAULT 'Mains',
    ADD COLUMN IF NOT EXISTS tax_rate_bps INT NOT NULL DEFAULT 500,
    ADD COLUMN IF NOT EXISTS hsn_sac_code TEXT NOT NULL DEFAULT '996331',
    ADD COLUMN IF NOT EXISTS allergens_csv TEXT NOT NULL DEFAULT '',
    ADD COLUMN IF NOT EXISTS kitchen_station TEXT NOT NULL DEFAULT 'Main Kitchen',
    ADD COLUMN IF NOT EXISTS is_available BOOLEAN NOT NULL DEFAULT TRUE,
    ADD COLUMN IF NOT EXISTS updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW();
