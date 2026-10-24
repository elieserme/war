package net.decisao.auth;

import java.util.Locale;

/**
 * CNPJ, numeric or alphanumeric (from July 2026): 12 characters [0-9A-Z] and 2 check
 * digits, each character worth its ASCII code minus 48 in the modulo 11 calculation.
 */
public final class Cnpj {

    private Cnpj() {
    }

    // 12.ABC.345/01DE-35 -> 12ABC34501DE35
    public static String normalize(String cnpj) {
        return cnpj == null ? null : cnpj.replaceAll("[^0-9A-Za-z]", "").toUpperCase(Locale.ROOT);
    }

    public static boolean isValid(String cnpj) {
        if (cnpj == null || !cnpj.matches("[0-9A-Z]{12}[0-9]{2}") || cnpj.chars().distinct().count() == 1) {
            return false;
        }
        return checkDigit(cnpj, 12) == cnpj.charAt(12) - '0' && checkDigit(cnpj, 13) == cnpj.charAt(13) - '0';
    }

    private static int checkDigit(String cnpj, int length) {
        int sum = 0;
        int weight = length - 7;
        for (int i = 0; i < length; i++) {
            sum += (cnpj.charAt(i) - '0') * weight;
            weight = weight == 2 ? 9 : weight - 1;
        }
        int rest = sum % 11;
        return rest < 2 ? 0 : 11 - rest;
    }
}
