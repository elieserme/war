using System.Data.Common;
using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Decisao.Desktop.Core.Data;

/// <summary>
/// The text as a search compares it: lowercase and without accents, so "joao" finds "João" and
/// "acao" finds "AÇÃO". The LIKE of SQLite only ignores the case of the ASCII letters. In the SQL
/// of the screens it is the function fold(text), put on each connection as it opens; the text
/// typed goes through <see cref="Text"/> before it becomes the pattern.
/// </summary>
public sealed class Fold : DbConnectionInterceptor
{
    public static readonly Fold Function = new();

    public static string Text(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return "";
        var plain = true;
        foreach (var c in text)
        {
            if (c >= 0x80 || c is >= 'A' and <= 'Z')
            {
                plain = false;
                break;
            }
        }
        if (plain)
            return text;
        var folded = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                folded.Append(char.ToLowerInvariant(c));
        }
        return folded.ToString().Normalize(NormalizationForm.FormC);
    }

    static void Register(DbConnection connection)
    {
        if (connection is SqliteConnection sqlite)
            sqlite.CreateFunction("fold", (string? text) => Text(text), isDeterministic: true);
    }

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData) => Register(connection);

    public override Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Register(connection);
        return Task.CompletedTask;
    }
}
