package net.decisao.custom;

import org.hibernate.exception.ConstraintViolationException;

import jakarta.ws.rs.core.Response;
import jakarta.ws.rs.ext.ExceptionMapper;
import jakarta.ws.rs.ext.Provider;

/**
 * Answers 409 Conflict on database constraint violations (e.g. duplicate name per company),
 * as PanacheEntityResource did.
 */
@Provider
public class CustomConstraintViolationMapper implements ExceptionMapper<ConstraintViolationException> {

    @Override
    public Response toResponse(ConstraintViolationException exception) {
        return Response.status(Response.Status.CONFLICT).build();
    }

}
