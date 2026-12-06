CREATE TABLE meta_whatsapp_business_accounts (
    waba_id text PRIMARY KEY,
    tenant_id uuid NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    UNIQUE (tenant_id, waba_id)
);

CREATE TABLE meta_whatsapp_accounts (
    phone_id text PRIMARY KEY,
    tenant_id uuid NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    waba_id text NOT NULL,
    encrypted_token text NOT NULL,
    expires_at timestamptz,
    scopes text[] NOT NULL,
    subscribed boolean NOT NULL DEFAULT false,
    updated_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, phone_id),
    FOREIGN KEY (tenant_id, waba_id) REFERENCES meta_whatsapp_business_accounts(tenant_id, waba_id) ON DELETE CASCADE
);

CREATE INDEX meta_whatsapp_accounts_tenant_idx ON meta_whatsapp_accounts(tenant_id);

CREATE TABLE meta_whatsapp_signup_sessions (
    nonce uuid PRIMARY KEY,
    tenant_id uuid NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    user_id uuid NOT NULL,
    expires_at timestamptz NOT NULL
);

CREATE TABLE meta_whatsapp_templates (
    tenant_id uuid NOT NULL,
    phone_id text NOT NULL,
    template_id text NOT NULL,
    name text NOT NULL,
    language text NOT NULL,
    status text NOT NULL,
    category text NOT NULL,
    PRIMARY KEY (phone_id, template_id),
    FOREIGN KEY (tenant_id, phone_id)
        REFERENCES meta_whatsapp_accounts(tenant_id, phone_id) ON DELETE CASCADE
);

CREATE TABLE meta_whatsapp_events (
    tenant_id uuid NOT NULL,
    phone_id text NOT NULL,
    event_key text NOT NULL,
    kind text NOT NULL,
    pricing_category text,
    billable boolean,
    received_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (phone_id, event_key),
    FOREIGN KEY (tenant_id, phone_id)
        REFERENCES meta_whatsapp_accounts(tenant_id, phone_id) ON DELETE CASCADE
);
CREATE INDEX meta_whatsapp_events_tenant_idx ON meta_whatsapp_events(tenant_id, received_at);

ALTER TABLE instagram_webhook_events ADD COLUMN replay_count integer NOT NULL DEFAULT 0;

CREATE TABLE meta_whatsapp_rates (
    tenant_id uuid NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    category text NOT NULL,
    currency char(3) NOT NULL,
    unit_price numeric(14, 6) NOT NULL CHECK (unit_price >= 0),
    PRIMARY KEY (tenant_id, category)
);
