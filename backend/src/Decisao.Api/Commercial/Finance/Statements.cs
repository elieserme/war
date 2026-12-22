using System.Globalization;
using System.Text.RegularExpressions;
using Decisao.Domain.Commercial;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal sealed partial class FinanceService
{
    /// <summary>Validates the date range used by account statements.</summary>
    internal (DateOnly From, DateOnly To) Period()
    {
        var start = FinanceDate("dateFrom") ?? new DateOnly(Today.Year, Today.Month, 1);
        var end = FinanceDate("dateTo") ?? start.AddDays(DateTime.DaysInMonth(start.Year, start.Month) - start.Day);
        if (start > end) throw Invalid("dateFrom");
        return (start, end);
    }

    /// <summary>Returns the selected account's postings and balances for the period.</summary>
    internal async Task<IResult> Statement(Guid id)
    {
        Require("financial_accounts.read");
        Require("financial_transactions.read");
        var bank = await Bank(id, false);
        var (from, to) = Period();
        var q = Entries().Where(x => x.AccountId == id);
        var opening = (bank.OpeningDate <= from ? bank.OpeningBalance : 0) + await q.Where(x => x.Date < from).SumAsync(x => x.Delta, Ct);
        var added = bank.OpeningDate > from && bank.OpeningDate <= to ? bank.OpeningBalance : 0;
        var lines = await q.Where(x => x.Date >= from && x.Date <= to).OrderBy(x => x.Date).ThenBy(x => x.Id).ToListAsync(Ct);
        var reversedTransactionIds = await q.Where(x => x.Date >= from && x.Date <= to &&
            q.Any(r => r.ReversalOf == x.Id)).Select(x => x.Id).ToArrayAsync(Ct);
        return Results.Ok(new { accountId = id, bank.Name, reversedTransactionIds, openingBalance = Money(opening),
            credits = Money(lines.Sum(x => Math.Max(0, x.Delta))), debits = Money(lines.Sum(x => Math.Max(0, -x.Delta))),
            openingAdjustment = Money(added), closingBalance = Money(opening + added + lines.Sum(x => x.Delta)), transactions = lines.Select(EntryView) });
    }

    // Read only the statement fields shared by OFX SGML and XML. Never expand entities.
    private static readonly Regex OfxFields = new(
        @"<\s*(STMTTRN|FITID|TRNAMT|DTPOSTED|ACCTID|CURDEF|BANKID|STMTRS|CCSTMTRS)\s*>\s*([^<]*)",
        RegexOptions.NonBacktracking | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));

    /// <summary>Reads OFX transactions and uses bank identifiers to recognize repeated imports.</summary>
    internal async Task<IResult> ImportOfx(ImportInput input)
    {
        Require("financial_transactions.create");
        Require("financial_accounts.read");
        if (string.IsNullOrWhiteSpace(input.Ofx) || input.Ofx.Length > 4_000_000) throw Invalid("ofx");
        await Lock();
        var account = await Bank(input.AccountId);
        var fields = new Dictionary<string,string>();
        var lines = new Dictionary<string,BankLine>();
        int statements = 0, duplicates = 0;
        bool started = false;
        // Closes the current OFX transaction before reading the next one.
        void Finish()
        {
            if (!started) return;
            var fit = Text(fields.GetValueOrDefault("FITID"), "fitId", 200);
            var posted = fields.GetValueOrDefault("DTPOSTED");
            if (posted == null || posted.Length < 8 || !DateOnly.TryParseExact(posted[..8], "yyyyMMdd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ||
                !decimal.TryParse(fields.GetValueOrDefault("TRNAMT"), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out var amount) || amount == 0 || Cents(amount) != amount ||
                amount is <= -100000000000000m or >= 100000000000000m) throw Invalid("ofx");
            if (lines.TryGetValue(fit, out var same))
            {
                if (same.Amount != amount || same.Date != date) throw Conflict("fitid_conflict");
                duplicates++;
            }
            else lines.Add(fit, new BankLine { AccountId = account.Id, FitId = fit, Amount = amount, Date = date });
            if (lines.Count > 5000) throw Invalid("ofx");
            fields.Clear();
        }
        foreach (Match token in OfxFields.Matches(input.Ofx))
        {
            var tag = token.Groups[1].Value.ToUpperInvariant();
            var value = token.Groups[2].Value.Trim();
            switch (tag)
            {
                case "STMTRS" or "CCSTMTRS": if (++statements > 1) throw Invalid("ofx"); break;
                case "CURDEF": if (value != "BRL") throw Invalid("currency"); break;
                case "ACCTID": if (account.AccountNumber != null && value != account.AccountNumber) throw Invalid("accountId"); break;
                case "BANKID": if (account.BankCode != null && value != account.BankCode) throw Invalid("bankCode"); break;
                case "STMTTRN": Finish(); started = true; break;
                default: if (!started || !fields.TryAdd(tag, value)) throw Invalid("ofx"); break;
            }
        }
        Finish();
        if (lines.Count == 0) throw Invalid("ofx");
        var keys = lines.Keys.ToArray();
        var prior = await Finance<BankLine>().Where(x => x.AccountId == account.Id && keys.Contains(x.FitId)).ToArrayAsync(Ct);
        foreach (var old in prior)
        {
            if (lines[old.FitId].Amount != old.Amount || lines[old.FitId].Date != old.Date) throw Conflict("fitid_conflict");
            lines.Remove(old.FitId);
            duplicates++;
        }
        foreach (var line in lines.Values) Book(line);
        return Results.Ok(new { imported = lines.Count, duplicates });
    }

    /// <summary>Includes the matched cash entry alongside the bank transaction.</summary>
    private static object LineView(BankLine b) => new { b.Id, b.AccountId, b.FitId, b.Date, amount = Money(b.Amount), transactionId = b.EntryId };
    /// <summary>Lists imported lines for bank reconciliation.</summary>
    internal async Task<IResult> BankLines()
    {
        Require("financial_transactions.read");
        var accounts = Accounts();
        var q = Finance<BankLine>().Where(x => accounts.Any(a => a.Id == x.AccountId));
        if (Filter("accountId") is Guid id) q = q.Where(x => x.AccountId == id);
        return Results.Ok((await QueryPageAsync(q.OrderBy(x => x.Date).ThenBy(x => x.Id))).Select(LineView));
    }

    /// <summary>Links an imported bank line to its corresponding ledger entry.</summary>
    internal async Task<IResult> MatchBank(Guid id, MatchInput input)
    {
        Require("financial_transactions.create");
        Require("financial_transactions.read");
        await Lock();
        var line = await Finance<BankLine>().SingleOrDefaultAsync(x => x.Id == id, Ct) ?? throw Missing();
        await Bank(line.AccountId, false);
        if (input.TransactionId is Guid tx)
        {
            var entries = Entries();
            if (line.EntryId != null && line.EntryId != tx ||
                !await entries.AnyAsync(x => x.AccountId == line.AccountId && x.Id == tx && x.Delta == line.Amount &&
                    x.ReversalOf == null && !entries.Any(r => r.ReversalOf == x.Id), Ct)) throw Conflict("statement_mismatch");
        }
        else Require("financial_transactions.reverse");
        line.EntryId = input.TransactionId;
        return Results.Ok(LineView(line));
    }
}
