ALTER TABLE meta_whatsapp_accounts
    ADD COLUMN token_valid boolean,
    ADD COLUMN token_checked_at timestamptz;

CREATE INDEX meta_whatsapp_accounts_token_check_idx
    ON meta_whatsapp_accounts(token_checked_at NULLS FIRST, phone_id)
    WHERE token_valid IS DISTINCT FROM false;
