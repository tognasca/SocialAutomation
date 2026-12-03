CREATE TABLE company_prospects (
    tenant_id uuid NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    cnpj varchar(14) NOT NULL,
    name varchar(255) NOT NULL,
    state varchar(2) NOT NULL,
    city varchar(120) NOT NULL,
    district varchar(120),
    postal_code varchar(8),
    cnae varchar(7) NOT NULL,
    activity varchar(255) NOT NULL,
    status varchar(40) NOT NULL,
    headquarters boolean NOT NULL,
    phone varchar(15),
    email varchar(255),
    origin varchar(255) NOT NULL,
    updated_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, cnpj)
);

CREATE INDEX idx_company_prospects_location
    ON company_prospects (tenant_id, state, lower(city), cnae);

CREATE INDEX idx_lead_activities_company_cnpj
    ON lead_activities (tenant_id, (metadata->>'cnpj')) WHERE type = 'lead_imported';
