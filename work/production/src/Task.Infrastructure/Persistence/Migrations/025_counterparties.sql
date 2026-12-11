ALTER TABLE crm.contacts ADD COLUMN IF NOT EXISTS profile jsonb NOT NULL DEFAULT '{}'
    CHECK (jsonb_typeof(profile) = 'object');

ALTER TABLE crm.companies ADD COLUMN IF NOT EXISTS profile jsonb NOT NULL DEFAULT '{}'
    CHECK (jsonb_typeof(profile) = 'object');

-- Keep supplier keys, receipt/issue lines and historical fields intact. Identity
-- comes only from this explicit mapping, never from a name or tax number.
DO $$
DECLARE
    warehouse record;
    supplier jsonb;
    party uuid;
    owner_id uuid;
    linked jsonb;
BEGIN
    FOR warehouse IN SELECT * FROM work.material_inventory FOR UPDATE LOOP
        linked := '[]';
        owner_id := coalesce(warehouse.manager_id, (SELECT id FROM iam.user_accounts
            WHERE organization_id=warehouse.organization_id AND iam.permission_granted(warehouse.organization_id,id,'organization.manage')
            ORDER BY id LIMIT 1), warehouse.organization_id);
        FOR supplier IN SELECT value FROM jsonb_array_elements(warehouse.document->'suppliers') LOOP
            IF supplier->>'contactId' IS NULL THEN
                party := gen_random_uuid();
                INSERT INTO core.objects(id,organization_id,object_type,created_by,updated_by,created_at,updated_at)
                VALUES(party,warehouse.organization_id,'contact',owner_id,owner_id,statement_timestamp(),statement_timestamp());
                INSERT INTO crm.contacts(id,organization_id,first_name,display_name,notes,profile)
                VALUES(party,warehouse.organization_id,left(supplier->>'name',100),supplier->>'name',supplier->>'note',
                    jsonb_strip_nulls(jsonb_build_object('phones',supplier->>'phone','contactPerson',supplier->>'contact',
                        'taxId',supplier->>'taxDetails')));
                supplier := supplier || jsonb_build_object('contactId',party);
            END IF;
            linked := linked || jsonb_build_array(supplier);
        END LOOP;
        UPDATE work.material_inventory SET document=jsonb_set(document,'{suppliers}',linked)
        WHERE organization_id=warehouse.organization_id AND document->'suppliers' IS DISTINCT FROM linked;
    END LOOP;
END $$;
