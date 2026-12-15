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

-- Step 2.5: Repeat-Customer Promotions, Phone-Farming Detection, E-Bills & Zero-Gating Google Feedback

CREATE TABLE IF NOT EXISTS public.promotion_rules (
    promotion_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    name TEXT NOT NULL,
    trigger_type TEXT NOT NULL,
    coupon_code TEXT NULL,
    discount_bps INT NOT NULL DEFAULT 0 CHECK (discount_bps >= 0 AND discount_bps <= 10000),
    flat_discount_minor BIGINT NOT NULL DEFAULT 0 CHECK (flat_discount_minor >= 0),
    min_bill_subtotal_minor BIGINT NOT NULL DEFAULT 0,
    max_discount_cap_minor BIGINT NOT NULL,
    valid_channels TEXT[] NOT NULL DEFAULT ARRAY['DINE_IN','QSR','TAKEAWAY','DELIVERY']::TEXT[],
    excluded_category_ids UUID[] NOT NULL DEFAULT ARRAY[]::UUID[],
    stackable BOOLEAN NOT NULL DEFAULT FALSE,
    priority_order INT NOT NULL DEFAULT 10,
    is_active BOOLEAN NOT NULL DEFAULT TRUE
);

CREATE TABLE IF NOT EXISTS public.customer_promotion_redemptions (
    redemption_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    promotion_id UUID NOT NULL REFERENCES public.promotion_rules(promotion_id),
    customer_id UUID NOT NULL REFERENCES public.customers(customer_id),
    order_id UUID NOT NULL,
    calendar_year INT NOT NULL,
    discount_minor BIGINT NOT NULL,
    redeemed_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.customer_daily_bill_links (
    outlet_id UUID NOT NULL,
    customer_id UUID NOT NULL REFERENCES public.customers(customer_id),
    bill_date DATE NOT NULL,
    order_id UUID NOT NULL,
    linked_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (outlet_id, customer_id, bill_date, order_id)
);

CREATE TABLE IF NOT EXISTS public.ebill_tokens (
    token_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    invoice_id UUID NOT NULL REFERENCES public.invoices(invoice_id),
    signed_token TEXT NOT NULL UNIQUE,
    expires_at_utc TIMESTAMPTZ NOT NULL,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.outlet_feedback_config (
    outlet_id UUID PRIMARY KEY,
    google_place_id TEXT NOT NULL,
    low_rating_alert_threshold INT NOT NULL DEFAULT 3,
    enabled BOOLEAN NOT NULL DEFAULT TRUE,
    updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.customer_feedback (
    feedback_id UUID PRIMARY KEY,
    outlet_id UUID NOT NULL,
    order_id UUID NOT NULL UNIQUE,
    overall_rating INT NOT NULL CHECK (overall_rating >= 1 AND overall_rating <= 5),
    food_rating INT NOT NULL CHECK (food_rating >= 1 AND food_rating <= 5),
    service_rating INT NOT NULL CHECK (service_rating >= 1 AND service_rating <= 5),
    ambience_rating INT NOT NULL DEFAULT 5,
    value_rating INT NOT NULL DEFAULT 5,
    dish_tags_json JSONB NOT NULL DEFAULT '[]'::jsonb,
    private_comment TEXT NOT NULL DEFAULT '',
    captain_user_id UUID NULL,
    shift_id UUID NULL,
    google_link_clicked BOOLEAN NOT NULL DEFAULT FALSE,
    recovery_status TEXT NOT NULL DEFAULT 'NONE',
    recovery_notes TEXT NULL,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);
