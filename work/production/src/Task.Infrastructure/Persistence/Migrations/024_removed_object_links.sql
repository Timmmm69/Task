-- Keep the original identity and ordering metadata for the user's Undo action.
CREATE TABLE core.removed_object_links (
    id uuid PRIMARY KEY, organization_id uuid NOT NULL, source_object_id uuid NOT NULL, target_object_id uuid NOT NULL,
    link_type text NOT NULL, created_by uuid NOT NULL, created_at timestamptz NOT NULL,
    removed_by uuid NOT NULL, expires_at timestamptz NOT NULL,
    FOREIGN KEY (organization_id,source_object_id) REFERENCES core.objects(organization_id,id) ON DELETE CASCADE,
    FOREIGN KEY (organization_id,target_object_id) REFERENCES core.objects(organization_id,id) ON DELETE CASCADE
);
CREATE INDEX ix_removed_links_expiry ON core.removed_object_links(expires_at);
