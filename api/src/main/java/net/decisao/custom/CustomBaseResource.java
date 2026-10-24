package net.decisao.custom;

import java.util.ArrayList;
import java.util.List;
import java.util.Locale;
import java.util.Set;
import java.util.UUID;

import io.quarkus.narayana.jta.QuarkusTransaction;
import io.quarkus.security.Authenticated;
import io.quarkus.security.identity.SecurityIdentity;
import io.smallrye.common.annotation.RunOnVirtualThread;
import jakarta.inject.Inject;
import jakarta.persistence.EntityManager;
import jakarta.persistence.criteria.CriteriaBuilder;
import jakarta.persistence.criteria.CriteriaQuery;
import jakarta.persistence.criteria.Expression;
import jakarta.persistence.criteria.Order;
import jakarta.persistence.criteria.Predicate;
import jakarta.persistence.criteria.Root;
import jakarta.persistence.metamodel.Attribute;
import jakarta.validation.Valid;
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
 * @RunOnVirtualThread and @Authenticated must stay on this class: Quarkus REST looks
 * for them on the class that declares each endpoint method, so on a subclass they
 * would be ignored for these inherited methods.
 *
 * The list endpoint also takes field filters and answers with pagination headers,
 * as the admin needs:
 * - ?name=RED (equals) or ?name:op=value, where op is one of eq, ne, contains,
 *   ncontains, startswith, endswith, in (repeat the parameter per value), null and
 *   nnull (both ignore the value and treat "" as null). Only text fields can be
 *   filtered and the comparison ignores case.
 * - X-Total-Count and Link headers (CustomPages).
 *
 * History comes from Envers, kept in the company schema:
 * - GET /{id}/revisions lists every change to one record, oldest first, with who
 *   made it and the record as it was (a delete keeps the data, store-data-at-delete).
 * - GET /trash lists the records whose last revision is a delete, newest first,
 *   paginated like the list.
 * - POST /{id}/restore recreates a deleted record with the same id, from its delete
 *   revision. Fields that are not audited (createdAt, createdBy) start over.
 *
 * Every endpoint checks a permission of the resource (04 §1): {p}.read for the reads,
 * {p}.create, {p}.update and {p}.delete for the writes (a PUT that creates needs .create),
 * {p}.trash for the trash and the restore, and {p}.audit for the revisions.
 *
 * Request bodies are checked with Bean Validation (@Valid): a failure answers 422
 * validation_error with the field (CustomProblemMapper).
 *
 * Writes run in their own transaction and flush inside it, so a unique constraint
 * violation reaches CustomConstraintViolationMapper (409) instead of failing at commit
 * (500), and afterWrite() runs once the change is committed.
 */
@Authenticated
@RunOnVirtualThread
@Consumes(MediaType.APPLICATION_JSON)
@Produces(MediaType.APPLICATION_JSON)
public abstract class CustomBaseResource<E extends CustomBaseModel> {

    private static final Set<String> RESERVED_PARAMS = Set.of("page", "size", "sort");

    // Not '\\': some databases read a backslash inside a string literal as an escape
    private static final char LIKE_ESCAPE = '!';

    private final Class<E> entityClass;
    private final String permission;

    @Inject
    EntityManager em;

    @Inject
    SecurityIdentity identity;

    @Context
    UriInfo uriInfo;

    // permission is the base of the resource's permissions: brands -> brands.read, ...
    protected CustomBaseResource(Class<E> entityClass, String permission) {
        this.entityClass = entityClass;
        this.permission = permission;
    }

    // Called before a create (existing is null) or an update; throw CustomProblem to refuse it
    protected void validate(E entity, E existing) {
    }

    protected void beforeDelete(E existing) {
    }

    // After any committed write (create, update, delete, restore)
    protected void afterWrite() {
    }

    // The permission of the trash and the restore, for catalogs without a .trash one
    protected String trashPermission() {
        return permission + ".trash";
    }

    @GET
    public Response list(@QueryParam("sort") List<String> sort,
            @QueryParam("page") @DefaultValue("0") int page,
            @QueryParam("size") @DefaultValue("20") int size) {
        require(".read");
        CustomPages.check(page, size);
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

        return CustomPages.response(uriInfo, entities, page, size, total);
    }

    @GET
    @Path("/count")
    public long count() {
        require(".read");
        CriteriaBuilder cb = em.getCriteriaBuilder();
        CriteriaQuery<Long> query = cb.createQuery(Long.class);
        query.select(cb.count(query.from(entityClass)));
        return em.createQuery(query).getSingleResult();
    }

    @GET
    @Path("/{id}")
    public E get(@PathParam("id") UUID id) {
        require(".read");
        E entity = em.find(entityClass, id);
        if (entity == null) {
            throw new NotFoundException();
        }
        return entity;
    }

    @POST
    public Response add(@Valid E entity) {
        require(".create");
        QuarkusTransaction.requiringNew().run(() -> {
            validate(entity, null);
            em.persist(entity);
            em.flush();
        });
        afterWrite();
        return Response.created(uriInfo.getAbsolutePathBuilder().path(entity.id.toString()).build())
                .entity(entity)
                .build();
    }

    @PUT
    @Path("/{id}")
    public Response update(@PathParam("id") UUID id, @Valid E entity) {
        try {
            entity.setId(id);
        } catch (IllegalArgumentException e) {
            throw new BadRequestException(e.getMessage());
        }
        boolean created = QuarkusTransaction.requiringNew().call(() -> {
            E existing = em.find(entityClass, id);
            if (existing != null) {
                require(".update");
                validate(entity, existing);
                // createdBy is @JsonIgnore'd, so the request body always carries null
                entity.createdBy = existing.createdBy;
                em.merge(entity);
                em.flush();
                return false;
            }
            require(".create");
            validate(entity, null);
            em.persist(entity);
            em.flush();
            return true;
        });
        afterWrite();
        return created
                ? Response.created(uriInfo.getAbsolutePath()).entity(entity).build()
                : Response.noContent().build();
    }

    @DELETE
    @Path("/{id}")
    public Response delete(@PathParam("id") UUID id) {
        require(".delete");
        QuarkusTransaction.requiringNew().run(() -> {
            E entity = em.find(entityClass, id);
            if (entity == null) {
                throw new NotFoundException();
            }
            beforeDelete(entity);
            em.remove(entity);
            em.flush();
        });
        afterWrite();
        return Response.noContent().build();
    }

    @GET
    @Path("/{id}/revisions")
    public List<CustomHistory.Revision<E>> revisions(@PathParam("id") UUID id) {
        require(".audit");
        List<CustomHistory.Revision<E>> revisions = history().revisions(id);
        if (revisions.isEmpty()) {
            throw new NotFoundException();
        }
        return revisions;
    }

    @GET
    @Path("/trash")
    public Response trash(@QueryParam("page") @DefaultValue("0") int page,
            @QueryParam("size") @DefaultValue("20") int size) {
        CustomPermissions.require(identity, trashPermission());
        CustomPages.check(page, size);
        CustomHistory.Page<CustomHistory.Revision<E>> trash = history().trash(page, size);
        return CustomPages.response(uriInfo, trash.items(), page, size, trash.total());
    }

    @POST
    @Path("/{id}/restore")
    public E restore(@PathParam("id") UUID id) {
        CustomPermissions.require(identity, trashPermission());
        E restored = QuarkusTransaction.requiringNew().call(() -> {
            if (em.find(entityClass, id) != null) {
                throw new ClientErrorException(Response.Status.CONFLICT);
            }
            E entity = history().deletedSnapshot(id).orElseThrow(NotFoundException::new);
            validate(entity, null);
            em.persist(entity);
            em.flush();
            return entity;
        });
        afterWrite();
        return restored;
    }

    private void require(String action) {
        CustomPermissions.require(identity, permission + action);
    }

    private CustomHistory<E> history() {
        return new CustomHistory<>(em, entityClass);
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
                    throw new BadRequestException("Ordenação inválida: '" + param + "'.");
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
                throw new BadRequestException("Filtro inválido: '" + param.getKey() + "'.");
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
                                    "Filtro inválido: '" + param.getKey() + "'.");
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

}
