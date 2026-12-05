using System.Text;

namespace Weave.Tests;

/// <summary>CAMT.053 reading: balances, signs, parties, references, batches, statuses, and files that must be refused.</summary>
public class BankStatementTests
{
    private const string Statement = """
        <?xml version="1.0" encoding="UTF-8"?>
        <Document xmlns="urn:iso:std:iso:20022:tech:xsd:camt.053.001.02">
          <BkToCstmrStmt>
            <GrpHdr><MsgId>SWED-20261130</MsgId><CreDtTm>2026-12-01T06:00:00</CreDtTm></GrpHdr>
            <Stmt>
              <Id>STMT-2026-11</Id>
              <FrToDt><FrDtTm>2026-11-01T00:00:00</FrDtTm><ToDtTm>2026-11-30T23:59:59</ToDtTm></FrToDt>
              <Acct><Id><IBAN>EE382200221020145685</IBAN></Id><Ccy>EUR</Ccy></Acct>
              <Bal><Tp><CdOrPrtry><Cd>OPBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">1500.00</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-11-01</Dt></Dt></Bal>
              <Bal><Tp><CdOrPrtry><Cd>CLBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">8445.60</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-11-30</Dt></Dt></Bal>
              <Ntry>
                <Amt Ccy="EUR">7365.60</Amt><CdtDbtInd>CRDT</CdtDbtInd><Sts>BOOK</Sts>
                <BookgDt><Dt>2026-11-12</Dt></BookgDt><ValDt><Dt>2026-11-12</Dt></ValDt><AcctSvcrRef>2026111200012345</AcctSvcrRef>
                <NtryDtls><TxDtls>
                  <RltdPties><Dbtr><Nm>Baltic Freight OÜ</Nm></Dbtr><DbtrAcct><Id><IBAN>EE471000001020145685</IBAN></Id></DbtrAcct></RltdPties>
                  <RmtInf><Ustrd>Arve 2026-0042</Ustrd><Strd><CdtrRefInf><Ref>20260042003</Ref></CdtrRefInf></Strd></RmtInf>
                </TxDtls></NtryDtls>
              </Ntry>
              <Ntry>
                <Amt Ccy="EUR">420.00</Amt><CdtDbtInd>DBIT</CdtDbtInd><Sts>BOOK</Sts>
                <BookgDt><Dt>2026-11-20</Dt></BookgDt><AcctSvcrRef>2026112000077777</AcctSvcrRef>
                <NtryDtls>
                  <TxDtls><Refs><AcctSvcrRef>T-1</AcctSvcrRef></Refs><AmtDtls><TxAmt><Amt Ccy="EUR">300.00</Amt></TxAmt></AmtDtls>
                    <RltdPties><Cdtr><Nm>Kontor AS</Nm></Cdtr><CdtrAcct><Id><IBAN>EE121700017000123456</IBAN></Id></CdtrAcct></RltdPties>
                    <RmtInf><Ustrd>Rent</Ustrd></RmtInf></TxDtls>
                  <TxDtls><Refs><AcctSvcrRef>T-2</AcctSvcrRef></Refs><AmtDtls><TxAmt><Amt Ccy="EUR">120.00</Amt></TxAmt></AmtDtls>
                    <RltdPties><Cdtr><Nm>Elekter OÜ</Nm></Cdtr></RltdPties><RmtInf><Ustrd>Power</Ustrd></RmtInf></TxDtls>
                </NtryDtls>
              </Ntry>
              <Ntry>
                <Amt Ccy="EUR">99.00</Amt><CdtDbtInd>DBIT</CdtDbtInd><Sts>PDNG</Sts><BookgDt><Dt>2026-11-30</Dt></BookgDt>
              </Ntry>
            </Stmt>
          </BkToCstmrStmt>
        </Document>
        """;

    [Fact]
    public void A_statement_reads_with_balances_signed_lines_parties_and_references()
    {
        var file = BankStatements.ReadCamt053(Stream(Statement));

        Assert.Equal(BankStatements.Camt053, file.Format);
        var statement = Assert.Single(file.Statements);
        Assert.Equal(("EE382200221020145685", "EUR", "STMT-2026-11"), (statement.Iban, statement.Currency, statement.StatementId));
        Assert.Equal((new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30)), (statement.From, statement.To));
        Assert.Equal((1500.00m, 8445.60m), (statement.OpeningBalance, statement.ClosingBalance));
        Assert.Equal(statement.OpeningBalance + statement.Lines.Sum(l => l.Amount), statement.ClosingBalance);

        Assert.Equal(3, statement.Lines.Count); // the pending entry is left out; the batch splits in two
        var payment = statement.Lines[0];
        Assert.Equal(7365.60m, payment.Amount);
        Assert.Equal(("Baltic Freight OÜ", "EE471000001020145685", "20260042003", "Arve 2026-0042", "2026111200012345"),
            (payment.CounterpartyName, payment.CounterpartyIban, payment.PaymentReference, payment.Description, payment.BankTransactionId));
        Assert.Equal(new DateOnly(2026, 11, 12), payment.ValueDate);

        Assert.Equal([(-300.00m, "Kontor AS", "T-1"), (-120.00m, "Elekter OÜ", "T-2")],
            statement.Lines.Skip(1).Select(l => (l.Amount, l.CounterpartyName!, l.BankTransactionId!)));
        Assert.Equal("EE121700017000123456", statement.Lines[1].CounterpartyIban);
    }

    [Fact]
    public void Any_camt_053_version_reads_alike()
    {
        var file = BankStatements.ReadCamt053(Stream(Statement.Replace("camt.053.001.02", "camt.053.001.08", StringComparison.Ordinal)));
        Assert.Equal(3, file.Statements[0].Lines.Count);
    }

    [Theory]
    [InlineData("<html><body>not a statement</body></html>")]
    [InlineData("<Document><BkToCstmrStmt></BkToCstmrStmt></Document>")]
    [InlineData("not xml at all")]
    public void Files_that_are_not_statements_are_refused(string content) =>
        Assert.Throws<BankStatementFormatException>(() => BankStatements.ReadCamt053(Stream(content)));

    [Fact]
    public void A_dtd_is_refused_so_the_file_cannot_reach_out_or_expand()
    {
        const string withEntity = """<?xml version="1.0"?><!DOCTYPE d [<!ENTITY x SYSTEM "file:///etc/passwd">]><Document><BkToCstmrStmt><Stmt>&x;</Stmt></BkToCstmrStmt></Document>""";
        Assert.Throws<BankStatementFormatException>(() => BankStatements.ReadCamt053(Stream(withEntity)));
    }

    [Fact]
    public void A_statement_without_its_balances_is_refused()
    {
        var withoutClosing = Statement.Replace("<Cd>CLBD</Cd>", "<Cd>ITBD</Cd>", StringComparison.Ordinal);
        Assert.Contains("closing", Assert.Throws<BankStatementFormatException>(() => BankStatements.ReadCamt053(Stream(withoutClosing))).Message, StringComparison.Ordinal);
    }

    private static MemoryStream Stream(string content) => new(Encoding.UTF8.GetBytes(content));
}
