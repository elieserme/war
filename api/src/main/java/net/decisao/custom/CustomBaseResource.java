package net.decisao.custom;

import java.time.Instant;
import java.util.ArrayList;
import java.util.List;
import java.util.Locale;
import java.util.Set;
import java.util.UUID;

import org.hibernate.envers.AuditReader;
import org.hibernate.envers.AuditReaderFactory;
import org.hibernate.envers.RevisionType;
import org.hibernate.envers.query.AuditEntity;
import org.hibernate.envers.query.AuditQuery;

import io.quarkus.runtime.annotations.RegisterForReflection;
import io.smallrye.common.annotation.RunOnVirtualThread;
import jakarta.annotation.security.RolesAllowed;
import jakarta.inject.Inject;
import jakarta.persistence.EntityManager;
import jakarta.persistence.criteria.CriteriaBuilder;
import jakarta.persistence.criteria.CriteriaQuery;
import jakarta.persistence.criteria.Expression;
import jakarta.persistence.criteria.Order;
import jakarta.persistence.criteria.Predicate;
import jakarta.persistence.criteria.Root;
import jakarta.persistence.metamodel.Attribute;
import jakarta.transaction.Transactional;
import jakarta.ws.rs.BadRequestException;
import jakarta.ws.rs.ClientErrorException;
import jakarta.ws.rs.Consumes;
import jakarta.ws.rs.DELETE;
import jakarta.ws.rs.DefaultValue;
import jakarta.ws.rs.GET;
import jakarta.ws.rs.NotFoundException;
import jakarta.ws.rs.POST;
import jakarta.ws.rs.PUT;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.PathParam;
import jakarta.ws.rs.Produces;
import jakarta.ws.rs.QueryParam;
import jakarta.ws.rs.core.Context;
import jakarta.ws.rs.core.Link;
import jakarta.ws.rs.core.MediaType;
import jakarta.ws.rs.core.MultivaluedMap;
import jakarta.ws.rs.core.Response;
import jakarta.ws.rs.core.UriInfo;

/**
 * Hand-written replacement for PanacheEntityResource, keeping the same endpoints:
 * GET /, GET /count, GET /{id}, POST /, PUT /{id} (upsert) and DELETE /{id}.
 *
 * The generated PanacheEntityResource does not copy @RunOnVirtualThread to the
 * JAX-RS class it generates, so it ran on worker threads instead.
 *
 * @RunOnVirtualThread and @RolesAllowed must stay on this class: Quarkus REST looks
 * for them on the class that declares each endpoint method, so on a subclass they
 * would be ignored for these inherited methods.
 *
 * The list endpoint also takes field filters and answers with pagination headers,
 * as the admin needs:
 * - ?name=RED (equals) or ?name:op=value, where op is one of eq, ne, contains,
 *   ncontains, startswith, endswith, in (repeat the parameter per value), null and
 *   nnull (both ignore the value and treat "" as null). Only text fields can be
 *   filtered and the comparison ignores case.
 * - X-Total-Count with the number of matching rows, and Link with the first, last,
 *   previous and next pages (same rels as PanacheEntityResource).
 *
 * History comes from Envers, kept in the company schema:
 * - GET /{id}/revisions lists every change to one record, oldest first, with who
 *   made it and the record as it was (a delete keeps the data, store-data-at-delete).
 * - GET /trash lists the records whose last revision is a delete, newest first,
 *   paginated like the list.
 * - POST /{id}/restore recreates a deleted record with the same id, from its delete
 *   revision. Fields that are not audited (createdAt, createdBy) start over.
 *
 * Writes flush inside the method so a unique constraint violation reaches
 * CustomConstraintViolationMapper (409) instead of failing at commit (500).
 */
@RolesAllowed({ "ADMIN", "USER" })
@RunOnVirtualThread
@Consumes(MediaType.APPLICATION_JSON)
@Produces(MediaType.APPLICATION_JSON)
public abstract class CustomBaseResource<E extends CustomBaseModel> {

    private static final Set<String> RESERVED_PARAMS = Set.of("page", "size", "sort");

    // Not '\\': some databases read a backslash inside a string literal as an escape
    private static final char LIKE_ESCAPE = '!';

    @RegisterForReflection
    public record Revision<T>(long revision, Instant timestamp, UUID userId, String type, T data) {
    }

    private final Class<E> entityClass;

    @Inject
    EntityManager em;

    @Context
    UriInfo uriInfo;

    protected CustomBaseResource(Class<E> entityClass) {
        this.entityClass = entityClass;
    }

    @GET
    public Response list(@QueryParam("sort") List<String> sort,
            @QueryParam("page") @DefaultValue("0") int page,
            @QueryParam("size") @DefaultValue("20") int size) {
        if (page < 0 || size < 1) {
            throw new BadRequestException("Invalid page or size");
        }
        MultivaluedMap<String, String> params = uriInfo.getQueryParameters();
        CriteriaBuilder cb = em.getCriteriaBuilder();

        CriteriaQuery<E> query = cb.createQuery(entityClass);
        Root<E> root = query.from(entityClass);
        query.select(root).where(toPredicates(cb, root, params)).orderBy(toOrders(cb, root, sort));
        List<E> entities = em.createQuery(query)
                .setFirstResult(page * size)
                .setMaxResults(size)
                .getResultList();

        CriteriaQuery<Long> countQuery = cb.createQuery(Long.class);
        Root<E> countRoot = countQuery.from(entityClass);
        countQuery.select(cb.count(countRoot)).where(toPredicates(cb, countRoot, params));
        long total = em.createQuery(countQuery).getSingleResult();

        return paged(entities, page, size, total);
    }

    @GET
    @Path("/count")
    public long count() {
        CriteriaBuilder cb = em.getCriteriaBuilder();
        CriteriaQuery<Long> query = cb.createQuery(Long.class);
        query.select(cb.count(query.from(entityClass)));
        return em.createQuery(query).getSingleResult();
    }

    @GET
    @Path("/{id}")
    public E get(@PathParam("id") UUID id) {
        E entity = em.find(entityClass, id);
        if (entity == null) {
            throw new NotFoundException();
        }
        return entity;
    }

    @POST
    @Transactional
    public Response add(E entity) {
        em.persist(entity);
        em.flush();
        return Response.created(uriInfo.getAbsolutePathBuilder().path(entity.id.toString()).build())
                .entity(entity)
                .build();
    }

    @PUT
    @Path("/{id}")
    @Transactional
    public Response update(@PathParam("id") UUID id, E entity) {
        try {
            entity.setId(id);
        } catch (IllegalArgumentException e) {
            throw new BadRequestException(e.getMessage());
        }
        E existing = em.find(entityClass, id);
        if (existing != null) {
            // createdBy is @JsonIgnore'd, so the request body always carries null
            entity.createdBy = existing.createdBy;
            em.merge(entity);
            em.flush();
            return Response.noContent().build();
        }
        em.persist(entity);
        em.flush();
        return Response.created(uriInfo.getAbsolutePath()).entity(entity).build();
    }

    @DELETE
    @Path("/{id}")
    @Transactional
    public Response delete(@PathParam("id") UUID id) {
        E entity = em.find(entityClass, id);
        if (entity == null) {
            throw new NotFoundException();
        }
        em.remove(entity);
        return Response.noContent().build();
    }

    @GET
    @Path("/{id}/revisions")
    public List<Revision<E>> revisions(@PathParam("id") UUID id) {
        List<?> rows = auditReader().createQuery()
                .forRevisionsOfEntity(entityClass, false, true)
                .add(AuditEntity.id().eq(id))
                .addOrder(AuditEntity.revisionNumber().asc())
                .getResultList();
        if (rows.isEmpty()) {
            throw new NotFoundException();
        }
        return rows.stream().map(this::toRevision).toList();
    }

    @GET
    @Path("/trash")
    public Response trash(@QueryParam("page") @DefaultValue("0") int page,
            @QueryParam("size") @DefaultValue("20") int size) {
        if (page < 0 || size < 1) {
            throw new BadRequestException("Invalid page or size");
        }
        List<Revision<E>> deleted = deleted()
                .addOrder(AuditEntity.revisionNumber().desc())
                .setFirstResult(page * size)
                .setMaxResults(size)
                .getResultList().stream().map(this::toRevision).toList();
        long total = (Long) deleted().addProjection(AuditEntity.id().count()).getSingleResult();
        return paged(deleted, page, size, total);
    }

    @POST
    @Path("/{id}/restore")
    @Transactional
    public E restore(@PathParam("id") UUID id) {
        if (em.find(entityClass, id) != null) {
            throw new ClientErrorException(Response.Status.CONFLICT);
        }
        List<?> rows = deleted().add(AuditEntity.id().eq(id)).getResultList();
        if (rows.isEmpty()) {
            throw new NotFoundException();
        }
        E entity = entityClass.cast(((Object[]) rows.getFirst())[0]);
        em.persist(entity);
        em.flush();
        return entity;
    }

    private AuditReader auditReader() {
        return AuditReaderFactory.get(em);
    }

    // Records whose last revision is a delete: deleted and not restored since
    private AuditQuery deleted() {
        return auditReader().createQuery()
                .forRevisionsOfEntity(entityClass, false, true)
                .add(AuditEntity.revisionNumber().maximize().computeAggregationInInstanceContext())
                .add(AuditEntity.revisionType().eq(RevisionType.DEL));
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

    private Response paged(List<?> entities, int page, int size, long total) {
        int lastPage = (int) Math.max(0, (total - 1) / size);
        List<Link> links = new ArrayList<>();
        links.add(pageLink(0, size, "first"));
        links.add(pageLink(lastPage, size, "last"));
        if (page > 0) {
            links.add(pageLink(Math.min(page - 1, lastPage), size, "previous"));
        }
        if (page < lastPage) {
            links.add(pageLink(page + 1, size, "next"));
        }

        return Response.ok(entities)
                .links(links.toArray(Link[]::new))
                .header("X-Total-Count", total)
                .build();
    }

    // Same syntax as PanacheEntityResource: ?sort=name,-rgb or ?sort=name&sort=-rgb
    private List<Order> toOrders(CriteriaBuilder cb, Root<E> root, List<String> sort) {
        List<Order> orders = new ArrayList<>();
        if (sort == null) {
            return orders;
        }
        for (String param : sort) {
            for (String part : param.split(",")) {
                String field = part.trim();
                if (field.isEmpty()) {
                    continue;
                }
                boolean descending = field.startsWith("-");
                if (descending) {
                    field = field.substring(1);
                }
                Attribute<? super E, ?> attribute = attribute(root, field);
                if (attribute == null || attribute.isCollection()) {
                    throw new BadRequestException("Invalid sort parameter '" + param + "'");
                }
                orders.add(descending ? cb.desc(root.get(field)) : cb.asc(root.get(field)));
            }
        }
        return orders;
    }

    private Predicate[] toPredicates(CriteriaBuilder cb, Root<E> root, MultivaluedMap<String, String> params) {
        List<Predicate> predicates = new ArrayList<>();
        for (var param : params.entrySet()) {
            if (RESERVED_PARAMS.contains(param.getKey())) {
                continue;
            }
            String[] key = param.getKey().split(":", 2);
            String operator = key.length == 2 ? key[1] : "eq";
            Attribute<? super E, ?> attribute = attribute(root, key[0]);
            if (attribute == null || attribute.isCollection() || attribute.getJavaType() != String.class) {
                throw new BadRequestException("Invalid filter parameter '" + param.getKey() + "'");
            }
            jakarta.persistence.criteria.Path<String> path = root.get(key[0]);
            Expression<String> field = cb.lower(path);
            List<String> values = param.getValue().stream().map(v -> v.toLowerCase(Locale.ROOT)).toList();

            switch (operator) {
                case "null" -> predicates.add(cb.or(cb.isNull(path), cb.equal(path, "")));
                case "nnull" -> predicates.add(cb.and(cb.isNotNull(path), cb.notEqual(path, "")));
                case "in" -> predicates.add(field.in(values));
                default -> {
                    for (String value : values) {
                        predicates.add(switch (operator) {
                            case "eq" -> cb.equal(field, value);
                            case "ne" -> cb.or(cb.isNull(path), cb.notEqual(field, value));
                            case "contains" -> cb.like(field, "%" + escapeLike(value) + "%", LIKE_ESCAPE);
                            case "ncontains" -> cb.or(cb.isNull(path),
                                    cb.notLike(field, "%" + escapeLike(value) + "%", LIKE_ESCAPE));
                            case "startswith" -> cb.like(field, escapeLike(value) + "%", LIKE_ESCAPE);
                            case "endswith" -> cb.like(field, "%" + escapeLike(value), LIKE_ESCAPE);
                            default -> throw new BadRequestException(
                                    "Invalid filter parameter '" + param.getKey() + "'");
                        });
                    }
                }
            }
        }
        return predicates.toArray(Predicate[]::new);
    }

    private Attribute<? super E, ?> attribute(Root<E> root, String name) {
        try {
            return root.getModel().getAttribute(name);
        } catch (IllegalArgumentException e) {
            return null;
        }
    }

    private static String escapeLike(String value) {
        return value.replace("!", "!!").replace("%", "!%").replace("_", "!_");
    }

    private Link pageLink(int page, int size, String rel) {
        return Link.fromUri(uriInfo.getRequestUriBuilder()
                .replaceQueryParam("page", page)
                .replaceQueryParam("size", size)
                .build())
                .rel(rel)
                .build();
    }
}
