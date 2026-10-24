package net.decisao.report;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.io.IOException;
import java.math.BigDecimal;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.time.Instant;
import java.time.LocalDate;
import java.time.LocalDateTime;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.TreeSet;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import java.util.stream.Collectors;

import org.junit.jupiter.api.Test;

import io.quarkus.test.junit.QuarkusTest;
import jakarta.inject.Inject;

// Every report of the catalog: its template matches its columns and renders, with rows and without (02 §17.4)
@QuarkusTest
class ReportTemplatesTest {

    static final Pattern FIELD = Pattern.compile("<field name=\"([^\"]+)\"");
    static final Pattern TOTAL = Pattern.compile("<variable name=\"TOTAL_([^\"]+)\"");

    @Inject
    ReportRenderer renderer;

    @Test
    void eachTemplateHasAFieldForEachColumn() throws IOException {
        for (Report report : Reports.ALL) {
            String jrxml = Files.readString(Path.of("src/main/jasperreports", report.id() + ".jrxml"));
            Set<String> keys = report.columns().stream().map(Report.Column::key).collect(Collectors.toCollection(TreeSet::new));
            if (report.grouped()) {
                keys.add("group");
            }
            assertEquals(keys, all(FIELD, jrxml), report.id() + ": the fields of the template");
            assertEquals(report.columns().stream().filter(Report.Column::sum).map(Report.Column::key)
                    .collect(Collectors.toCollection(TreeSet::new)), all(TOTAL, jrxml), report.id() + ": the totals");
            assertEquals(report.landscape(), jrxml.contains("orientation=\"Landscape\""), report.id());
        }
    }

    @Test
    void eachReportRendersWithRowsAndWithout() {
        ReportRenderer.Header header = new ReportRenderer.Header("Loja Exemplo", "12.345.678/0001-95", null,
                "Exemplo", "Período: 01/07/2026 a 30/09/2026", LocalDateTime.now(), "Maria Souza");
        for (Report report : Reports.ALL) {
            List<Map<String, Object>> rows = new ArrayList<>();
            for (int i = 0; i < 60; i++) {
                rows.add(sample(report, i));
            }
            for (Report.Data data : List.of(new Report.Data(report.columns(), rows, List.of("Nota de exemplo")),
                    new Report.Data(report.columns(), List.of()))) {
                byte[] pdf = renderer.pdf(report, data, header);
                assertTrue(new String(pdf, 0, 5, StandardCharsets.US_ASCII).equals("%PDF-"), report.id());
            }
        }
    }

    private static Set<String> all(Pattern pattern, String text) {
        Set<String> found = new TreeSet<>();
        Matcher matcher = pattern.matcher(text);
        while (matcher.find()) {
            found.add(matcher.group(1));
        }
        return found;
    }

    private static Map<String, Object> sample(Report report, int i) {
        Map<String, Object> row = Report.row("group", "Grupo " + i / 20);
        for (Report.Column column : report.columns()) {
            row.put(column.key(), switch (column.type()) {
                case Report.MONEY -> new BigDecimal("1234.5").add(BigDecimal.valueOf(i));
                case Report.QUANTITY -> new BigDecimal("12.5");
                case Report.PERCENT -> new BigDecimal("33.33");
                case Report.INTEGER -> (long) i;
                case Report.DATE -> LocalDate.of(2026, 7, 1).plusDays(i);
                case Report.DATETIME -> Instant.parse("2026-07-01T12:00:00Z");
                default -> "Texto com acentuação " + i;
            });
        }
        return row;
    }
}
