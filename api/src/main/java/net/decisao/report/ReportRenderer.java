package net.decisao.report;

import java.io.ByteArrayOutputStream;
import java.time.Instant;
import java.time.LocalDateTime;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.TimeZone;
import java.util.concurrent.Semaphore;
import java.util.concurrent.TimeUnit;

import org.eclipse.microprofile.config.inject.ConfigProperty;

import io.quarkiverse.jasperreports.repository.ReadOnlyStreamingService;
import jakarta.annotation.PostConstruct;
import jakarta.enterprise.context.ApplicationScoped;
import jakarta.inject.Inject;
import net.decisao.custom.CustomProblem;
import net.decisao.finance.Finance;
import net.sf.jasperreports.engine.JRException;
import net.sf.jasperreports.engine.JRParameter;
import net.sf.jasperreports.engine.JasperFillManager;
import net.sf.jasperreports.engine.JasperPrint;
import net.sf.jasperreports.engine.data.JRMapCollectionDataSource;
import net.sf.jasperreports.export.SimpleExporterInput;
import net.sf.jasperreports.export.SimpleOutputStreamExporterOutput;
import net.sf.jasperreports.pdf.JRPdfExporter;
import net.sf.jasperreports.pdf.SimplePdfExporterConfiguration;

/**
 * The PDF of a report (02 §17): the compiled template {id}.jasper filled with the rows of
 * the query as maps (never a JDBC connection) and the common parameters. At most
 * REPORT_MAX_CONCURRENT at once; the others wait up to REPORT_TIMEOUT_SECONDS.
 */
@ApplicationScoped
public class ReportRenderer {

    static final Locale PT_BR = Locale.of("pt", "BR");

    /**
     * The common parameters of 02 §17.2: what the header and the footer show.
     */
    public record Header(String companyName, String companyCnpj, byte[] companyLogo, String title, String filters,
            LocalDateTime generatedAt, String generatedBy) {
    }

    @Inject
    ReadOnlyStreamingService repository;

    @ConfigProperty(name = "report.max-concurrent", defaultValue = "4")
    int maxConcurrent;

    @ConfigProperty(name = "report.timeout-seconds", defaultValue = "60")
    int timeoutSeconds;

    Semaphore permits;

    @PostConstruct
    void init() {
        permits = new Semaphore(maxConcurrent, true);
    }

    public byte[] pdf(Report report, Report.Data data, Header header) {
        try {
            if (!permits.tryAcquire(timeoutSeconds, TimeUnit.SECONDS)) {
                throw new CustomProblem(503, "service_unavailable", "Serviço indisponível",
                        "Muitos relatórios sendo gerados; tente de novo em instantes.");
            }
        } catch (InterruptedException e) {
            Thread.currentThread().interrupt();
            throw new IllegalStateException(e);
        }
        try {
            JasperPrint print = JasperFillManager.getInstance(repository.getContext())
                    .fillFromRepo(report.id() + ".jasper", parameters(report, data, header),
                            new JRMapCollectionDataSource(rows(data)));
            ByteArrayOutputStream out = new ByteArrayOutputStream();
            JRPdfExporter exporter = new JRPdfExporter(repository.getContext());
            exporter.setExporterInput(new SimpleExporterInput(print));
            exporter.setExporterOutput(new SimpleOutputStreamExporterOutput(out));
            SimplePdfExporterConfiguration configuration = new SimplePdfExporterConfiguration();
            configuration.setMetadataTitle(header.title());
            configuration.setMetadataAuthor(header.companyName());
            configuration.setMetadataCreator("ERP");
            exporter.setConfiguration(configuration);
            exporter.exportReport();
            return out.toByteArray();
        } catch (JRException e) {
            throw new IllegalStateException("Report " + report.id() + " failed", e);
        } finally {
            permits.release();
        }
    }

    static Map<String, Object> parameters(Report report, Report.Data data, Header header) {
        Map<String, Object> parameters = new HashMap<>();
        parameters.put("COMPANY_NAME", header.companyName());
        parameters.put("COMPANY_CNPJ", header.companyCnpj());
        if (header.companyLogo() != null) {
            parameters.put("COMPANY_LOGO", header.companyLogo());
        }
        parameters.put("REPORT_TITLE", header.title());
        parameters.put("FILTERS_TEXT", header.filters());
        parameters.put("GENERATED_AT", header.generatedAt());
        parameters.put("GENERATED_BY", header.generatedBy());
        parameters.put("NOTES_TEXT", data.notes().isEmpty() ? null : String.join("\n", data.notes()));
        // The columns of the template the user does not see (costs without products.view_cost)
        Set<String> hidden = new HashSet<>();
        report.columns().forEach(column -> hidden.add(column.key()));
        data.columns().forEach(column -> hidden.remove(column.key()));
        parameters.put("HIDDEN", hidden);
        parameters.put(JRParameter.REPORT_LOCALE, PT_BR);
        parameters.put(JRParameter.REPORT_TIME_ZONE, TimeZone.getTimeZone(Finance.ZONE));
        return parameters;
    }

    // Instants in the company's zone; booleans in words
    static List<Map<String, ?>> rows(Report.Data data) {
        List<Map<String, ?>> rows = new ArrayList<>(data.rows().size());
        for (Map<String, Object> row : data.rows()) {
            Map<String, Object> copy = new LinkedHashMap<>();
            row.forEach((key, value) -> copy.put(key, switch (value) {
                case Instant instant -> LocalDateTime.ofInstant(instant, Finance.ZONE);
                case Boolean flag -> flag ? "Sim" : "Não";
                case null -> null;
                default -> value;
            }));
            rows.add(copy);
        }
        return rows;
    }
}
