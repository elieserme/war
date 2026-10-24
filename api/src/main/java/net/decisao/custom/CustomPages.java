package net.decisao.custom;

import java.util.ArrayList;
import java.util.List;

import jakarta.ws.rs.BadRequestException;
import jakarta.ws.rs.core.Link;
import jakarta.ws.rs.core.Response;
import jakarta.ws.rs.core.UriInfo;

/**
 * Paginated list responses: X-Total-Count with the number of matching rows, and Link with
 * the first, last, previous and next pages (same rels as PanacheEntityResource).
 */
public final class CustomPages {

    private CustomPages() {
    }

    public static void check(int page, int size) {
        if (page < 0 || size < 1) {
            throw new BadRequestException("page ou size inválido.");
        }
    }

    public static Response response(UriInfo uriInfo, List<?> items, int page, int size, long total) {
        int lastPage = (int) Math.max(0, (total - 1) / size);
        List<Link> links = new ArrayList<>();
        links.add(link(uriInfo, 0, size, "first"));
        links.add(link(uriInfo, lastPage, size, "last"));
        if (page > 0) {
            links.add(link(uriInfo, Math.min(page - 1, lastPage), size, "previous"));
        }
        if (page < lastPage) {
            links.add(link(uriInfo, page + 1, size, "next"));
        }

        return Response.ok(items)
                .links(links.toArray(Link[]::new))
                .header("X-Total-Count", total)
                .build();
    }

    private static Link link(UriInfo uriInfo, int page, int size, String rel) {
        return Link.fromUri(uriInfo.getRequestUriBuilder()
                .replaceQueryParam("page", page)
                .replaceQueryParam("size", size)
                .build())
                .rel(rel)
                .build();
    }
}
