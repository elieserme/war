package net.decisao.custom;

import java.util.List;
import java.util.Map;

/**
 * A failure answered as application/problem+json (02 §8.2) by CustomProblemMapper.
 *
 * code is the stable identifier clients switch on; detail is for people.
 */
public class CustomProblem extends RuntimeException {

    private final int status;
    private final String code;
    private final String title;
    private final transient Map<String, List<String>> errors;

    public CustomProblem(int status, String code, String title, String detail) {
        this(status, code, title, detail, null);
    }

    public CustomProblem(int status, String code, String title, String detail, Map<String, List<String>> errors) {
        super(detail);
        this.status = status;
        this.code = code;
        this.title = title;
        this.errors = errors;
    }

    public int status() {
        return status;
    }

    public String code() {
        return code;
    }

    public String title() {
        return title;
    }

    public Map<String, List<String>> errors() {
        return errors;
    }

    public static CustomProblem validation(Map<String, List<String>> errors) {
        return new CustomProblem(422, "validation_error", "Dados inválidos",
                "Um ou mais campos são inválidos.", errors);
    }

    public static CustomProblem validation(String field, String message) {
        return validation(Map.of(field, List.of(message)));
    }

    public static CustomProblem unauthorized(String code, String detail) {
        return new CustomProblem(401, code, "Não autenticado", detail);
    }

    public static CustomProblem forbidden(String code, String detail) {
        return new CustomProblem(403, code, "Acesso negado", detail);
    }

    public static CustomProblem notFound() {
        return new CustomProblem(404, "not_found", "Não encontrado", "Registro não encontrado.");
    }

    public static CustomProblem conflict(String code, String detail) {
        return new CustomProblem(409, code, "Conflito", detail);
    }
}
