CREATE TABLE meta_whatsapp_conversations (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL,
    phone_id text NOT NULL,
    contact_key text NOT NULL,
    encrypted_contact text NOT NULL,
    last_inbound_at timestamptz NOT NULL,
    last_activity_at timestamptz NOT NULL,
    UNIQUE (tenant_id, phone_id, contact_key),
    UNIQUE (tenant_id, id),
    FOREIGN KEY (tenant_id, phone_id)
        REFERENCES meta_whatsapp_accounts(tenant_id, phone_id) ON DELETE CASCADE
);

CREATE INDEX meta_whatsapp_conversations_activity_idx
    ON meta_whatsapp_conversations(tenant_id, last_activity_at DESC);

CREATE TABLE meta_whatsapp_messages (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL,
    conversation_id uuid NOT NULL,
    request_key text NOT NULL,
    encrypted_text text NOT NULL,
    direction text NOT NULL CHECK (direction IN ('inbound', 'outbound')),
    status text NOT NULL CHECK (status IN ('received', 'pending', 'sent', 'failed', 'uncertain')),
    created_at timestamptz NOT NULL,
    UNIQUE (tenant_id, conversation_id, request_key),
    FOREIGN KEY (tenant_id, conversation_id)
        REFERENCES meta_whatsapp_conversations(tenant_id, id) ON DELETE CASCADE
);

CREATE INDEX meta_whatsapp_messages_conversation_idx
    ON meta_whatsapp_messages(tenant_id, conversation_id, created_at DESC);
