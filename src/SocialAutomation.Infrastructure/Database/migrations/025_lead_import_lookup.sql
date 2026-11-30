CREATE INDEX IF NOT EXISTS idx_leads_tenant_normalized_email
    ON leads (tenant_id, lower(btrim(email))) WHERE email IS NOT NULL;

CREATE INDEX IF NOT EXISTS idx_leads_tenant_normalized_phone
    ON leads (tenant_id, regexp_replace(phone, '[^0-9]', '', 'g')) WHERE phone IS NOT NULL;
