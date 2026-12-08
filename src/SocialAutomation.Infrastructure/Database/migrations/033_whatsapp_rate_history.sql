CREATE TABLE meta_whatsapp_rate_history (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    tenant_id uuid NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    category text NOT NULL,
    currency char(3) NOT NULL,
    unit_price numeric(14, 6) NOT NULL CHECK (unit_price >= 0),
    effective_from timestamptz NOT NULL DEFAULT clock_timestamp(),
    changed_by uuid
);

INSERT INTO meta_whatsapp_rate_history (tenant_id, category, currency, unit_price)
SELECT tenant_id, category, currency, unit_price FROM meta_whatsapp_rates;

CREATE INDEX meta_whatsapp_rate_history_lookup
    ON meta_whatsapp_rate_history (tenant_id, category, effective_from DESC, id DESC);
