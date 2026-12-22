using System.Text;

namespace Decisao.Api.Commercial;

/// <summary>An amount in words: "cento e oitenta reais e trinta e cinco centavos"</summary>
public static class InWords
{
    private static readonly string[] Units = ["zero", "um", "dois", "três", "quatro", "cinco", "seis", "sete", "oito", "nove", "dez",
        "onze", "doze", "treze", "quatorze", "quinze", "dezesseis", "dezessete", "dezoito", "dezenove"];

    private static readonly string[] Tens = ["", "", "vinte", "trinta", "quarenta", "cinquenta", "sessenta", "setenta", "oitenta", "noventa"];

    private static readonly string[] Hundreds = ["", "cento", "duzentos", "trezentos", "quatrocentos", "quinhentos", "seiscentos",
        "setecentos", "oitocentos", "novecentos"];

    private static readonly (string One, string Many)[] Scales = [("", ""), ("mil", "mil"), ("milhão", "milhões"), ("bilhão", "bilhões"),
        ("trilhão", "trilhões"), ("quatrilhão", "quatrilhões"), ("quintilhão", "quintilhões")];

    /// <summary>Spells out the amount for a Portuguese-language document.</summary>
    public static string Of(decimal amount)
    {
        var value = Math.Round(amount, 2, MidpointRounding.AwayFromZero);
        var reais = (long)decimal.Truncate(value);
        var centavos = (long)((value - decimal.Truncate(value)) * 100);
        var words = new StringBuilder();
        if (reais > 0 || centavos == 0)
        {
            words.Append(Integer(reais));
            // "um milhão de reais", but "um milhão e cem reais"
            words.Append(reais == 1 ? " real" : reais >= 1_000_000 && reais % 1_000_000 == 0 ? " de reais" : " reais");
        }
        if (centavos > 0)
        {
            if (words.Length > 0)
            {
                words.Append(" e ");
            }
            words.Append(Integer(centavos)).Append(centavos == 1 ? " centavo" : " centavos");
        }
        return words.ToString();
    }

    /// <summary>
    /// The number in words, up to the quintillions (all of a long; API-24). A negative number is
    /// its absolute value preceded by "menos".
    /// </summary>
    public static string Integer(long value)
    {
        if (value == 0)
        {
            return Units[0];
        }
        if (value < 0)
        {
            // long.MinValue has no positive counterpart; never an amount
            return value == long.MinValue ? value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "menos " + Integer(-value);
        }
        var groups = new List<string?>();
        var numbers = new List<long>();
        for (var scale = 0; value > 0; scale++)
        {
            var group = value % 1000;
            numbers.Insert(0, group);
            string? text = group switch
            {
                0 => null,
                1 when scale == 1 => "mil",
                _ => HundredsOf(group) + (scale > 0 ? " " + (group == 1 ? Scales[scale].One : Scales[scale].Many) : ""),
            };
            groups.Insert(0, text);
            value /= 1000;
        }
        var words = new StringBuilder();
        for (var i = 0; i < groups.Count; i++)
        {
            if (groups[i] is not { } group)
            {
                continue;
            }
            if (words.Length > 0)
            {
                // "e" before the last group when it is below 100 or a round hundred
                var last = groups.Skip(i + 1).All(g => g is null);
                words.Append(last && (numbers[i] < 100 || numbers[i] % 100 == 0) ? " e " : ", ");
            }
            words.Append(group);
        }
        return words.ToString();
    }

    /// <summary>Renders one three-digit group with Portuguese number agreement.</summary>
    private static string HundredsOf(long value)
    {
        if (value == 100)
        {
            return "cem";
        }
        var parts = new List<string>();
        if (value >= 100)
        {
            parts.Add(Hundreds[value / 100]);
        }
        var rest = value % 100;
        if (rest >= 20 && rest % 10 == 0)
        {
            parts.Add(Tens[rest / 10]);
        }
        else if (rest >= 20)
        {
            parts.Add($"{Tens[rest / 10]} e {Units[rest % 10]}");
        }
        else if (rest > 0)
        {
            parts.Add(Units[rest]);
        }
        return string.Join(" e ", parts);
    }
}
