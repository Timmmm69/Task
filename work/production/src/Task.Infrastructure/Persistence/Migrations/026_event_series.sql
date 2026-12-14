CREATE TABLE calendar.event_series (
    organization_id uuid NOT NULL,
    id uuid NOT NULL,
    owner_id uuid NOT NULL,
    state jsonb NOT NULL,
    PRIMARY KEY (organization_id, id)
);
CREATE INDEX event_series_members ON calendar.event_series USING gin ((state->'members'));
CREATE INDEX event_series_horizon ON calendar.event_series ((state->>'through')) WHERE state->>'closed'='false';
CREATE INDEX task_planned_period ON work.tasks (organization_id, (card_content->>'scheduledDate'),
    (coalesce(card_content->>'scheduledEndDate', card_content->>'scheduledDate')));
