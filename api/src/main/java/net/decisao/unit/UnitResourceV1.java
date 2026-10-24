package net.decisao.unit;

import java.util.List;

import org.eclipse.microprofile.openapi.annotations.tags.Tag;

import jakarta.ws.rs.Path;
import net.decisao.custom.CustomBaseResource;

@Path("/v1/units")
@Tag(name = "Unit (v1)", description = "Units of measure")
public class UnitResourceV1 extends CustomBaseResource<Unit> {

    public UnitResourceV1() {
        super(Unit.class, "units");
    }

    @Override
    protected List<String> searchFields() {
        return List.of("code", "description");
    }
}
