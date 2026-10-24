package net.decisao.finance;

import java.util.List;

import org.eclipse.microprofile.openapi.annotations.tags.Tag;

import jakarta.ws.rs.Path;
import net.decisao.custom.CustomBaseResource;

@Path("/v1/cost-centers")
@Tag(name = "Cost center (v1)", description = "Cost centers")
public class CostCenterResourceV1 extends CustomBaseResource<CostCenter> {

    public CostCenterResourceV1() {
        super(CostCenter.class, "cost_centers");
    }

    @Override
    protected List<String> searchFields() {
        return List.of("code", "name");
    }
}
