CREATE TABLE instagram_reply_outbox (
    inbound_id uuid PRIMARY KEY REFERENCES messages(id) ON DELETE CASCADE,
    reply_id uuid NOT NULL UNIQUE REFERENCES messages(id) ON DELETE CASCADE,
    account_id uuid NOT NULL REFERENCES instagram_accounts(id) ON DELETE CASCADE,
    recipient_id text NOT NULL,
    expires_at timestamptz NOT NULL,
    claimed_at timestamptz,
    completed_at timestamptz
);

CREATE INDEX idx_instagram_reply_outbox_pending
    ON instagram_reply_outbox (expires_at) WHERE claimed_at IS NULL AND completed_at IS NULL;
