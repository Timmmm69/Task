using Npgsql;
using Task.Domain;

namespace Task.Infrastructure.Persistence;

/// <summary>Publish identifiers only. Receivers re-read the changed aggregate under their own permissions.</summary>
internal static class PostgresOccurrenceChanges
{
    public static void Publish(NpgsqlConnection connection, NpgsqlTransaction transaction, string type, SyncableEntityMetadata metadata)
    {
        var operation = metadata.LifecycleState == EntityLifecycleState.Trashed ? "trash" : metadata.Version == 1 ? "create" : "patch";
        using var command = new NpgsqlCommand("""
            WITH change AS (
                INSERT INTO governance.domain_events(id,organization_id,aggregate_id,aggregate_type,aggregate_version,
                    event_type,actor_user_id,correlation_id,operation_id,idempotency_key,changed_fields,payload)
                VALUES($1,$2,$3,$4,$5,$6,$7,$1,'occurrence.'||$4,$1::text,$8,
                    jsonb_build_object('objectId',$3,'version',$5))
                RETURNING id,organization_id,event_type,payload
            )
            INSERT INTO governance.outbox_messages(id,organization_id,domain_event_id,destination,message_type,payload)
            SELECT id,organization_id,id,'sync',event_type,payload FROM change;
            """, connection, transaction);
        command.Parameters.AddWithValue(Guid.NewGuid());
        command.Parameters.AddWithValue(metadata.OrganizationId);
        command.Parameters.AddWithValue(metadata.Id);
        command.Parameters.AddWithValue(type);
        command.Parameters.AddWithValue(metadata.Version);
        command.Parameters.AddWithValue(type + "." + operation);
        command.Parameters.AddWithValue(metadata.UpdatedBy);
        command.Parameters.AddWithValue(new[] { "recurrenceSeriesId", "version" });
        command.ExecuteNonQuery();
    }
}
