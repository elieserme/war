package net.decisao.custom;

import java.util.ArrayList;
import java.util.List;
import java.util.UUID;

import io.smallrye.common.annotation.RunOnVirtualThread;
import jakarta.annotation.security.RolesAllowed;
import jakarta.inject.Inject;
import jakarta.persistence.EntityManager;
import jakarta.persistence.criteria.CriteriaBuilder;
import jakarta.persistence.criteria.CriteriaQuery;
import jakarta.persistence.criteria.Order;
import jakarta.persistence.criteria.Root;
import jakarta.transaction.Transactional;
import jakarta.ws.rs.BadRequestException;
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
 * Writes flush inside the method so a unique constraint violation reaches
 * CustomConstraintViolationMapper (409) instead of failing at commit (500).
 */
@RolesAllowed({ "ADMIN", "USER" })
@RunOnVirtualThread
@Consumes(MediaType.APPLICATION_JSON)
@Produces(MediaType.APPLICATION_JSON)
public abstract class CustomBaseResource<E extends CustomBaseModel> {

    private final Class<E> entityClass;

    @Inject
    EntityManager em;

    @Context
    UriInfo uriInfo;

    protected CustomBaseResource(Class<E> entityClass) {
        this.entityClass = entityClass;
    }

    @GET
    public List<E> list(@QueryParam("sort") List<String> sort,
            @QueryParam("page") @DefaultValue("0") int page,
            @QueryParam("size") @DefaultValue("20") int size) {
        if (page < 0 || size < 1) {
            throw new BadRequestException("Invalid page or size");
        }
        CriteriaBuilder cb = em.getCriteriaBuilder();
        CriteriaQuery<E> query = cb.createQuery(entityClass);
        Root<E> root = query.from(entityClass);
        query.select(root).orderBy(toOrders(cb, root, sort));
        return em.createQuery(query)
                .setFirstResult(page * size)
                .setMaxResults(size)
                .getResultList();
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
                try {
                    // Root.get validates the field against the entity metamodel
                    orders.add(descending ? cb.desc(root.get(field)) : cb.asc(root.get(field)));
                } catch (IllegalArgumentException e) {
                    throw new BadRequestException("Invalid sort parameter '" + param + "'");
                }
            }
        }
        return orders;
    }
}
