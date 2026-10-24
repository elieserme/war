package net.decisao.custom;

import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

import org.jboss.resteasy.reactive.server.ServerExceptionMapper;
import org.jose4j.jwt.consumer.InvalidJwtException;

import com.fasterxml.jackson.annotation.JsonInclude;

import io.quarkus.runtime.annotations.RegisterForReflection;
import io.quarkus.security.AuthenticationFailedException;
import io.quarkus.security.ForbiddenException;
import io.quarkus.security.UnauthorizedException;
import jakarta.validation.ConstraintViolation;
import jakarta.validation.ConstraintViolationException;
import jakarta.ws.rs.core.Response;

/**
 * Turns CustomProblem, validation and security failures into application/problem+json
 * (02 §8.2). The security ones reach here because proactive authentication is off.
 */
public class CustomProblemMapper {

    private static final String TYPE = "https://decisao.net/errors/";

    @RegisterForReflection
    @JsonInclude(JsonInclude.Include.NON_NULL)
    public record Problem(String type, String title, int status, String code, String detail,
            Map<String, List<String>> errors) {
    }

    @ServerExceptionMapper
    public Response problem(CustomProblem problem) {
        return response(problem);
    }

    // Bean Validation on request bodies: 422 with the field path (user.email) as the key
    @ServerExceptionMapper
    public Response validation(ConstraintViolationException exception) {
        Map<String, List<String>> errors = new LinkedHashMap<>();
        for (ConstraintViolation<?> violation : exception.getConstraintViolations()) {
            errors.computeIfAbsent(field(violation), key -> new java.util.ArrayList<>()).add(violation.getMessage());
        }
        return response(CustomProblem.validation(errors));
    }

    @ServerExceptionMapper
    public Response authenticationFailed(AuthenticationFailedException exception) {
        return response(CustomProblem.unauthorized(expired(exception) ? "token_expired" : "token_invalid",
                "Token de acesso inválido ou expirado."));
    }

    @ServerExceptionMapper
    public Response unauthorized(UnauthorizedException exception) {
        return response(CustomProblem.unauthorized("unauthorized", "Autenticação necessária."));
    }

    @ServerExceptionMapper
    public Response forbidden(ForbiddenException exception) {
        return response(CustomProblem.forbidden("forbidden", "Sem permissão para esta operação."));
    }

    private static Response response(CustomProblem problem) {
        return Response.status(problem.status())
                .type("application/problem+json")
                .entity(new Problem(TYPE + problem.code(), problem.title(), problem.status(),
                        problem.code(), problem.getMessage(), problem.errors()))
                .build();
    }

    // signup.request.user.email -> user.email (drops the method and the parameter)
    private static String field(ConstraintViolation<?> violation) {
        String path = violation.getPropertyPath().toString();
        String[] parts = path.split("\\.", 3);
        return parts.length == 3 ? parts[2] : parts[parts.length - 1];
    }

    private static boolean expired(Throwable exception) {
        for (Throwable cause = exception; cause != null; cause = cause.getCause()) {
            if (cause instanceof InvalidJwtException jwt && jwt.hasExpired()) {
                return true;
            }
        }
        return false;
    }
}
