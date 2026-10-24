package net.decisao.custom;

import java.util.Set;

import net.decisao.auth.Cnpj;

/**
 * Brazilian documents and codes checked by the registers (04 §11.7): CPF, CNPJ, GTIN,
 * UF and CEP. Values are compared without punctuation.
 */
public final class CustomDocuments {

    public static final Set<String> STATES = Set.of("AC", "AL", "AP", "AM", "BA", "CE", "DF", "ES", "GO", "MA",
            "MT", "MS", "MG", "PA", "PB", "PR", "PE", "PI", "RJ", "RN", "RS", "RO", "RR", "SC", "SP", "SE", "TO");

    private CustomDocuments() {
    }

    // 123.456.789-09 -> 12345678909; letters are kept for the alphanumeric CNPJ
    public static String digits(String value) {
        return value == null || value.isBlank() ? null : Cnpj.normalize(value);
    }

    public static boolean isValidCpf(String cpf) {
        if (cpf == null || !cpf.matches("[0-9]{11}") || cpf.chars().distinct().count() == 1) {
            return false;
        }
        return cpfDigit(cpf, 9) == cpf.charAt(9) - '0' && cpfDigit(cpf, 10) == cpf.charAt(10) - '0';
    }

    private static int cpfDigit(String cpf, int length) {
        int sum = 0;
        for (int i = 0; i < length; i++) {
            sum += (cpf.charAt(i) - '0') * (length + 1 - i);
        }
        int rest = sum * 10 % 11;
        return rest == 10 ? 0 : rest;
    }

    // GTIN-8, 12, 13 or 14 with its check digit
    public static boolean isValidGtin(String gtin) {
        if (gtin == null || !gtin.matches("[0-9]{8}|[0-9]{12,14}")) {
            return false;
        }
        int sum = 0;
        for (int i = gtin.length() - 2, weight = 3; i >= 0; i--, weight = 4 - weight) {
            sum += (gtin.charAt(i) - '0') * weight;
        }
        return (10 - sum % 10) % 10 == gtin.charAt(gtin.length() - 1) - '0';
    }

    public static boolean isValidState(String state) {
        return state != null && STATES.contains(state);
    }

    public static boolean isValidZipCode(String zipCode) {
        return zipCode != null && zipCode.matches("[0-9]{8}");
    }
}
