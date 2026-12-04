using CourtBookingManagement.Application.Auth;
using CourtBookingManagement.Infrastructure.Auth;
using Xunit;

namespace CourtBookingManagement.Api.Tests;

public sealed class AccountInputTests
{
    [Theory]
    [InlineData("abc123@example.com", true)]
    [InlineData("abc.def@example.vn", true)]
    [InlineData("ABCDE1@example.com", true)]
    [InlineData("abcde@example.com", false)]
    [InlineData("abcdefghijklmnopqrstuvwxyz12345@example.com", false)]
    [InlineData(".abc123@example.com", false)]
    [InlineData("abc123.@example.com", false)]
    [InlineData("abc..def@example.com", false)]
    [InlineData("abc_def@example.com", false)]
    [InlineData("abc-def@example.com", false)]
    [InlineData("abc def@example.com", false)]
    [InlineData(" abc123@example.com", false)]
    [InlineData("abc123@example", false)]
    public void ChecksEmailUsernameAndDomain(string email, bool valid) =>
        Assert.Equal(valid, AccountInput.IsEmail(email));

    [Fact]
    public void RejectsNumbersAndPunctuationInOwnerNamesAndTaxCodes()
    {
        Assert.True(AccountInput.IsName("Nguy\u1EC5n V\u0103n An"));
        Assert.False(AccountInput.IsName("An 2"));
        Assert.False(AccountInput.IsName("An!"));
        Assert.True(AccountInput.IsTaxId("0123456789"));
        Assert.False(AccountInput.IsTaxId("01-23"));
    }

    [Theory]
    [InlineData("customer@example.com", true)]
    [InlineData("Invalid <customer@example.com>", false)]
    [InlineData("", false)]
    public void ValidatesRecoveryEmail(string submitted, bool expected) =>
        Assert.Equal(expected, EmailPasswordRecovery.IsValidEmail(submitted));
    [Fact]
    public void GeneratesEightCharacterTemporaryPasswordsWithEveryCharacterGroup()
    {
        for (var i = 0; i < 100; i++)
        {
            var password = EmailPasswordRecovery.GenerateTemporaryPassword();
            Assert.Equal(8, password.Length);
            Assert.Contains(password, char.IsAsciiLetterUpper);
            Assert.Contains(password, char.IsAsciiLetterLower);
            Assert.Contains(password, char.IsAsciiDigit);
            Assert.Contains(password, c => "!@#$%&*?".Contains(c));
        }
    }
}
