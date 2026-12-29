using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Exceptions;

namespace GabineteFlow.Admin.Tests.Domain;

public sealed class SupportContactRulesTests
{
    [Theory]
    [InlineData("912 345 678", "+351912345678")]
    [InlineData("(21) 000 00 00", "+351210000000")]
    [InlineData("00351 910-000-000", "+351910000000")]
    [InlineData("+351 21 000 0000", "+351210000000")]
    [InlineData("+34 600 000 000", "+34600000000")]
    public void Phones_become_e164_with_portugal_as_the_default(string input, string expected)
    {
        var organization = Company();
        organization.UpdateSupportContact("Suporte", input, input, null, null);
        Assert.Equal(expected, organization.SupportPhone);
        Assert.Equal(expected, organization.SupportWhatsApp);
    }

    [Theory]
    [InlineData("911")]
    [InlineData("812345678")]
    [InlineData("+351 91234567")]
    [InlineData("+0351912345678")]
    [InlineData("91234567a")]
    [InlineData("+,351910000000")]
    public void Ambiguous_or_malformed_phones_are_refused(string input)
    {
        var organization = Company();
        Assert.Throws<AdminDomainException>(() =>
            organization.UpdateSupportContact("Suporte", input, null, null, null)
        );
        Assert.Throws<AdminDomainException>(() =>
            organization.UpdateSupportContact("Suporte", null, input, null, null)
        );
        Assert.Null(organization.SupportDisplayName);
        Assert.Equal(1, organization.Version);
    }

    [Theory]
    [InlineData("<b>Suporte</b>", "suporte@example.test", null)]
    [InlineData("Suporte\u0007", "suporte@example.test", null)]
    [InlineData("Suporte", "Suporte <suporte@example.test>", null)]
    [InlineData("Suporte", "suporte@localhost", null)]
    [InlineData("Suporte", "suporte@example.test", "<script>alert(1)</script>")]
    [InlineData("", "suporte@example.test", null)]
    [InlineData("Suporte", null, "Dias úteis")]
    public void Markup_bad_emails_and_missing_name_or_channel_are_refused(
        string name,
        string? email,
        string? schedule
    )
    {
        Assert.Throws<AdminDomainException>(() =>
            Company().UpdateSupportContact(name, null, null, email, schedule)
        );
    }

    [Fact]
    public void Text_is_trimmed_bounded_and_cleared_when_every_field_is_empty()
    {
        var organization = Company();
        Assert.Throws<AdminDomainException>(() =>
            organization.UpdateSupportContact(new string('a', 81), "912345678", null, null, null)
        );
        Assert.Throws<AdminDomainException>(() =>
            organization.UpdateSupportContact("Suporte", "912345678", null, null, new string('a', 121))
        );
        organization.UpdateSupportContact(
            "  Suporte GabineteFlow ",
            null,
            null,
            " suporte@example.test ",
            " Dias úteis, 9h–19h "
        );
        Assert.Equal("Suporte GabineteFlow", organization.SupportDisplayName);
        Assert.Equal("suporte@example.test", organization.SupportEmail);
        Assert.Equal("Dias úteis, 9h–19h", organization.SupportSchedule);
        Assert.Equal(2, organization.Version);

        organization.UpdateSupportContact(" ", "", null, "", null);
        Assert.Null(organization.SupportDisplayName);
        Assert.Null(organization.SupportEmail);
        Assert.Null(organization.SupportSchedule);
        Assert.Equal(3, organization.Version);
    }

    private static Organization Company()
    {
        return new Organization(Guid.NewGuid(), "Empresa de teste", null, null, DateTimeOffset.UtcNow);
    }
}
