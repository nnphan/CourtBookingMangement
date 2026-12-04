using System.Data.Common;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using CourtBookingManagement.Application.Abstractions.Data;
using CourtBookingManagement.Application.Auth.Interfaces;
using Dapper;
using CourtBookingManagement.Application.Email;
using CourtBookingManagement.Infrastructure.Email;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging;

namespace CourtBookingManagement.Infrastructure.Auth;

public sealed class EmailPasswordRecovery(
    ISqlConnectionFactory connectionFactory, IAuthRepository accounts,
    IEmailSender emailSender, IOptions<StaffInvitationOptions> options, ILogger<EmailPasswordRecovery> logger)
{
    private const string TemporaryPasswordAlphabet =
        "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789!@#$%&*?";
    private static readonly Regex NewTemporaryPassword = new(
        @"\A(?=.*[A-Z])(?=.*[a-z])(?=.*[0-9])(?=.*[!@#$%&*?])[A-Za-z0-9!@#$%&*?]{8}\z");

    public static string GenerateTemporaryPassword()
    {
        string password;
        do
        {
            password = RandomNumberGenerator.GetString(TemporaryPasswordAlphabet, 8);
        } while (!NewTemporaryPassword.IsMatch(password));

        return password;
    }

    private static bool IsTemporaryPassword(string value) =>
        NewTemporaryPassword.IsMatch(value) || Regex.IsMatch(value, @"\ATMP-[0-9A-F]{20}\z");

    public bool IsConfigured => options.Value.Smtp.Enabled;

    public static bool IsValidEmail(string? value) =>
        value is { Length: <= 255 } && MailAddress.TryCreate(value, out var address)
        && string.Equals(address.Address, value.Trim(), StringComparison.OrdinalIgnoreCase);

    public async Task RequestAsync(string email, CancellationToken ct)
    {
        var user = await accounts.GetByEmailAsync(email, ct);
        if (user is not { IsActive: true }) return;

        var temporary = GenerateTemporaryPassword();
        var temporaryHash = Hash(temporary);
        using var connection = connectionFactory.CreateConnection();
        var count = await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO auth.password_recoveries(user_id, email, temporary_hash, password_version, expires_at)
            VALUES (@Id, @StoredEmail, @TemporaryHash, @PasswordVersion, now() + interval '10 minutes')
            ON CONFLICT (user_id) DO UPDATE SET
                email = EXCLUDED.email, temporary_hash = EXCLUDED.temporary_hash,
                password_version = EXCLUDED.password_version, ticket_hash = NULL, expires_at = EXCLUDED.expires_at, requested_at = now(),
                daily_count = CASE WHEN auth.password_recoveries.requested_at < date_trunc('day', now())
                                   THEN 1 ELSE auth.password_recoveries.daily_count + 1 END
            WHERE auth.password_recoveries.requested_at < now() - interval '2 minutes'
              AND (auth.password_recoveries.requested_at < date_trunc('day', now())
                OR auth.password_recoveries.daily_count < 5);
            """, new { user.Id, StoredEmail = user.Email, TemporaryHash = temporaryHash, PasswordVersion = Hash(user.PasswordHash) }, cancellationToken: ct));
        if (count == 0) return;

        var message = $"Mật khẩu tạm của bạn là {temporary}. Dùng email này để đăng nhập và đổi mật khẩu trong 10 phút.";
        var sent = await emailSender.SendAsync(new EmailMessage(
            user.Email,
            "LN BADMINTION - Mật khẩu tạm",
            message,
            $"<p>{System.Text.Encodings.Web.HtmlEncoder.Default.Encode(message)}</p>"), ct);
        if (!sent) logger.LogWarning("Password recovery email delivery failed");
    }

    public async Task<string?> AuthenticateAsync(string email, string password, CancellationToken ct)
    {
        if (!IsTemporaryPassword(password) || !IsValidEmail(email)) return null;
        var user = await accounts.GetByEmailAsync(email, ct);
        if (user is not { IsActive: true }) return null;
        var ticket = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        using var connection = connectionFactory.CreateConnection();
        var changed = await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE auth.password_recoveries SET ticket_hash = @Ticket
            WHERE user_id = @Id AND email = @Email AND temporary_hash = @Temporary
              AND expires_at > now();
            """, new { user.Id, Email = user.Email, Ticket = Hash(ticket), Temporary = Hash(password) }, cancellationToken: ct));
        return changed == 1 ? ticket : null;
    }

    public async Task<bool> CompleteAsync(string ticket, string current, string password, CancellationToken ct)
    {
        if (!Regex.IsMatch(ticket, @"\A[0-9A-F]{64}\z") || !IsTemporaryPassword(current)) return false;
        await using var connection = (DbConnection)connectionFactory.CreateConnection();
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        var account = await connection.QuerySingleOrDefaultAsync<RecoveryAccount>(new CommandDefinition("""
            UPDATE auth.password_recoveries r SET ticket_hash = NULL, expires_at = now()
            FROM auth.users u
            WHERE r.ticket_hash = @Ticket AND r.temporary_hash = @Temporary AND r.expires_at > now()
              AND u.id = r.user_id AND u.email = r.email AND u.is_active AND u.deleted_at IS NULL
              AND digest(u.password_hash, 'sha256') = r.password_version
            RETURNING r.user_id AS Id, r.password_version AS Version;
            """, new { Ticket = Hash(ticket), Temporary = Hash(current) }, transaction, cancellationToken: ct));
        if (account is null) return false;
        var updated = await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE auth.users SET password_hash = @Hash, updated_at = now()
            WHERE id = @Id AND is_active AND deleted_at IS NULL AND digest(password_hash, 'sha256') = @Version;
            """, new { account.Id, account.Version, Hash = BCrypt.Net.BCrypt.HashPassword(password) }, transaction, cancellationToken: ct));
        if (updated != 1) return false;

        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE auth.refresh_tokens SET revoked_at = now() WHERE user_id = @Id AND revoked_at IS NULL;
            """, new { account.Id }, transaction, cancellationToken: ct));
        await transaction.CommitAsync(ct);
        return true;
    }

    private sealed record RecoveryAccount(Guid Id, byte[] Version);

    private static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));
}
