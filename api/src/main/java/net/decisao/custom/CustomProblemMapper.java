package net.decisao.custom;

import java.sql.SQLException;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

import org.jboss.resteasy.reactive.server.ServerExceptionMapper;
import org.jose4j.jwt.consumer.InvalidJwtException;

import com.fasterxml.jackson.annotation.JsonInclude;
import com.fasterxml.jackson.core.JsonProcessingException;
import com.fasterxml.jackson.databind.exc.MismatchedInputException;

import io.quarkus.logging.Log;
import io.quarkus.runtime.annotations.RegisterForReflection;
import io.quarkus.security.AuthenticationFailedException;
import io.quarkus.security.ForbiddenException;
import io.quarkus.security.UnauthorizedException;
import io.vertx.core.http.HttpServerRequest;
import jakarta.validation.ConstraintViolation;
import jakarta.validation.ConstraintViolationException;
import jakarta.ws.rs.WebApplicationException;
import jakarta.ws.rs.core.Response;

/**
 * Turns every failure into application/problem+json (02 §8.2), with the request id
 * (CustomRequestId). The security ones reach here because proactive authentication is off.
 *
 * The exceptions: a database constraint violation and the restore of a record that exists
 * answer 409 without a body (CustomConstraintViolationMapper, CustomBaseResource.restore).
 */
public class CustomProblemMapper {

    private static final String TYPE = "https://decisao.net/errors/";

    @RegisterForReflection
    @JsonInclude(JsonInclude.Include.NON_NULL)
    public record Problem(String type, String title, int status, String code, String detail,
            Map<String, List<String>> errors, String requestId) {
    }

    @ServerExceptionMapper
    public Response problem(CustomProblem problem, HttpServerRequest request) {
        return response(problem, request);
    }

    // Bean Validation on request bodies: 422 with the field path (user.email) as the key
    @ServerExceptionMapper
    public Response validation(ConstraintViolationException exception, HttpServerRequest request) {
        Map<String, List<String>> errors = new LinkedHashMap<>();
        for (ConstraintViolation<?> violation : exception.getConstraintViolations()) {
            errors.computeIfAbsent(field(violation), key -> new java.util.ArrayList<>()).add(violation.getMessage());
        }
        return response(CustomProblem.validation(errors), request);
    }

    @ServerExceptionMapper
    public Response authenticationFailed(AuthenticationFailedException exception, HttpServerRequest request) {
        return response(CustomProblem.unauthorized(expired(exception) ? "token_expired" : "token_invalid",
                "Token de acesso inválido ou expirado."), request);
    }

    @ServerExceptionMapper
    public Response unauthorized(UnauthorizedException exception, HttpServerRequest request) {
        return response(CustomProblem.unauthorized("unauthorized", "Autenticação necessária."), request);
    }

    @ServerExceptionMapper
    public Response forbidden(ForbiddenException exception, HttpServerRequest request) {
        return response(CustomProblem.forbidden("forbidden", "Sem permissão para esta operação."), request);
    }

    // Malformed JSON, or a value of the wrong type (an id that is not a UUID v7, text in a number)
    @ServerExceptionMapper
    public Response json(JsonProcessingException exception, HttpServerRequest request) {
        return response(new CustomProblem(400, "bad_request", "Requisição inválida",
                "JSON inválido: " + exception.getOriginalMessage()), request);
    }

    // Quarkus REST has its own mapper for this subtype; this one takes precedence over it
    @ServerExceptionMapper
    public Response mismatchedInput(MismatchedInputException exception, HttpServerRequest request) {
        return json(exception, request);
    }

    // The JAX-RS failures: no route or record (404), bad parameters (400), wrong method or type
    @ServerExceptionMapper
    public Response web(WebApplicationException exception, HttpServerRequest request) {
        Response original = exception.getResponse();
        int status = original.getStatus();
        if (status < 400 || original.hasEntity() || status == 409) {
            return original;
        }
        // Quarkus REST wraps the body that does not parse in a 400
        if (exception.getCause() instanceof JsonProcessingException json) {
            return json(json, request);
        }
        // Quarkus REST answers 404 when a path parameter does not convert (/users/abc): a bad request
        if (status == 404 && exception.getCause() != null) {
            return response(new CustomProblem(400, "bad_request", "Requisição inválida",
                    "Parâmetro inválido no caminho."), request);
        }
        return response(switch (status) {
            case 400 -> new CustomProblem(400, "bad_request", "Requisição inválida", detail(exception,
                    "A requisição é inválida."));
            case 404 -> CustomProblem.notFound();
            case 405 -> new CustomProblem(405, "method_not_allowed", "Método não permitido",
                    "Método não permitido nesta rota.");
            case 406 -> new CustomProblem(406, "not_acceptable", "Formato não aceito",
                    "A API responde em application/json.");
            case 413 -> new CustomProblem(413, "payload_too_large", "Requisição muito grande",
                    "O corpo da requisição excede o limite.");
            case 415 -> new CustomProblem(415, "unsupported_media_type", "Tipo de conteúdo não suportado",
                    "Tipo de conteúdo não suportado nesta rota.");
            default -> new CustomProblem(status, status >= 500 ? "internal_error" : "bad_request",
                    status >= 500 ? "Erro interno" : "Requisição inválida", detail(exception, "Falha na requisição."));
        }, request);
    }

    // Anything else, also when one of the failures above arrives wrapped (by a transaction)
    @ServerExceptionMapper
    public Response unexpected(Exception exception, HttpServerRequest request) {
        for (Throwable cause = exception.getCause(); cause != null; cause = cause.getCause()) {
            switch (cause) {
                case CustomProblem problem -> {
                    return response(problem, request);
                }
                case ConstraintViolationException violation -> {
                    return validation(violation, request);
                }
                case org.hibernate.exception.ConstraintViolationException violation -> {
                    return new CustomConstraintViolationMapper().toResponse(violation);
                }
                case WebApplicationException web -> {
                    return web(web, request);
                }
                default -> {
                }
            }
            // Every pooled connection busy for longer than DATABASE_ACQUISITION_TIMEOUT (02 §3.2)
            if (cause instanceof SQLException sql && String.valueOf(sql.getMessage()).contains("Acquisition timeout")) {
                return response(new CustomProblem(503, "service_unavailable",
                        "Serviço indisponível", "A API está ocupada; tente de novo em instantes."), request);
            }
        }
        Log.errorf(exception, "Unexpected failure of request %s", CustomRequestId.of(request));
        return response(new CustomProblem(500, "internal_error", "Erro interno",
                "Erro inesperado. Informe o requestId ao suporte."), request);
    }

    // A 503 says when to try again (02 §3.2, §17.3)
    private static Response response(CustomProblem problem, HttpServerRequest request) {
        return Response.status(problem.status())
                .header("Retry-After", problem.status() == 503 ? "1" : null)
                .type("application/problem+json")
                .entity(new Problem(TYPE + problem.code(), problem.title(), problem.status(),
                        problem.code(), problem.getMessage(), problem.errors(), CustomRequestId.of(request)))
                .build();
    }

    // Our own messages (BadRequestException("...")); not the generic "HTTP 400 Bad Request"
    private static String detail(WebApplicationException exception, String fallback) {
        String message = exception.getMessage();
        return message == null || message.startsWith("HTTP ") ? fallback : message;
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
