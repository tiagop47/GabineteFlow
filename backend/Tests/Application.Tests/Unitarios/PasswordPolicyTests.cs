using GabineteFlow.Application.Security;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class PasswordPolicyTests
{
    [Theory]
    [InlineData("LongPassword123", true)]
    [InlineData("A1234", false)]
    [InlineData("Ana123", false)]
    [InlineData("Abcdefghijk123", false)]
    [InlineData("abcdefghijk1234", false)]
    [InlineData("Abcdefghijklm12", false)]
    [InlineData("A123", false)]
    [InlineData("a1234", false)]
    [InlineData("Abc12", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Requires_length_one_uppercase_and_three_digits(string? password, bool expected)
    {
        Assert.Equal(expected, PasswordPolicy.IsStrong(password));
    }

    [Fact]
    public void Generated_temporary_password_satisfies_the_policy()
    {
        for (var i = 0; i < 1000; i++)
        {
            Assert.True(PasswordPolicy.IsStrong(PasswordPolicy.GenerateTemporary()));
        }
    }
}
