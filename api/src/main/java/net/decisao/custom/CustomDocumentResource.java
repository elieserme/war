package net.decisao.custom;

import java.util.Set;
import java.util.UUID;
import java.util.function.Consumer;

import io.quarkus.narayana.jta.QuarkusTransaction;
import jakarta.inject.Inject;
import jakarta.persistence.LockModeType;
import jakarta.ws.rs.NotFoundException;

/**
 * CRUD of a numbered document with a status (04 §6, §7): the number comes from its
 * sequence on create; the status, the number and the code are read only; only the
 * statuses of editableStatuses() may be changed or deleted. Actions (send, complete,
 * cancel...) run with transition(), on the locked document.
 */
public abstract class CustomDocumentResource<E extends CustomBaseModel> extends CustomBaseResource<E> {

    @Inject
    protected CustomSequences sequences;

    private final Class<E> type;

    protected CustomDocumentResource(Class<E> type, String permission) {
        super(type, permission);
        this.type = type;
    }

    protected abstract String status(E entity);

    protected Set<String> editableStatuses() {
        return Set.of("draft");
    }

    /**
     * Copies the fields the API keeps (number, code, status, dates) from existing, or starts
     * them on a create. A restore brings them in the snapshot (existing is null too): the
     * number is kept when it is already set.
     */
    protected abstract void keepReadOnly(E entity, E existing);

    // Checks and totals of a document being saved, after keepReadOnly
    protected void validateDocument(E entity, E existing) {
    }

    @Override
    protected final void validate(E entity, E existing) {
        if (existing != null && !editableStatuses().contains(status(existing))) {
            throw notEditable(status(existing));
        }
        keepReadOnly(entity, existing);
        validateDocument(entity, existing);
    }

    @Override
    protected void beforeDelete(E existing) {
        if (!editableStatuses().contains(status(existing))) {
            throw notEditable(status(existing));
        }
    }

    // Runs the action on the document, locked until the commit, and answers it as it ends
    protected E transition(UUID id, String permission, Consumer<E> work) {
        CustomPermissions.require(identity(), permission);
        QuarkusTransaction.requiringNew().run(() -> {
            E entity = em().find(type, id, LockModeType.PESSIMISTIC_WRITE);
            if (entity == null) {
                throw new NotFoundException();
            }
            work.accept(entity);
            em().flush();
        });
        return get(id);
    }

    protected static CustomProblem invalidStatus(String status, String action) {
        return CustomProblem.conflict("invalid_status", "Não é possível " + action + " um documento em " + status + ".");
    }

    private static CustomProblem notEditable(String status) {
        return CustomProblem.conflict("invalid_status", "Um documento em " + status + " não pode ser alterado nem excluído.");
    }
}
