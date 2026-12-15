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

-- Step 3.3: Employee Shifts, Biller QR Delegations, StrongBox Device Binding & Anti-Proxy Attendance

CREATE TABLE IF NOT EXISTS public.shift_templates (
    template_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    name TEXT NOT NULL,
    start_local_time TIME NOT NULL,
    end_local_time TIME NOT NULL,
    crosses_midnight BOOLEAN NOT NULL DEFAULT FALSE,
    is_split_shift BOOLEAN NOT NULL DEFAULT FALSE,
    split_break_minutes INT NOT NULL DEFAULT 0 CHECK (split_break_minutes >= 0),
    grace_minutes INT NOT NULL DEFAULT 10 CHECK (grace_minutes >= 0),
    overtime_threshold_minutes INT NOT NULL DEFAULT 480 CHECK (overtime_threshold_minutes > 0),
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.employee_shift_rosters (
    roster_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    employee_user_id UUID NOT NULL,
    template_id UUID NOT NULL REFERENCES public.shift_templates(template_id),
    shift_date DATE NOT NULL,
    scheduled_start_utc TIMESTAMPTZ NOT NULL,
    scheduled_end_utc TIMESTAMPTZ NOT NULL,
    split_break_minutes INT NOT NULL DEFAULT 0 CHECK (split_break_minutes >= 0),
    CONSTRAINT chk_roster_window CHECK (scheduled_end_utc > scheduled_start_utc)
);

CREATE TABLE IF NOT EXISTS public.attendance_qr_delegations (
    grant_id UUID PRIMARY KEY,
    tenant_id UUID NOT NULL,
    outlet_id UUID NOT NULL,
    granted_to_user_id UUID NOT NULL,
    granted_to_terminal_id UUID NOT NULL,
    granted_by_user_id UUID NOT NULL,
    valid_from_utc TIMESTAMPTZ NOT NULL,
    valid_until_utc TIMESTAMPTZ NOT NULL,
    reason TEXT NOT NULL,
    biometric_auth_ref TEXT NOT NULL,
    is_revoked BOOLEAN NOT NULL DEFAULT FALSE,
    revoked_at_utc TIMESTAMPTZ NULL,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.employee_bound_devices (
    device_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    owner_employee_user_id UUID NOT NULL,
    public_key_spki_base64 TEXT NOT NULL,
    is_strongbox_backed BOOLEAN NOT NULL DEFAULT FALSE,
    is_revoked BOOLEAN NOT NULL DEFAULT FALSE,
    bound_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.attendance_punches (
    punch_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    employee_user_id UUID NOT NULL,
    device_id UUID NULL,
    roster_id UUID NULL REFERENCES public.employee_shift_rosters(roster_id),
    punch_method TEXT NOT NULL,
    punch_type TEXT NOT NULL,
    hub_timestamp_utc TIMESTAMPTZ NOT NULL,
    window_index BIGINT NULL,
    delegation_grant_id UUID NULL,
    late_minutes INT NOT NULL DEFAULT 0,
    early_out_minutes INT NOT NULL DEFAULT 0,
    override_reason TEXT NULL,
    idempotency_key UUID NOT NULL UNIQUE
);
