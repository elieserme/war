package net.decisao.finance;

import java.util.List;

import org.eclipse.microprofile.openapi.annotations.Operation;
import org.eclipse.microprofile.openapi.annotations.tags.Tag;

import jakarta.ws.rs.GET;
import jakarta.ws.rs.Path;
import net.decisao.custom.CustomBaseResource;
import net.decisao.custom.CustomProblem;
import net.decisao.custom.CustomTree;

@Path("/v1/financial-categories")
@Tag(name = "Financial category (v1)", description = "Chart of accounts")
public class FinancialCategoryResourceV1 extends CustomBaseResource<FinancialCategory> {

    public FinancialCategoryResourceV1() {
        super(FinancialCategory.class, "financial_categories");
    }

    @Override
    protected List<String> searchFields() {
        return List.of("code", "name");
    }

    @GET
    @Path("/tree")
    @Operation(summary = "Tree", description = "Every category, as a tree ordered by code and name")
    public List<CustomTree.Node<FinancialCategory>> tree() {
        require(".read");
        List<FinancialCategory> all = em().createQuery(
                "from FinancialCategory order by code nulls last, name", FinancialCategory.class).getResultList();
        return CustomTree.of(presented(all), c -> c.id, c -> c.parentId);
    }

    // The parent has the same kind; a category is never under itself
    @Override
    protected void validate(FinancialCategory entity, FinancialCategory existing) {
        entity.isSystem = existing != null && existing.isSystem;
        if (entity.parentId == null) {
            return;
        }
        FinancialCategory parent = em().find(FinancialCategory.class, entity.parentId);
        if (parent == null) {
            throw CustomProblem.validation("parentId", "Categoria pai não encontrada.");
        }
        if (!parent.kind.equals(entity.kind)) {
            throw CustomProblem.validation("parentId", "A categoria pai deve ser do mesmo tipo.");
        }
        CustomTree.checkNoCycle(entity.id, entity.parentId, id -> {
            FinancialCategory each = em().find(FinancialCategory.class, id);
            return each == null ? null : each.parentId;
        }, Integer.MAX_VALUE);
    }

    @Override
    protected void beforeDelete(FinancialCategory existing) {
        if (existing.isSystem) {
            throw CustomProblem.conflict("system_record", "As categorias padrão não podem ser excluídas.");
        }
    }
}
