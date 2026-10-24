package net.decisao.custom;

import java.time.LocalDate;
import java.time.format.DateTimeParseException;

import jakarta.ws.rs.BadRequestException;
import jakarta.ws.rs.core.MultivaluedMap;

public final class CustomDates {

    private CustomDates() {
    }

    // An optional date filter (yyyy-mm-dd) of the query; 400 when it does not parse
    public static LocalDate date(MultivaluedMap<String, String> params, String name) {
        String value = params.getFirst(name);
        try {
            return value == null || value.isBlank() ? null : LocalDate.parse(value);
        } catch (DateTimeParseException e) {
            throw new BadRequestException("Valor inválido no filtro '" + name + "'.");
        }
    }
}
