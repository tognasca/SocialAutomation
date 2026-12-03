ALTER TABLE prospecting_review
    ADD COLUMN contact_website varchar(500),
    ADD COLUMN contact_email varchar(255),
    ADD COLUMN contact_phone varchar(15),
    ADD COLUMN contact_source varchar(500),
    ADD COLUMN contact_verified_at timestamptz,
    ADD COLUMN contact_verified_by uuid REFERENCES users(id) ON DELETE SET NULL,
    ADD COLUMN seller_draft varchar(1000),
    ADD COLUMN commercial_status text NOT NULL DEFAULT 'pending',
    ADD COLUMN contact_attempts integer NOT NULL DEFAULT 0,
    ADD COLUMN first_contact_at timestamptz,
    ADD COLUMN replied_at timestamptz,
    ADD COLUMN meeting_at timestamptz,
    ADD COLUMN sold_at timestamptz,
    ADD COLUMN follow_up_task_id uuid REFERENCES crm_tasks(id) ON DELETE SET NULL;

CREATE INDEX idx_prospecting_review_campaign
    ON prospecting_review (tenant_id, campaign_id, created_at);
