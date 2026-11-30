CREATE INDEX IF NOT EXISTS idx_crm_tasks_pending_lead_due
    ON crm_tasks (tenant_id, lead_id, due_date) WHERE status = 'Pendente';

CREATE OR REPLACE FUNCTION refresh_lead_follow_up(task_tenant uuid, task_lead uuid)
RETURNS void
LANGUAGE plpgsql
AS $$
BEGIN
    -- Serialize recalculation for the same lead without conflicting with FK checks.
    PERFORM 1 FROM leads WHERE tenant_id = task_tenant AND id = task_lead FOR NO KEY UPDATE;
    IF NOT FOUND THEN
        RETURN;
    END IF;

    UPDATE leads AS lead
    SET next_follow_up_at = pending.due_date, updated_at = now()
    FROM (
        SELECT min(due_date) AS due_date
        FROM crm_tasks
        WHERE tenant_id = task_tenant AND lead_id = task_lead AND status = 'Pendente'
    ) AS pending
    WHERE lead.tenant_id = task_tenant AND lead.id = task_lead
      AND lead.next_follow_up_at IS DISTINCT FROM pending.due_date;
END;
$$;

CREATE OR REPLACE FUNCTION sync_lead_follow_up_from_task()
RETURNS trigger
LANGUAGE plpgsql
AS $$
BEGIN
    IF TG_OP = 'DELETE' THEN
        PERFORM refresh_lead_follow_up(OLD.tenant_id, OLD.lead_id);
        RETURN OLD;
    END IF;

    PERFORM refresh_lead_follow_up(NEW.tenant_id, NEW.lead_id);
    RETURN NEW;
END;
$$;

CREATE TRIGGER crm_tasks_sync_follow_up
AFTER INSERT OR DELETE OR UPDATE OF status, due_date ON crm_tasks
FOR EACH ROW EXECUTE FUNCTION sync_lead_follow_up_from_task();

UPDATE leads AS lead
SET next_follow_up_at = pending.due_date
FROM (
    SELECT previous.id, min(task.due_date) AS due_date
    FROM leads AS previous
    LEFT JOIN crm_tasks AS task ON task.lead_id = previous.id
      AND task.tenant_id = previous.tenant_id AND task.status = 'Pendente'
    GROUP BY previous.id
) AS pending
WHERE lead.id = pending.id AND lead.next_follow_up_at IS DISTINCT FROM pending.due_date;
