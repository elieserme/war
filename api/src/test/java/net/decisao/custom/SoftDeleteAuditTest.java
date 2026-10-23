package net.decisao.custom;

import static org.junit.jupiter.api.Assertions.assertNotNull;

import io.quarkus.narayana.jta.QuarkusTransaction;
import io.quarkus.test.junit.QuarkusTest;
import jakarta.inject.Inject;
import jakarta.persistence.EntityManager;
import java.util.UUID;
import net.decisao.color.Color;
import org.junit.jupiter.api.Test;

@QuarkusTest
class SoftDeleteAuditTest {

    @Inject
    EntityManager em;

    @Test
    void deleteFillsDeletedBy() {
        UUID id = QuarkusTransaction.requiringNew().call(() -> {
            em.createNativeQuery("insert into company (id, name) values ('00000000000000', 'default') on conflict do nothing").executeUpdate();
            Color c = new Color();
            c.setName("red" + System.nanoTime());
            c.persist();
            return c.id;
        });
        QuarkusTransaction.requiringNew().run(() -> Color.deleteById(id));
        Object deletedBy = QuarkusTransaction.requiringNew().call(() -> em
                .createNativeQuery("select deleted_by from color where id = ?1")
                .setParameter(1, id).getSingleResult());
        System.out.println(">>> deleted_by = " + deletedBy);
        assertNotNull(deletedBy);
    }
}
