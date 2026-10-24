package net.decisao.report;

import java.math.BigDecimal;
import java.nio.charset.StandardCharsets;
import java.time.Instant;
import java.time.LocalDate;
import java.time.LocalDateTime;
import java.time.YearMonth;
import java.time.format.DateTimeFormatter;
import java.time.format.DateTimeParseException;
import java.time.temporal.ChronoUnit;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.UUID;

import org.eclipse.microprofile.config.inject.ConfigProperty;
import org.eclipse.microprofile.jwt.JsonWebToken;
import org.eclipse.microprofile.openapi.annotations.Operation;
import org.eclipse.microprofile.openapi.annotations.tags.Tag;

import io.quarkus.logging.Log;
import io.quarkus.runtime.annotations.RegisterForReflection;
import io.quarkus.security.Authenticated;
import io.quarkus.security.identity.SecurityIdentity;
import io.smallrye.common.annotation.RunOnVirtualThread;
import jakarta.inject.Inject;
import jakarta.persistence.EntityManager;
import jakarta.ws.rs.GET;
import jakarta.ws.rs.HeaderParam;
import jakarta.ws.rs.NotFoundException;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.PathParam;
import jakarta.ws.rs.Produces;
import jakarta.ws.rs.core.Context;
import jakarta.ws.rs.core.HttpHeaders;
import jakarta.ws.rs.core.MediaType;
import jakarta.ws.rs.core.MultivaluedMap;
import jakarta.ws.rs.core.Response;
import jakarta.ws.rs.core.UriInfo;
import net.decisao.auth.Company;
import net.decisao.auth.User;
import net.decisao.custom.CustomPermissions;
import net.decisao.custom.CustomProblem;
import net.decisao.finance.Finance;
import net.decisao.storage.Images;

/**
 * Reports (04 §12.2, 02 §17): the catalog of what the user may emit, and each report in
 * JSON, CSV or PDF from the same query.
 */
@Path("/v1/reports")
@Tag(name = "Report (v1)", description = "Reports in JSON, CSV and PDF")
@Authenticated
@RunOnVirtualThread
public class ReportResourceV1 {

    static final String CSV = "text/csv";
    static final String PDF = "application/pdf";
    static final DateTimeFormatter DAY = DateTimeFormatter.ofPattern("dd/MM/yyyy");

    @RegisterForReflection
    public record Entry(String id, String title, String description, String permission, String orientation,
            List<Report.Param> params, List<Report.Column> columns, List<String> formats) {
    }

    @RegisterForReflection
    public record Result(String report, String title, List<String> filters, List<Report.Column> columns,
            List<Map<String, Object>> rows, Map<String, Object> totals, List<String> notes, Instant generatedAt) {
    }

    @Inject
    EntityManager em;

    @Inject
    SecurityIdentity identity;

    @Inject
    JsonWebToken jwt;

    @Inject
    ReportRenderer renderer;

    @Inject
    Images images;

    @ConfigProperty(name = "report.max-rows", defaultValue = "20000")
    int maxRows;

    @Context
    UriInfo uriInfo;

    @GET
    @Produces(MediaType.APPLICATION_JSON)
    @Operation(summary = "Catalog", description = "The reports the user may emit, with their parameters")
    public List<Entry> catalog() {
        return Reports.ALL.stream().filter(report -> report.allowed(identity))
                .map(report -> new Entry(report.id(), report.title(), report.description(), report.permission(),
                        report.landscape() ? "landscape" : "portrait", report.params(), report.columns(),
                        List.of("json", "csv", "pdf")))
                .toList();
    }

    @GET
    @Path("/{id}")
    @Produces({ MediaType.APPLICATION_JSON, CSV, PDF })
    @Operation(summary = "Emit", description = "The report in format=json|csv|pdf (Accept: application/pdf too)")
    public Response emit(@PathParam("id") String id, @HeaderParam(HttpHeaders.ACCEPT) String accept) {
        Report report = Reports.ALL.stream().filter(each -> each.id().equals(id)).findFirst()
                .orElseThrow(NotFoundException::new);
        if (!report.allowed(identity)) {
            throw CustomProblem.forbidden("forbidden", "Permissão necessária: " + report.permission());
        }
        MultivaluedMap<String, String> query = uriInfo.getQueryParameters();
        String format = format(query.getFirst("format"), accept);
        Report.Context context = new Report.Context(em, identity, values(report, query));
        long start = System.nanoTime();
        Report.Data data = report.query(context);
        if (data.rows().size() > maxRows) {
            throw new CustomProblem(422, "report_too_large", "Relatório muito grande", "O relatório passa de "
                    + maxRows + " linhas; restrinja os filtros.");
        }
        List<String> filters = filters(context);
        Response response = switch (format) {
            case "csv" -> download(ReportCsv.of(report, data).getBytes(StandardCharsets.UTF_8), CSV + "; charset=UTF-8",
                    report, context, "csv");
            case "pdf" -> download(renderer.pdf(report, data, header(report, filters)), PDF, report, context, "pdf");
            default -> Response.ok(new Result(report.id(), report.title(), filters, data.columns(), data.rows(),
                    totals(report, data), data.notes(), Instant.now()), MediaType.APPLICATION_JSON).build();
        };
        Log.infof("Report %s (%s): %d rows in %d ms, tenant %s, user %s", report.id(), format, data.rows().size(),
                (System.nanoTime() - start) / 1_000_000, jwt.getClaim("tid"), CustomPermissions.userId(identity));
        return response;
    }

    private static String format(String format, String accept) {
        if (format == null || format.isBlank()) {
            if (accept != null && accept.contains(PDF)) {
                return "pdf";
            }
            return accept != null && accept.contains(CSV) ? "csv" : "json";
        }
        if (!List.of("json", "csv", "pdf").contains(format)) {
            throw CustomProblem.validation("format", "Use json, csv ou pdf.");
        }
        return format;
    }

    /**
     * The parameters by the catalog: defaults, types, allowed values; a period of
     * dateFrom and dateTo of at most 366 days (04 §12.2).
     */
    static Map<String, Object> values(Report report, MultivaluedMap<String, String> query) {
        Map<String, Object> values = new LinkedHashMap<>();
        for (Report.Param param : report.params()) {
            String raw = query.getFirst(param.name());
            if (raw == null || raw.isBlank()) {
                raw = param.defaultValue();
            }
            if (raw == null) {
                if (param.required()) {
                    throw CustomProblem.validation(param.name(), "Obrigatório.");
                }
                continue;
            }
            values.put(param.name(), parse(param, raw.trim()));
        }
        LocalDate from = (LocalDate) values.get("dateFrom");
        LocalDate to = (LocalDate) values.get("dateTo");
        if (from != null && to != null) {
            if (to.isBefore(from)) {
                throw CustomProblem.validation("dateTo", "A data final deve ser depois da inicial.");
            }
            if (ChronoUnit.DAYS.between(from, to) >= Report.MAX_PERIOD_DAYS) {
                throw CustomProblem.validation("dateTo", "O período é de no máximo " + Report.MAX_PERIOD_DAYS
                        + " dias.");
            }
        }
        return values;
    }

    private static Object parse(Report.Param param, String raw) {
        try {
            return switch (param.type()) {
                case Report.P_DATE -> LocalDate.parse(raw);
                case Report.P_MONTH -> YearMonth.parse(raw);
                case Report.P_UUID -> UUID.fromString(raw);
                case Report.P_BOOLEAN -> {
                    if (!"true".equals(raw) && !"false".equals(raw)) {
                        throw new IllegalArgumentException();
                    }
                    yield Boolean.valueOf(raw);
                }
                case Report.P_DECIMAL -> new BigDecimal(raw);
                case Report.P_ENUM -> {
                    if (!param.values().contains(raw)) {
                        throw CustomProblem.validation(param.name(), "Use " + String.join(", ", param.values()) + ".");
                    }
                    yield raw;
                }
                default -> raw;
            };
        } catch (DateTimeParseException | IllegalArgumentException e) {
            throw CustomProblem.validation(param.name(), "Valor inválido.");
        }
    }

    // The period first, then what the report added
    private static List<String> filters(Report.Context context) {
        List<String> filters = new ArrayList<>();
        LocalDate from = context.date("dateFrom");
        LocalDate to = context.date("dateTo");
        if (from != null || to != null) {
            filters.add("Período: " + (from == null ? "…" : DAY.format(from)) + " a "
                    + (to == null ? "…" : DAY.format(to)));
        }
        filters.addAll(context.filters);
        return filters;
    }

    static Map<String, Object> totals(Report report, Report.Data data) {
        Map<String, Object> totals = new LinkedHashMap<>();
        totals.put("count", data.rows().size());
        for (Report.Column column : data.columns()) {
            if (!column.sum()) {
                continue;
            }
            BigDecimal sum = BigDecimal.ZERO;
            for (Map<String, Object> row : data.rows()) {
                if (row.get(column.key()) instanceof Number number) {
                    sum = sum.add(number instanceof BigDecimal decimal ? decimal : BigDecimal.valueOf(number.longValue()));
                }
            }
            totals.put(column.key(), Report.INTEGER.equals(column.type()) ? sum.longValue() : sum);
        }
        return totals;
    }

    private ReportRenderer.Header header(Report report, List<String> filters) {
        Company company = em.find(Company.class, (String) jwt.getClaim("tid"));
        User user = em.find(User.class, CustomPermissions.userId(identity));
        String name = company.tradeName == null || company.tradeName.isBlank() ? company.legalName
                : company.tradeName;
        return new ReportRenderer.Header(name, ReportCsv.cnpj(company.id), images.read(company.logoPath).orElse(null),
                report.title(), String.join(" · ", filters), LocalDateTime.now(Finance.ZONE),
                user == null ? null : user.name);
    }

    // curva-abc-2026-07-01-a-2026-09-30.pdf: the period, the month or the day of emission (02 §17.3)
    private static Response download(byte[] body, String type, Report report, Report.Context context,
            String extension) {
        LocalDate from = context.date("dateFrom");
        LocalDate to = context.date("dateTo");
        YearMonth month = context.month("month");
        String suffix = from != null && to != null ? from + "-a-" + to
                : month != null ? month.toString() : LocalDate.now(Finance.ZONE).toString();
        return Response.ok(body, type)
                .header("Content-Disposition", "attachment; filename=\"" + report.fileName() + "-" + suffix + "."
                        + extension + "\"")
                .header("Cache-Control", "no-store")
                .build();
    }
}
