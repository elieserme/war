package net.decisao.sales;

import java.math.BigDecimal;
import java.math.RoundingMode;
import java.util.ArrayList;
import java.util.List;
import java.util.UUID;

import io.quarkus.runtime.annotations.RegisterForReflection;
import jakarta.persistence.EntityManager;
import net.decisao.auth.Company;
import net.decisao.partner.Partner;
import net.decisao.payment.PaymentMethod;
import net.decisao.store.Store;

/**
 * The data of a printed sale (04 §8): company, store, customer, items, payments and the
 * total in words, ready for the layout.
 */
public final class SalesPrint {

    @RegisterForReflection
    public record Party(String name, String document, String email, String phone, String address) {
    }

    @RegisterForReflection
    public record Payment(String method, BigDecimal amount, Short installments, BigDecimal receivedAmount) {
    }

    @RegisterForReflection
    public record Document(Party company, Party store, Party customer, SalesOrder order, List<Payment> payments,
            String totalInWords) {
    }

    private SalesPrint() {
    }

    static Document of(EntityManager em, String companyId, SalesOrder order) {
        Party companyParty = company(em, companyId);
        Party storeParty = store(em, order.storeId);
        Partner partner = order.customerId == null ? null : em.find(Partner.class, order.customerId);
        Party customer = new Party(order.customerName == null ? "Consumidor final" : order.customerName,
                order.customerDocument, partner == null ? null : partner.email,
                partner == null ? null : partner.phone, null);
        List<Payment> payments = new ArrayList<>();
        for (SalesOrderPayment payment : order.payments) {
            PaymentMethod method = em.find(PaymentMethod.class, payment.paymentMethodId);
            payments.add(new Payment(method == null ? null : method.name, payment.amount, payment.installments,
                    payment.receivedAmount));
        }
        return new Document(companyParty, storeParty, customer, order, payments, inWords(order.total));
    }

    public static Party company(EntityManager em, String companyId) {
        Company company = companyId == null ? null : em.find(Company.class, companyId);
        return company == null ? null
                : new Party(company.legalName, company.id, company.email, company.phone, address(company.street,
                        company.number, company.district, company.city, company.state));
    }

    public static Party store(EntityManager em, UUID storeId) {
        Store store = em.find(Store.class, storeId);
        return store == null ? null : new Party(store.getName(), store.getCnpj(), null, null, null);
    }

    private static String address(String street, String number, String district, String city, String state) {
        List<String> parts = new ArrayList<>();
        if (street != null) {
            parts.add(number == null ? street : street + ", " + number);
        }
        if (district != null) {
            parts.add(district);
        }
        if (city != null) {
            parts.add(state == null ? city : city + "/" + state);
        }
        return parts.isEmpty() ? null : String.join(" — ", parts);
    }

    private static final String[] UNITS = { "zero", "um", "dois", "três", "quatro", "cinco", "seis", "sete", "oito",
            "nove", "dez", "onze", "doze", "treze", "quatorze", "quinze", "dezesseis", "dezessete", "dezoito",
            "dezenove" };
    private static final String[] TENS = { "", "", "vinte", "trinta", "quarenta", "cinquenta", "sessenta", "setenta",
            "oitenta", "noventa" };
    private static final String[] HUNDREDS = { "", "cento", "duzentos", "trezentos", "quatrocentos", "quinhentos",
            "seiscentos", "setecentos", "oitocentos", "novecentos" };

    // "cento e oitenta reais e trinta e cinco centavos"
    public static String inWords(BigDecimal amount) {
        BigDecimal value = amount.setScale(2, RoundingMode.HALF_UP);
        long reais = value.longValue();
        int centavos = value.remainder(BigDecimal.ONE).movePointRight(2).intValue();
        StringBuilder words = new StringBuilder();
        if (reais > 0 || centavos == 0) {
            words.append(integer(reais)).append(reais == 1 ? " real" : millionsExact(reais) ? " de reais" : " reais");
        }
        if (centavos > 0) {
            if (!words.isEmpty()) {
                words.append(" e ");
            }
            words.append(integer(centavos)).append(centavos == 1 ? " centavo" : " centavos");
        }
        return words.toString();
    }

    // "um milhão de reais", but "um milhão e cem reais"
    private static boolean millionsExact(long value) {
        return value >= 1_000_000 && value % 1_000_000 == 0;
    }

    static String integer(long value) {
        if (value == 0) {
            return UNITS[0];
        }
        String[][] scales = { { "", "" }, { "mil", "mil" }, { "milhão", "milhões" }, { "bilhão", "bilhões" } };
        List<String> groups = new ArrayList<>();
        List<Integer> numbers = new ArrayList<>();
        for (int scale = 0; value > 0; scale++, value /= 1000) {
            int group = (int) (value % 1000);
            numbers.add(0, group);
            if (group == 0) {
                groups.add(0, null);
                continue;
            }
            String text = scale == 1 && group == 1 ? "mil" : hundreds(group)
                    + (scale == 0 ? "" : " " + (group == 1 ? scales[scale][0] : scales[scale][1]));
            groups.add(0, text);
        }
        StringBuilder words = new StringBuilder();
        for (int i = 0; i < groups.size(); i++) {
            if (groups.get(i) == null) {
                continue;
            }
            if (!words.isEmpty()) {
                // "e" before the last group when it is below 100 or a round hundred
                boolean last = groups.subList(i + 1, groups.size()).stream().allMatch(each -> each == null);
                int number = numbers.get(i);
                words.append(last && (number < 100 || number % 100 == 0) ? " e " : ", ");
            }
            words.append(groups.get(i));
        }
        return words.toString();
    }

    private static String hundreds(int value) {
        if (value == 100) {
            return "cem";
        }
        List<String> parts = new ArrayList<>();
        if (value >= 100) {
            parts.add(HUNDREDS[value / 100]);
        }
        int rest = value % 100;
        if (rest >= 20) {
            parts.add(rest % 10 == 0 ? TENS[rest / 10] : TENS[rest / 10] + " e " + UNITS[rest % 10]);
        } else if (rest > 0) {
            parts.add(UNITS[rest]);
        }
        return String.join(" e ", parts);
    }
}
