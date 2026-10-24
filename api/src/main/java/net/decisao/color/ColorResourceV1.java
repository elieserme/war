package net.decisao.color;

import org.eclipse.microprofile.openapi.annotations.tags.Tag;

import jakarta.ws.rs.Path;
import net.decisao.custom.CustomBaseResource;

@Path("/v1/colors")
@Tag(name = "Color (v1)", description = "Color endpoints")
public class ColorResourceV1 extends CustomBaseResource<Color> {

    public ColorResourceV1() {
        super(Color.class, "colors");
    }

}
