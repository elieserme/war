package net.decisao.report;

import java.math.BigDecimal;
import java.text.DecimalFormat;
import java.text.DecimalFormatSymbols;
import java.time.Instant;
import java.time.LocalDate;
import java.time.LocalDateTime;
import java.time.format.DateTimeFormatter;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;

import net.decisao.finance.Finance;

/**
 * The CSV of a report (04 §12.2): ";" separated, UTF-8 with BOM, numbers with a decimal
 * comma and dates as dd/MM/yyyy, as a spreadsheet in pt-BR opens them.
 */
final class ReportCsv {

    static final DateTimeFormatter DAY = DateTimeFormatter.ofPattern("dd/MM/yyyy");
    static final DateTimeFormatter MINUTE = DateTimeFormatter.ofPattern("dd/MM/yyyy HH:mm");

    private ReportCsv() {
    }

    static String of(Report report, Report.Data data) {
        StringBuilder csv = new StringBuilder("﻿");
        List<String> header = new ArrayList<>();
        if (report.grouped()) {
            header.add(report.groupLabel());
        }
        data.columns().forEach(column -> header.add(column.label()));
        line(csv, header);
        for (Map<String, Object> row : data.rows()) {
            List<String> values = new ArrayList<>();
            if (report.grouped()) {
                values.add(text(row.get("group")));
            }
            data.columns().forEach(column -> values.add(text(row.get(column.key()))));
            line(csv, values);
        }
        return csv.toString();
    }

    private static void line(StringBuilder csv, List<String> values) {
        for (int i = 0; i < values.size(); i++) {
            if (i > 0) {
                csv.append(';');
            }
            String value = values.get(i);
            if (value.contains(";") || value.contains("\"") || value.contains("\n")) {
                value = '"' + value.replace("\"", "\"\"") + '"';
            }
            csv.append(value);
        }
        csv.append("\r\n");
    }

    static String text(Object value) {
        return switch (value) {
            case null -> "";
            case BigDecimal decimal -> decimal.toPlainString().replace('.', ',');
            case LocalDate date -> DAY.format(date);
            case Instant instant -> MINUTE.format(LocalDateTime.ofInstant(instant, Finance.ZONE));
            case LocalDateTime time -> MINUTE.format(time);
            case Boolean flag -> flag ? "Sim" : "Não";
            default -> value.toString();
        };
    }

    // R$ 1.234,56, for the lines of text of the reports
    static String money(BigDecimal value) {
        return "R$ " + new DecimalFormat("#,##0.00", DecimalFormatSymbols.getInstance(ReportRenderer.PT_BR))
                .format(value);
    }

    // 12.345.678/0001-95 (also the alphanumeric CNPJ)
    static String cnpj(String cnpj) {
        if (cnpj == null || cnpj.length() != 14) {
            return cnpj;
        }
        return cnpj.substring(0, 2) + "." + cnpj.substring(2, 5) + "." + cnpj.substring(5, 8) + "/"
                + cnpj.substring(8, 12) + "-" + cnpj.substring(12);
    }
}
