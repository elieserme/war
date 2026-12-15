using System.Text;

namespace Decisao.Api.Common.Http;

/// <summary>The CSV of the API (04 §1, §12.2): ";" separated, UTF-8 with BOM, CRLF</summary>
public static class Csv
{
    public const string ContentType = "text/csv; charset=utf-8";

    public static StringBuilder Start() => new("﻿");

    /// <summary>
    /// Neutralizes spreadsheet formula injection (leading =, +, -, @, \t, \r) while leaving plain
    /// signed numbers (e.g. "-123,45") untouched (API-16)
    /// </summary>
    public static string Safe(string v)
    {
        if (v.Length == 0)
        {
            return v;
        }
        return v[0] switch
        {
            '=' or '@' or '\t' or '\r' => "'" + v,
            '+' or '-' when !PlainSignedNumber(v) => "'" + v,
            _ => v,
        };
    }

    private static bool PlainSignedNumber(string s)
    {
        if (s.Length < 2)
        {
            return false;
        }
        var digits = false;
        for (var i = 1; i < s.Length; i++)
        {
            var c = s[i];
            if (char.IsAsciiDigit(c))
            {
                digits = true;
            }
            else if (!(c is ',' or '.' || (c == '%' && i == s.Length - 1)))
            {
                return false;
            }
        }
        return digits;
    }

    /// <summary>One line: each cell neutralized and quoted when it has a separator, a quote or a line break</summary>
    public static void Line(StringBuilder to, IEnumerable<string> values)
    {
        var first = true;
        foreach (var value in values)
        {
            var v = Safe(value);
            if (v.IndexOfAny([';', '"', '\n', '\r']) >= 0)
            {
                v = "\"" + v.Replace("\"", "\"\"") + "\"";
            }
            if (!first)
            {
                to.Append(';');
            }
            to.Append(v);
            first = false;
        }
        to.Append("\r\n");
    }
}
