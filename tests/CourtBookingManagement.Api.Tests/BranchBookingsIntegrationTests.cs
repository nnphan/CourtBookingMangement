using System.Data;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using CourtBookingManagement.Api.Common.Middleware;
using CourtBookingManagement.Api.Common.Responses;
using CourtBookingManagement.Api.Controllers;
using CourtBookingManagement.Application.Abstractions.Data;
using CourtBookingManagement.Application.Auth.Interfaces;
using CourtBookingManagement.Application.Bookings.DTOs;
using CourtBookingManagement.Application.Bookings.Interfaces;
using CourtBookingManagement.Infrastructure.Auth;
using CourtBookingManagement.Infrastructure.Persistence.DapperHandlers;
using CourtBookingManagement.Infrastructure.Repositories;
using Dapper;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Xunit;

namespace CourtBookingManagement.Api.Tests;

public sealed class BranchBookingsIntegrationTests(BranchBookingApiFixture fixture) : IClassFixture<BranchBookingApiFixture>
{
    private static readonly Guid BranchA = BranchBookingApiFixture.Id(100);
    private static readonly Guid BranchB = BranchBookingApiFixture.Id(101);
    private const string Day = "?date=2026-12-01";
    private static string Bookings(Guid branch) => $"/api/branches/{branch}/bookings";

    [PostgresBookingFact]
    public async Task ListAndDetailApplyJwtPermissionAndTheCurrentBranchAssignment()
    {
        var booking = BranchBookingApiFixture.Id(201);
        var otherBooking = BranchBookingApiFixture.Id(206);
        foreach (var actor in new[] { 1, 2, 3 })
        {
            using var client = await fixture.CreateClientAsync(actor);
            var allowed = await GetPageAsync(client, Bookings(BranchA) + Day);
            Assert.Equal(4, allowed.TotalRecords);
            Assert.All(allowed.Items, row => Assert.Equal(BranchA, row.BranchId));

            using var denied = await client.GetAsync(Bookings(BranchB) + Day);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            Assert.DoesNotContain("BK-OTHER", await denied.Content.ReadAsStringAsync());

            using var wrongBranch = await client.GetAsync($"{Bookings(BranchA)}/{otherBooking}");
            using var forbiddenBranch = await client.GetAsync($"{Bookings(BranchB)}/{otherBooking}");
            var missing = await ReadMissingBookingAsync(wrongBranch);
            Assert.Equal(missing, await ReadMissingBookingAsync(forbiddenBranch));
        }

        foreach (var actor in new[] { 4, 5, 6 })
        {
            // These users hold the permission globally, which must not replace a current assignment.
            using var client = await fixture.CreateClientAsync(actor);
            using var denied = await client.GetAsync(Bookings(BranchA) + Day);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            using var detail = await client.GetAsync($"{Bookings(BranchA)}/{booking}");
            Assert.Equal("Booking.NotFound", await ReadMissingBookingAsync(detail));
        }

        using var noPermission = await fixture.CreateClientAsync(7);
        using var forbidden = await noPermission.GetAsync(Bookings(BranchA) + Day);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        using var anonymous = fixture.CreateAnonymousClient();
        using var unauthorized = await anonymous.GetAsync(Bookings(BranchA) + Day);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);

        using var branchBOwner = await fixture.CreateClientAsync(8);
        var other = await GetPageAsync(branchBOwner, Bookings(BranchB) + Day);
        Assert.Equal("BK-OTHER", Assert.Single(other.Items).BookingCode);

        // Keep the same JWT after revocation and verify that SQL sees the new assignment state.
        using var staff = await fixture.CreateClientAsync(3);
        using var connection = fixture.CreateConnection();
        await connection.ExecuteAsync("""
            UPDATE auth.branch_user_roles SET removed_at = CURRENT_TIMESTAMP
            WHERE user_id = @UserId AND branch_id = @BranchId
            """, new { UserId = BranchBookingApiFixture.Id(3), BranchId = BranchA });
        using var revoked = await staff.GetAsync(Bookings(BranchA) + Day);
        Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);
    }

    [PostgresBookingFact]
    public async Task ListFiltersAndSummarizesOneRowPerBookingAndDetailIncludesOtherDates()
    {
        using var client = await fixture.CreateClientAsync(1);
        var path = Bookings(BranchA);
        var first = await GetPageAsync(client, path + Day + "&pageSize=1");
        var second = await GetPageAsync(client, path + Day + "&pageSize=1&page=2");
        var beyond = await GetPageAsync(client, path + Day + "&pageSize=1&page=7");
        var summary = new BranchBookingSummary(4, 330_000m, null);
        Assert.Equal(summary, first.Summary);
        Assert.Equal(summary, second.Summary);
        Assert.Equal(summary, beyond.Summary);
        Assert.Empty(beyond.Items);
        Assert.Equal(4, first.TotalPages);
        Assert.NotEqual(Assert.Single(first.Items).BookingId, Assert.Single(second.Items).BookingId);

        var confirmed = await GetPageAsync(client, path + Day + "&status=CONFIRMED");
        Assert.Equal(new BranchBookingSummary(2, 230_000m, 50_000m), confirmed.Summary);
        var multiCourt = Assert.Single(confirmed.Items, row => row.BookingCode == "BK-MULTI");
        Assert.Equal(2, multiCourt.Slots.Count);
        Assert.Equal(150_000m, multiCourt.TotalAmount);
        Assert.Equal(0m, multiCourt.RevenueAmount);
        Assert.Equal("CONFIRMED", multiCourt.BookingStatus);
        var partial = Assert.Single(confirmed.Items, row => row.PaymentMethod == "SEPAY");
        Assert.Equal(50_000m, partial.RevenueAmount);

        var refund = await GetPageAsync(client, path + Day + "&search=BK-REFUND");
        Assert.Null(Assert.Single(refund.Items).RevenueAmount);
        var legacy = await GetPageAsync(client, path + Day + "&paymentMethod=BANK_TRANSFER");
        Assert.Equal("PENDING_PAYMENT", Assert.Single(legacy.Items).BookingStatus);
        var court = await GetPageAsync(client, path + Day + "&search=Court%202");
        Assert.Equal("BK-MULTI", Assert.Single(court.Items).BookingCode);
        var literal = await GetPageAsync(client, path + Day + "&search=" + Uri.EscapeDataString("%_'"));
        Assert.Empty(literal.Items);
        Assert.Equal(new BranchBookingSummary(0, 0, 0), literal.Summary);

        var week = await GetPageAsync(client, path + Day + "&period=week&sort=playDateAsc");
        Assert.Equal(5, week.TotalRecords);
        Assert.Equal("BK-PREVIOUS", week.Items.First().BookingCode);
        var month = await GetPageAsync(client, path + Day + "&period=month");
        Assert.Equal(5, month.TotalRecords);
        var cash = month.Items.First();
        Assert.Equal("BK-NEXT-WEEK", cash.BookingCode);
        Assert.Equal("COMPLETED", cash.BookingStatus);
        Assert.Equal("CASH", cash.PaymentMethod);
        Assert.Equal(cash.TotalAmount, cash.RevenueAmount);

        var detail = await client.GetFromJsonAsync<ApiResponse<BranchBookingListItem>>($"{path}/{multiCourt.BookingId}");
        Assert.NotNull(detail?.Data);
        Assert.Equal(3, detail.Data.Slots.Count);
        Assert.Contains(detail.Data.Slots, slot => slot.BookingDate == new DateOnly(2026, 12, 2));

        using var oversized = await client.GetAsync(path + Day + "&pageSize=101");
        Assert.Equal(HttpStatusCode.BadRequest, oversized.StatusCode);
    }

    private static async Task<BranchBookingPage> GetPageAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        Assert.True(response.Headers.CacheControl?.NoStore);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<BranchBookingPage>>();
        return Assert.IsType<BranchBookingPage>(body?.Data);
    }

    private static async Task<string> ReadMissingBookingAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<ApiErrorResponse>();
        Assert.NotNull(body);
        Assert.Equal("Booking not found.", body.Message);
        return body.ErrorCode;
    }
}

public sealed class PostgresBookingFactAttribute : FactAttribute
{
    public PostgresBookingFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(BranchBookingApiFixture.ConnectionVariable)))
            Skip = $"Set {BranchBookingApiFixture.ConnectionVariable} to a disposable PostgreSQL server.";
    }
}

public sealed class BranchBookingApiFixture : IAsyncLifetime, ISqlConnectionFactory
{
    public const string ConnectionVariable = "BRANCH_BOOKING_TEST_POSTGRES";
    private readonly string databaseName = $"booking_test_{Guid.NewGuid():N}";
    private readonly SymmetricSecurityKey signingKey = new(RandomNumberGenerator.GetBytes(32));
    private const string Issuer = "branch-booking-test";
    private const string Audience = "branch-booking-test-api";
    private NpgsqlDataSource? admin;
    private NpgsqlDataSource? database;
    private WebApplication? app;
    private bool databaseCreated;

    public static Guid Id(int suffix) => Guid.Parse($"00000000-0000-0000-0000-{suffix:D12}");
    public IDbConnection CreateConnection() => database!.CreateConnection();

    public async Task InitializeAsync()
    {
        var connectionString = Environment.GetEnvironmentVariable(ConnectionVariable);
        if (string.IsNullOrWhiteSpace(connectionString))
            return;

        try
        {
            admin = NpgsqlDataSource.Create(connectionString);
            await using var adminConnection = await admin.OpenConnectionAsync();
            await adminConnection.ExecuteAsync($"CREATE DATABASE {databaseName}");
            databaseCreated = true;
            database = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(connectionString)
            {
                Database = databaseName,
            }.ConnectionString);
            await using var connection = await database.OpenConnectionAsync();
            await connection.ExecuteAsync(BranchBookingPostgresData.Sql);
            SqlMapper.AddTypeHandler(new DateOnlyTypeHandler());

            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.Logging.AddConsole().SetMinimumLevel(LogLevel.Error);
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Services.AddControllers().AddApplicationPart(typeof(BranchBookingsController).Assembly);
            builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
            builder.Services.AddHttpContextAccessor();
            builder.Services.AddSingleton<ISqlConnectionFactory>(this);
            builder.Services.AddScoped<ICurrentUserService, CurrentUserService>();
            builder.Services.AddScoped<IBranchBookingReadRepository, BranchBookingReadRepository>();
            builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
            {
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = Issuer, ValidAudience = Audience, IssuerSigningKey = signingKey,
                    ValidateIssuerSigningKey = true, ValidateLifetime = true,
                };
            });
            builder.Services.AddAuthorization();
            builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionAuthorizationPolicyProvider>();
            builder.Services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();
            builder.Services.AddProblemDetails();
            builder.Services.AddExceptionHandler<ApiExceptionHandler>();
            app = builder.Build();
            app.UseExceptionHandler();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapControllers();
            await app.StartAsync();
        }
        catch
        {
            await DisposeAsync();
            throw;
        }
    }

    public HttpClient CreateAnonymousClient() => new() { BaseAddress = new Uri(app!.Urls.Single()) };

    public async Task<HttpClient> CreateClientAsync(int actor)
    {
        var userId = Id(actor);
        var service = new PermissionService(this);
        var permissions = await service.GetUserPermissionsAsync(userId);
        var roles = await service.GetUserRolesAsync(userId);
        var claims = new[] { new Claim(JwtRegisteredClaimNames.Sub, userId.ToString()) }
            .Concat(permissions.Select(permission => new Claim("permission", permission)))
            .Concat(roles.Select(role => new Claim("role", role)));
        var jwt = new JwtSecurityToken(Issuer, Audience, claims,
            expires: DateTime.UtcNow.AddMinutes(5), signingCredentials: new(signingKey, SecurityAlgorithms.HmacSha256));
        var client = CreateAnonymousClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", new JwtSecurityTokenHandler().WriteToken(jwt));
        return client;
    }

    public async Task DisposeAsync()
    {
        if (app is not null)
            await app.DisposeAsync();
        if (database is not null)
            await database.DisposeAsync();
        if (admin is not null)
        {
            if (databaseCreated)
            {
                await using var connection = await admin.OpenConnectionAsync();
                await connection.ExecuteAsync($"DROP DATABASE {databaseName}");
            }
            await admin.DisposeAsync();
        }
    }
}
