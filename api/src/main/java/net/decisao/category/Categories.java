package net.decisao.category;

import java.util.ArrayList;
import java.util.List;
import java.util.UUID;

import jakarta.persistence.EntityManager;

public final class Categories {

    private Categories() {
    }

    // The category and every category below it (filters "categoryId includes subcategories")
    public static List<UUID> withSubcategories(EntityManager em, UUID id) {
        List<UUID> ids = new ArrayList<>(List.of(id));
        for (int i = 0; i < ids.size(); i++) {
            ids.addAll(em.createQuery("select id from ProductCategory where parentId = :id", UUID.class)
                    .setParameter("id", ids.get(i)).getResultList());
        }
        return ids;
    }
}
