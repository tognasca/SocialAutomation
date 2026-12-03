CREATE TABLE prospecting_integrations (
    tenant_id uuid PRIMARY KEY REFERENCES tenants(id) ON DELETE CASCADE,
    protected_key text NOT NULL
);

CREATE TABLE prospecting_campaigns (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    name text NOT NULL,
    state varchar(2) NOT NULL,
    city text NOT NULL,
    cnae varchar(7) NOT NULL,
    headquarters boolean NOT NULL,
    message_template varchar(600),
    daily_limit integer NOT NULL CHECK (daily_limit BETWEEN 1 AND 20),
    active boolean NOT NULL DEFAULT false,
    next_run_at timestamptz NOT NULL,
    last_run_at timestamptz,
    page integer NOT NULL DEFAULT 1,
    UNIQUE (tenant_id, id)
);
CREATE INDEX idx_prospecting_campaigns_due ON prospecting_campaigns (next_run_at) WHERE active;

CREATE TABLE prospecting_runs (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL,
    campaign_id uuid NOT NULL,
    started_at timestamptz NOT NULL DEFAULT now(),
    status text NOT NULL DEFAULT 'Processando',
    found integer NOT NULL DEFAULT 0,
    queued integer NOT NULL DEFAULT 0,
    error text,
    FOREIGN KEY (tenant_id, campaign_id) REFERENCES prospecting_campaigns(tenant_id, id) ON DELETE CASCADE
);
CREATE INDEX idx_prospecting_runs_campaign ON prospecting_runs (tenant_id, campaign_id, started_at DESC);

CREATE TABLE prospecting_review (
    tenant_id uuid NOT NULL,
    campaign_id uuid NOT NULL,
    cnpj varchar(14) NOT NULL,
    name text NOT NULL,
    city text NOT NULL,
    state varchar(2) NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    reviewed_at timestamptz,
    decision text,
    PRIMARY KEY (tenant_id, cnpj),
    FOREIGN KEY (tenant_id, campaign_id) REFERENCES prospecting_campaigns(tenant_id, id) ON DELETE CASCADE
);
