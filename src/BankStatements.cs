using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace Weave;

/// <summary>A bank statement file as read: one statement per account it covers.</summary>
public sealed record BankStatementFile(string Format, IReadOnlyList<BankStatement> Statements);

/// <summary>
/// One account's statement: the account, its period, opening and closing booked balances, and every booked transaction. Amounts
/// are signed from the account's side (money in positive).
/// </summary>
public sealed record BankStatement(
    string? Iban,
    string? Currency,
    DateOnly From,
    DateOnly To,
    decimal OpeningBalance,
    decimal ClosingBalance,
    IReadOnlyList<BankStatementLine> Lines,
    string? StatementId = null);

/// <summary>
/// One transaction: booking and value dates, signed amount and currency, the other party (the payer for money in, the payee for
/// money out), the structured payment reference, the free text, and the bank's own id when it gives one.
/// </summary>
public sealed record BankStatementLine(
    DateOnly BookingDate,
    DateOnly? ValueDate,
    decimal Amount,
    string? Currency,
    string? CounterpartyName,
    string? CounterpartyIban,
    string? PaymentReference,
    string? Description,
    string? BankTransactionId);

/// <summary>A statement file that cannot be read: not CAMT.053, too large, unsafe, or missing what a statement needs.</summary>
public sealed class BankStatementFormatException(string message) : Exception(message);

/// <summary>
/// Reads bank statement files. CAMT.053 (ISO 20022 "BankToCustomerStatement", any version: namespaces are matched by local
/// name) is what Estonian and most European banks export. DTDs are refused and size is capped, so a file cannot reach out or
/// expand without bound. Only booked entries count; an entry that batches several payments becomes one line per payment.
/// </summary>
public static class BankStatements
{
    public const string Camt053 = "camt.053";

    /// <summary>The largest file read (bank statements of a month are far smaller).</summary>
    public const long MaxBytes = 20 * 1024 * 1024;

    public static BankStatementFile ReadCamt053(Stream content)
    {
        ArgumentNullException.ThrowIfNull(content);
        XDocument document;
        try
        {
            using var reader = XmlReader.Create(content, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaxBytes,
                IgnoreComments = true,
            });
            document = XDocument.Load(reader);
        }
        catch (XmlException ex)
        {
            throw new BankStatementFormatException($"The file is not readable XML: {ex.Message}");
        }

        var root = document.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "BkToCstmrStmt")
            ?? throw new BankStatementFormatException("The file is not a CAMT.053 bank statement (no BkToCstmrStmt).");
        var statements = Children(root, "Stmt").Select(Statement).ToList();
        if (statements.Count == 0)
        {
            throw new BankStatementFormatException("The file holds no statement.");
        }

        return new BankStatementFile(Camt053, statements);
    }

    private static BankStatement Statement(XElement statement)
    {
        var account = Child(statement, "Acct");
        var iban = Text(account, "Id", "IBAN");
        var currency = Text(account, "Ccy");
        var lines = Children(statement, "Ntry").Where(Booked).SelectMany(Lines).ToList();

        var balances = Children(statement, "Bal").Select(b => (Code: Text(b, "Tp", "CdOrPrtry", "Cd"), Amount: Signed(b), Date: Date(Child(b, "Dt")))).ToList();
        var opening = balances.FirstOrDefault(b => b.Code is "OPBD" or "PRCD");
        var closing = balances.FirstOrDefault(b => b.Code == "CLBD");
        if (opening.Code is null || closing.Code is null)
        {
            throw new BankStatementFormatException("The statement lacks its opening (OPBD or PRCD) or closing (CLBD) booked balance.");
        }

        var period = Child(statement, "FrToDt");
        var from = Date(period, "FrDtTm") ?? Date(period, "FrDt") ?? (lines.Count > 0 ? lines.Min(l => l.BookingDate) : opening.Date)
            ?? throw new BankStatementFormatException("The statement has no period.");
        var to = Date(period, "ToDtTm") ?? Date(period, "ToDt") ?? (lines.Count > 0 ? lines.Max(l => l.BookingDate) : closing.Date) ?? from;
        if (opening.Code == "PRCD" && opening.Date is { } closedOn && period is null && closedOn >= from)
        {
            from = closedOn.AddDays(1) <= to ? closedOn.AddDays(1) : from;
        }

        return new BankStatement(iban, currency, from, to, opening.Amount, closing.Amount, lines, Text(statement, "Id"));
    }

    private static bool Booked(XElement entry)
    {
        var status = Text(entry, "Sts", "Cd") ?? Text(entry, "Sts");
        return status is null or "BOOK";
    }

    private static IEnumerable<BankStatementLine> Lines(XElement entry)
    {
        var booking = Date(Child(entry, "BookgDt")) ?? throw new BankStatementFormatException("An entry has no booking date.");
        var value = Date(Child(entry, "ValDt"));
        var sign = Credit(entry) ? 1m : -1m;
        var entryAmount = Amount(Child(entry, "Amt"));
        var entryCurrency = Child(entry, "Amt")?.Attribute("Ccy")?.Value;
        var entryId = Text(entry, "AcctSvcrRef") ?? Text(entry, "NtryRef");
        var details = Children(Child(entry, "NtryDtls"), "TxDtls").ToList();
        if (details.Count == 0)
        {
            yield return new BankStatementLine(booking, value, sign * entryAmount, entryCurrency, null, null, null, Text(entry, "AddtlNtryInf"), entryId);
            yield break;
        }

        for (var i = 0; i < details.Count; i++)
        {
            var tx = details[i];
            var amountElement = Child(tx, "Amt") ?? Child(tx, "AmtDtls", "TxAmt", "Amt");
            var amount = details.Count == 1 || amountElement is null ? entryAmount : Amount(amountElement);
            var txSign = Child(tx, "CdtDbtInd") is { } indicator ? (indicator.Value == "CRDT" ? 1m : -1m) : sign;
            var parties = Child(tx, "RltdPties");
            var (party, partyAccount) = txSign > 0 ? ("Dbtr", "DbtrAcct") : ("Cdtr", "CdtrAcct");
            var name = Text(parties, party, "Nm") ?? Text(parties, party, "Pty", "Nm");
            var counterIban = Text(parties, partyAccount, "Id", "IBAN");
            var remittance = Child(tx, "RmtInf");
            var reference = Children(remittance, "Strd").Select(s => Text(s, "CdtrRefInf", "Ref")).FirstOrDefault(r => r is not null);
            var text = string.Join(" ", Children(remittance, "Ustrd").Select(u => u.Value.Trim()).Where(u => u.Length > 0));
            var id = Text(tx, "Refs", "AcctSvcrRef") ?? Text(tx, "Refs", "TxId") ?? (details.Count == 1 ? entryId : entryId is null ? null : $"{entryId}/{i + 1}");
            yield return new BankStatementLine(booking, value, txSign * amount, amountElement?.Attribute("Ccy")?.Value ?? entryCurrency, name, counterIban,
                reference, text.Length > 0 ? text : Text(entry, "AddtlNtryInf"), id);
        }
    }

    private static bool Credit(XElement element) => Text(element, "CdtDbtInd") switch
    {
        "CRDT" => true,
        "DBIT" => false,
        _ => throw new BankStatementFormatException("An amount has no credit or debit indicator."),
    };

    private static decimal Signed(XElement balance) => (Credit(balance) ? 1m : -1m) * Amount(Child(balance, "Amt"));

    private static decimal Amount(XElement? element) =>
        element is not null && decimal.TryParse(element.Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount)
            ? amount
            : throw new BankStatementFormatException("An amount is missing or not a number.");

    private static DateOnly? Date(XElement? parent, string name) => Date(Child(parent, name), direct: true);

    /// <summary>A <c>Dt</c> or <c>DtTm</c> child (or the element itself, when <paramref name="direct"/>), as a date.</summary>
    private static DateOnly? Date(XElement? element, bool direct = false)
    {
        if (element is null)
        {
            return null;
        }

        var value = direct ? element.Value : (Child(element, "Dt") ?? Child(element, "DtTm"))?.Value;
        if (value is null)
        {
            return null;
        }

        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var instant) && value.Length > 10
            ? DateOnly.FromDateTime(instant.DateTime)
            : DateOnly.TryParseExact(value[..Math.Min(10, value.Length)], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                ? date
                : throw new BankStatementFormatException($"'{value}' is not a date.");
    }

    private static XElement? Child(XElement? element, params string[] path)
    {
        foreach (var name in path)
        {
            element = element?.Elements().FirstOrDefault(e => e.Name.LocalName == name);
        }

        return element;
    }

    private static IEnumerable<XElement> Children(XElement? element, string name) =>
        element?.Elements().Where(e => e.Name.LocalName == name) ?? [];

    private static string? Text(XElement? element, params string[] path) => Child(element, path)?.Value.Trim() is { Length: > 0 } text ? text : null;
}
