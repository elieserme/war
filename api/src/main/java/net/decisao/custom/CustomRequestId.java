package net.decisao.custom;

import java.util.UUID;
import java.util.regex.Pattern;

import io.vertx.core.http.HttpServerRequest;
import io.vertx.ext.web.Router;
import jakarta.enterprise.context.ApplicationScoped;
import jakarta.enterprise.event.Observes;

/**
 * Gives every request an id (02 §3): the client's X-Request-Id when it is a safe token,
 * otherwise a new UUID. The id is answered in the X-Request-Id header of every response
 * and in the requestId of every problem+json (CustomProblemMapper), so a failure a client
 * reports can be found in the logs.
 *
 * A route of the HTTP layer, before Quarkus REST, so it also covers routes that match no
 * resource and failures of the authentication.
 */
@ApplicationScoped
public class CustomRequestId {

    public static final String HEADER = "X-Request-Id";

    private static final Pattern SAFE = Pattern.compile("[A-Za-z0-9._-]{1,64}");

    void register(@Observes Router router) {
        router.route().order(Integer.MIN_VALUE).handler(context -> {
            String id = context.request().getHeader(HEADER);
            if (id == null || !SAFE.matcher(id).matches()) {
                id = UUID.randomUUID().toString();
            }
            context.response().putHeader(HEADER, id);
            context.next();
        });
    }

    public static String of(HttpServerRequest request) {
        return request == null ? null : request.response().headers().get(HEADER);
    }
}
