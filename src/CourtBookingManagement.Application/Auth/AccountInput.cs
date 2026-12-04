using System.Text.RegularExpressions;

namespace CourtBookingManagement.Application.Auth;

public static class AccountInput
{
    private static readonly Regex Email = new(
        @"\A(?=[^@]{6,30}@)[a-z0-9]+(?:\.[a-z0-9]+)*@(?:[a-z0-9](?:[a-z0-9-]*[a-z0-9])?\.)+[a-z]{2,}\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool IsEmail(string? value) => value is not null && Email.IsMatch(value);
    public static bool IsName(string? value) => value is not null && Regex.IsMatch(value.Trim(), @"\A\p{L}[\p{L}\p{M} ]*\z");
    public static bool IsPhone(string? value) => value is not null && Regex.IsMatch(value.Trim(), @"\A\+?[0-9]{8,15}\z");
    public static bool IsTaxId(string? value) => string.IsNullOrWhiteSpace(value) || Regex.IsMatch(value.Trim(), @"\A[0-9]+\z");
}
