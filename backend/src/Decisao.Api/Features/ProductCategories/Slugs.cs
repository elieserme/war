using System.Text;

namespace Decisao.Api.Features.ProductCategories;

public static class Slugs
{
    /// <summary>The letters without accents and the digits of the text, in groups joined by '-'</summary>
    public static string Of(string text)
    {
        var plain = new StringBuilder();
        foreach (var c in text.ToLowerInvariant())
        {
            plain.Append(c switch
            {
                'á' or 'à' or 'â' or 'ã' or 'ä' or 'å' => 'a',
                'é' or 'è' or 'ê' or 'ë' => 'e',
                'í' or 'ì' or 'î' or 'ï' => 'i',
                'ó' or 'ò' or 'ô' or 'õ' or 'ö' => 'o',
                'ú' or 'ù' or 'û' or 'ü' => 'u',
                'ç' => 'c',
                'ñ' => 'n',
                'ý' or 'ÿ' => 'y',
                _ => c,
            });
        }
        var parts = plain.ToString().Split(c => !(c is >= 'a' and <= 'z' or >= '0' and <= '9'));
        return string.Join('-', parts);
    }

    private static string[] Split(this string text, Func<char, bool> separator)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        foreach (var c in text)
        {
            if (separator(c))
            {
                if (current.Length > 0)
                {
                    parts.Add(current.ToString());
                    current.Clear();
                }
                continue;
            }
            current.Append(c);
        }
        if (current.Length > 0)
        {
            parts.Add(current.ToString());
        }
        return [.. parts];
    }
}
