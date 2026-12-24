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

-- Phase 7: Direct One-Click Native Windows Desktop App Installer in Download Pack

INSERT INTO public.software_releases_catalog
    (artifact_id, platform, display_name, description, version, file_name, download_path, is_active, updated_at_utc)
VALUES
    (
        'desktop-native-installer',
        'windows-desktop',
        'PINNACLE Native Desktop App Installer (Windows 64-bit)',
        'One-click Windows setup wizard that installs PinnacleDesktop.exe, offline Outlet Hub (:5443), Local POS (:5080), Desktop shortcut, and uninstaller without ZIP extraction or .bat scripts.',
        '2026.2.1',
        'PINNACLE-Desktop-Setup.exe',
        '/downloads/PINNACLE-Desktop-Setup.exe',
        TRUE,
        NOW()
    )
ON CONFLICT (artifact_id) DO UPDATE SET
    display_name = EXCLUDED.display_name,
    description = EXCLUDED.description,
    version = EXCLUDED.version,
    file_name = EXCLUDED.file_name,
    download_path = EXCLUDED.download_path,
    is_active = TRUE,
    updated_at_utc = NOW();

UPDATE public.software_releases_catalog
SET
    display_name = 'PINNACLE Portable Restaurant Client Bundle (Windows ZIP)',
    description = 'Portable ZIP bundle containing PinnacleDesktop.exe, LocalQrHost (:5080), OutletService (:5443), and ViewModels for IT deployment or offline USB transfer.',
    version = '2026.2.1',
    updated_at_utc = NOW()
WHERE artifact_id = 'desktop-master-setup';
