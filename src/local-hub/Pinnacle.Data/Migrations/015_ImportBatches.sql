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

-- Step 5.3: Staged Legacy CSV/Excel Importer & Atomic import_batch_id Rollback Tables

CREATE TABLE IF NOT EXISTS public.import_batches (
    import_batch_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    domain TEXT NOT NULL,
    status TEXT NOT NULL, -- DRY_RUN_PASSED | DRY_RUN_FAILED | COMMITTED | ROLLED_BACK
    valid_rows INT NOT NULL DEFAULT 0,
    error_rows INT NOT NULL DEFAULT 0,
    initiated_by_owner_id UUID NOT NULL,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    committed_at_utc TIMESTAMPTZ NULL,
    rolled_back_at_utc TIMESTAMPTZ NULL
);

CREATE TABLE IF NOT EXISTS public.imported_menu_records (
    record_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    import_batch_id UUID NULL,
    sku TEXT NOT NULL,
    name TEXT NOT NULL,
    price_minor BIGINT NOT NULL CHECK (price_minor >= 0),
    dietary_tag TEXT NOT NULL,
    UNIQUE (outlet_id, sku)
);

CREATE TABLE IF NOT EXISTS public.imported_customer_records (
    record_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    import_batch_id UUID NULL,
    customer_code TEXT NOT NULL,
    display_name TEXT NOT NULL,
    loyalty_points BIGINT NOT NULL DEFAULT 0 CHECK (loyalty_points >= 0),
    UNIQUE (outlet_id, customer_code)
);

CREATE TABLE IF NOT EXISTS public.imported_stock_records (
    record_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    import_batch_id UUID NULL,
    ingredient_code TEXT NOT NULL,
    name TEXT NOT NULL,
    unit TEXT NOT NULL,
    qty_on_hand NUMERIC(12,3) NOT NULL CHECK (qty_on_hand >= 0),
    UNIQUE (outlet_id, ingredient_code)
);

CREATE TABLE IF NOT EXISTS public.imported_khata_opening_records (
    record_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    import_batch_id UUID NULL,
    customer_code TEXT NOT NULL,
    opening_balance_minor BIGINT NOT NULL CHECK (opening_balance_minor >= 0),
    UNIQUE (outlet_id, customer_code)
);

CREATE TABLE IF NOT EXISTS public.imported_employee_records (
    record_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    import_batch_id UUID NULL,
    emp_code TEXT NOT NULL,
    display_name TEXT NOT NULL,
    role_name TEXT NOT NULL,
    UNIQUE (outlet_id, emp_code)
);

CREATE TABLE IF NOT EXISTS public.imported_supplier_records (
    record_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    import_batch_id UUID NULL,
    supplier_code TEXT NOT NULL,
    name TEXT NOT NULL,
    tax_ref TEXT NOT NULL,
    UNIQUE (outlet_id, supplier_code)
);
