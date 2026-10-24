package net.decisao.custom;

import java.util.HashMap;
import java.util.List;
import java.util.Map;

import jakarta.persistence.EntityManager;
import jakarta.persistence.TypedQuery;

/**
 * The where of a JPQL read built from optional filters: and() skips a null value, so each
 * filter is one line. Pages through the result with its total.
 */
public final class CustomWhere {

    public record Page<T>(List<T> items, long total) {
    }

    private final StringBuilder where = new StringBuilder();
    private final Map<String, Object> params = new HashMap<>();

    // clause uses :name, e.g. and("t.kind = :kind", "kind", kind)
    public CustomWhere and(String clause, String name, Object value) {
        if (value != null && !(value instanceof String text && text.isBlank())) {
            where.append(" and ").append(clause);
            params.put(name, value);
        }
        return this;
    }

    public CustomWhere and(boolean when, String clause) {
        if (when) {
            where.append(" and ").append(clause);
        }
        return this;
    }

    @Override
    public String toString() {
        return where.toString();
    }

    public <T> TypedQuery<T> query(EntityManager em, String jpql, Class<T> type) {
        TypedQuery<T> query = em.createQuery(jpql, type);
        params.forEach(query::setParameter);
        return query;
    }

    /** select + from (whose where ends where this goes) + order, a page of it and the count. */
    public <T> Page<T> page(EntityManager em, String select, String from, String order, Class<T> type, int page,
            int size) {
        List<T> items = query(em, select + from + this + " " + order, type)
                .setFirstResult(page * size).setMaxResults(size).getResultList();
        long total = query(em, "select count(*)" + from + this, Long.class).getSingleResult();
        return new Page<>(items, total);
    }
}
