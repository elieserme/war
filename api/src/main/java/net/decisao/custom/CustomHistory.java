package net.decisao.custom;

import java.time.Instant;
import java.util.List;
import java.util.Optional;
import java.util.UUID;

import org.hibernate.envers.AuditReaderFactory;
import org.hibernate.envers.RevisionType;
import org.hibernate.envers.query.AuditEntity;
import org.hibernate.envers.query.AuditQuery;

import io.quarkus.runtime.annotations.RegisterForReflection;
import jakarta.persistence.EntityManager;

/**
 * Envers history of one entity type, in the schema of the current session: the changes
 * to a record, the trash and the deleted snapshot a restore recreates.
 */
public class CustomHistory<E> {

    @RegisterForReflection
    public record Revision<T>(long revision, Instant timestamp, UUID userId, String type, T data) {
    }

    public record Page<T>(List<T> items, long total) {
    }

    private final EntityManager em;
    private final Class<E> entityClass;

    public CustomHistory(EntityManager em, Class<E> entityClass) {
        this.em = em;
        this.entityClass = entityClass;
    }

    // Oldest first; empty when the record never existed
    public List<Revision<E>> revisions(UUID id) {
        return toRevisions(query()
                .add(AuditEntity.id().eq(id))
                .addOrder(AuditEntity.revisionNumber().asc()));
    }

    // Newest first
    public Page<Revision<E>> trash(int page, int size) {
        List<Revision<E>> items = toRevisions(deleted()
                .addOrder(AuditEntity.revisionNumber().desc())
                .setFirstResult(page * size)
                .setMaxResults(size));
        long total = (Long) deleted().addProjection(AuditEntity.id().count()).getSingleResult();
        return new Page<>(items, total);
    }

    // The record as it was deleted, to be persisted again with the same id
    public Optional<E> deletedSnapshot(UUID id) {
        List<?> rows = deleted().add(AuditEntity.id().eq(id)).getResultList();
        return rows.stream().findFirst().map(row -> entityClass.cast(((Object[]) row)[0]));
    }

    private AuditQuery query() {
        return AuditReaderFactory.get(em).createQuery().forRevisionsOfEntity(entityClass, false, true);
    }

    // Records whose last revision is a delete: deleted and not restored since
    private AuditQuery deleted() {
        return query()
                .add(AuditEntity.revisionNumber().maximize().computeAggregationInInstanceContext())
                .add(AuditEntity.revisionType().eq(RevisionType.DEL));
    }

    // Envers answers a raw List; as List<?> it is read without unchecked conversions
    private List<Revision<E>> toRevisions(AuditQuery query) {
        List<?> rows = query.getResultList();
        return rows.stream().map(this::toRevision).toList();
    }

    private Revision<E> toRevision(Object row) {
        Object[] columns = (Object[]) row;
        CustomRevisionEntity revision = (CustomRevisionEntity) columns[1];
        String type = switch ((RevisionType) columns[2]) {
            case ADD -> "create";
            case MOD -> "update";
            case DEL -> "delete";
        };
        return new Revision<>(revision.id, Instant.ofEpochMilli(revision.timestamp), revision.userId, type,
                entityClass.cast(columns[0]));
    }
}
