using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;

namespace Weave.Tests;

public class BankIdentifierTests
{
    [Theory]
    [InlineData("EE38 2200 2210 2014 5685", "EE382200221020145685")]   // the ISO 13616 example for Estonia
    [InlineData("de89 3704 0044 0532 0130 00", "DE89370400440532013000")]
    [InlineData("GB29-NWBK-6016-1331-9268-19", "GB29NWBK60161331926819")]
    [InlineData("NO9386011117947", "NO9386011117947")]
    public void Valid_ibans_normalize_and_pass(string written, string normalized)
    {
        Assert.Equal(normalized, Iban.Normalize(written));
        Assert.True(Iban.IsValid(normalized));
        Assert.Equal(normalized[..2], Iban.CountryOf(normalized));
    }

    [Theory]
    [InlineData("EE382200221020145686")]       // wrong check digits
    [InlineData("EE38220022102014568")]        // one short for Estonia (20)
    [InlineData("DE8937040044053201300")]      // one short for Germany (22)
    [InlineData("1E382200221020145685")]       // no country code
    [InlineData("EE38 2200")]                  // far too short
    [InlineData("")]
    [InlineData(null)]
    public void Invalid_ibans_fail(string? normalized) => Assert.False(Iban.IsValid(normalized is null ? null : Iban.Normalize(normalized)));

    [Fact]
    public void Ibans_format_in_groups_of_four() => Assert.Equal("EE38 2200 2210 2014 5685", Iban.Format("EE382200221020145685"));

    [Theory]
    [InlineData("HABAEE2X", true)]
    [InlineData("deutdeff500", true)]
    [InlineData("HABAEE2", false)]
    [InlineData("HAB1EE2X", false)]
    public void Bics_are_8_or_11_with_letters_where_letters_belong(string bic, bool valid) => Assert.Equal(valid, Bic.IsValid(Bic.Normalize(bic)));

    [Fact]
    public void Mappings_normalize_ibans_and_bics_and_flag_bad_ones()
    {
        var s = new ServiceCollection(); s.AddWeave();
        var mapper = s.BuildServiceProvider().GetRequiredService<IFieldMapper>();
        var m = new MappingDefinition("bank", [new("iban") { Source = "account", Transforms = [new("iban")] }, new("bic") { Source = "bank", Transforms = [new("bic")] }]);

        var ok = mapper.Map(m, JsonNode.Parse("""{ "account": "ee38 2200 2210 2014 5685", "bank": "habaee2x" }"""));
        Assert.True(ok.Success);
        Assert.Equal("EE382200221020145685", ok.Target["iban"]!.GetValue<string>());
        Assert.Equal("HABAEE2X", ok.Target["bic"]!.GetValue<string>());

        var bad = mapper.Map(m, JsonNode.Parse("""{ "account": "EE38 2200 2210 2014 5686", "bank": "HABAEE2X" }"""));
        Assert.Contains("not a valid IBAN", Assert.Single(bad.Issues).Message);
    }
}
