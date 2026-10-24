package net.decisao.report;

import java.math.BigDecimal;
import java.time.Instant;
import java.time.LocalDate;
import java.time.YearMonth;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.UUID;

import io.quarkus.runtime.annotations.RegisterForReflection;
import io.quarkus.security.identity.SecurityIdentity;
import jakarta.persistence.EntityManager;
import net.decisao.custom.CustomPermissions;
import net.decisao.custom.CustomProblem;
import net.decisao.finance.Finance;

/**
 * A report of 04 §12.2: its catalog entry (parameters, columns, orientation of the PDF)
 * and the query that the three formats share (02 §17.1). The template is
 * src/main/jasperreports/{id}.jrxml, with a field for each column.
 */
public abstract class Report {

    public static final String TEXT = "text";
    public static final String MONEY = "money";
    public static final String QUANTITY = "quantity";
    public static final String PERCENT = "percent";
    public static final String INTEGER = "integer";
    public static final String DATE = "date";
    public static final String DATETIME = "datetime";

    // The parameter types of the catalog
    public static final String P_DATE = "date";
    public static final String P_MONTH = "month";
    public static final String P_UUID = "uuid";
    public static final String P_ENUM = "enum";
    public static final String P_BOOLEAN = "boolean";
    public static final String P_DECIMAL = "decimal";

    // The period of dateFrom and dateTo (04 §12.2)
    static final int MAX_PERIOD_DAYS = 366;

    @RegisterForReflection
    public record Param(String name, String label, String type, boolean required, String defaultValue,
            List<String> values) {

        static Param of(String name, String label, String type) {
            return new Param(name, label, type, false, null, null);
        }

        static Param required(String name, String label, String type) {
            return new Param(name, label, type, true, null, null);
        }

        static Param choice(String name, String label, String defaultValue, String... values) {
            return new Param(name, label, P_ENUM, false, defaultValue, List.of(values));
        }

        static Param flag(String name, String label, boolean defaultValue) {
            return new Param(name, label, P_BOOLEAN, false, String.valueOf(defaultValue), null);
        }

        static Param decimal(String name, String label, String defaultValue) {
            return new Param(name, label, P_DECIMAL, false, defaultValue, null);
        }
    }

    /**
     * A column of the rows: key of the map and field of the template, label for the CSV and
     * the screens, type for the formatting, and whether it is summed (by group and in the
     * total).
     */
    @RegisterForReflection
    public record Column(String key, String label, String type, boolean sum) {

        static Column text(String key, String label) {
            return new Column(key, label, TEXT, false);
        }

        static Column money(String key, String label) {
            return new Column(key, label, MONEY, true);
        }

        static Column of(String key, String label, String type) {
            return new Column(key, label, type, false);
        }

        static Column summed(String key, String label, String type) {
            return new Column(key, label, type, true);
        }
    }

    /**
     * The result: the visible columns (a subset of the report's, without the cost columns
     * when the user cannot see them), the rows (with the key "group" when grouped), and
     * the lines printed after the totals.
     */
    public record Data(List<Column> columns, List<Map<String, Object>> rows, List<String> notes) {

        Data(List<Column> columns, List<Map<String, Object>> rows) {
            this(columns, rows, List.of());
        }
    }

    // The validated parameters, the user and the filters as text (02 §17.2)
    public static final class Context {

        final EntityManager em;
        final SecurityIdentity identity;
        final Map<String, Object> values;
        final List<String> filters = new ArrayList<>();

        Context(EntityManager em, SecurityIdentity identity, Map<String, Object> values) {
            this.em = em;
            this.identity = identity;
            this.values = values;
        }

        public EntityManager em() {
            return em;
        }

        public boolean can(String permission) {
            return identity.hasRole(permission);
        }

        public UUID userId() {
            return CustomPermissions.userId(identity);
        }

        public LocalDate date(String name) {
            return (LocalDate) values.get(name);
        }

        // dateFrom and dateTo as instants, in the company's zone: [start of dateFrom, start of the day after dateTo)
        public Instant start() {
            return date("dateFrom").atStartOfDay(Finance.ZONE).toInstant();
        }

        public Instant end() {
            return date("dateTo").plusDays(1).atStartOfDay(Finance.ZONE).toInstant();
        }

        public YearMonth month(String name) {
            return (YearMonth) values.get(name);
        }

        public UUID uuid(String name) {
            return (UUID) values.get(name);
        }

        public String string(String name) {
            return (String) values.get(name);
        }

        public boolean flag(String name) {
            return Boolean.TRUE.equals(values.get(name));
        }

        public BigDecimal decimal(String name) {
            return (BigDecimal) values.get(name);
        }

        // A filter shown in the PDF header, when it has a value
        public void filter(String label, Object value) {
            if (value != null && !value.toString().isBlank()) {
                filters.add(label + ": " + value);
            }
        }

        // The name of the row in the parameter, for the filters; 422 when it does not exist
        public String nameOf(Class<?> type, String param, String field) {
            UUID id = uuid(param);
            if (id == null) {
                return null;
            }
            List<String> names = em.createQuery("select " + field + " from " + type.getSimpleName() + " where id = :id",
                    String.class).setParameter("id", id).getResultList();
            if (names.isEmpty()) {
                throw CustomProblem.validation(param, "Registro não encontrado.");
            }
            return names.get(0);
        }
    }

    private final String id;
    private final String title;
    private final String description;
    private final String fileName;
    private final String permission;
    private final boolean landscape;
    private final List<Param> params;
    private final List<Column> columns;

    protected Report(String id, String title, String description, String fileName, String permission,
            boolean landscape, List<Column> columns, Param... params) {
        this.id = id;
        this.title = title;
        this.description = description;
        this.fileName = fileName;
        this.permission = permission;
        this.landscape = landscape;
        this.columns = columns;
        this.params = Arrays.asList(params);
    }

    public String id() {
        return id;
    }

    public String title() {
        return title;
    }

    public String description() {
        return description;
    }

    // Name of the downloaded file, without the period (02 §17.3)
    public String fileName() {
        return fileName;
    }

    // Who may emit it; null when the report decides by itself (cash-session)
    public String permission() {
        return permission;
    }

    public boolean landscape() {
        return landscape;
    }

    public List<Param> params() {
        return params;
    }

    public List<Column> columns() {
        return columns;
    }

    // Whether the rows carry the key "group" (a header and subtotals in the PDF)
    public boolean grouped() {
        return false;
    }

    public String groupLabel() {
        return "Grupo";
    }

    // Whether the user may emit it, for the catalog
    public boolean allowed(SecurityIdentity identity) {
        return identity.hasRole(permission);
    }

    public abstract Data query(Context context);

    // The columns without the ones of the given keys
    protected List<Column> without(Set<String> keys) {
        return columns.stream().filter(column -> !keys.contains(column.key())).toList();
    }

    protected static Map<String, Object> row(Object... keysAndValues) {
        Map<String, Object> row = new LinkedHashMap<>();
        for (int i = 0; i < keysAndValues.length; i += 2) {
            row.put((String) keysAndValues[i], keysAndValues[i + 1]);
        }
        return row;
    }
}
