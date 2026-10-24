package net.decisao.custom;

import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.UUID;
import java.util.function.Function;

import io.quarkus.runtime.annotations.RegisterForReflection;

/**
 * Records kept in a tree by a parentId: the tree of the list, and the checks of a new
 * parent (no cycles, maximum depth).
 */
public final class CustomTree {

    @RegisterForReflection
    public record Node<T>(T data, List<Node<T>> children) {
    }

    private CustomTree() {
    }

    // Keeps the order of the records among siblings; an unknown parent makes a root
    public static <T> List<Node<T>> of(List<T> records, Function<T, UUID> id, Function<T, UUID> parentId) {
        Map<UUID, Node<T>> nodes = new LinkedHashMap<>();
        records.forEach(each -> nodes.put(id.apply(each), new Node<>(each, new ArrayList<>())));
        List<Node<T>> roots = new ArrayList<>();
        for (Node<T> node : nodes.values()) {
            Node<T> parent = nodes.get(parentId.apply(node.data()));
            (parent == null ? roots : parent.children()).add(node);
        }
        return roots;
    }

    /**
     * Refuses a parent that is the record itself or one of its descendants, and a record
     * deeper than maxDepth levels (1 = a root). parentOf answers the parent of an id.
     */
    public static void checkNoCycle(UUID id, UUID parentId, Function<UUID, UUID> parentOf, int maxDepth) {
        int depth = 1;
        for (UUID each = parentId; each != null; each = parentOf.apply(each)) {
            if (each.equals(id)) {
                throw CustomProblem.validation("parentId", "A categoria não pode ficar abaixo dela mesma.");
            }
            if (++depth > maxDepth) {
                throw CustomProblem.validation("parentId", "Máximo de " + maxDepth + " níveis.");
            }
        }
    }
}
