using System.ComponentModel.DataAnnotations;
using System.Globalization;
using CourtBookingManagement.Api.Common.Constants;
using CourtBookingManagement.Api.Common.Responses;
using CourtBookingManagement.Application.Auth.Interfaces;
using CourtBookingManagement.Application.Bookings.DTOs;
using CourtBookingManagement.Application.Bookings.Interfaces;
using CourtBookingManagement.Application.Common.Enums;
using CourtBookingManagement.Domain.Abstractions;
using CourtBookingManagement.Domain.Bookings;
using CourtBookingManagement.Infrastructure.Auth;
using FluentValidation.Results;
using Microsoft.AspNetCore.Mvc;

namespace CourtBookingManagement.Api.Controllers;

[ApiController]
[Route("api/branches/{branchId}/bookings")]
[Permission(Permissions.BookingView)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class BranchBookingsController(
    ICurrentUserService currentUser, IBranchBookingReadRepository repository) : ApiControllerBase
{
    private static readonly TimeZoneInfo BusinessTimeZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");

    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<BranchBookingPage>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Search(
        [FromRoute] Guid branchId, [FromQuery] BranchBookingListRequest request, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not Guid userId || userId == Guid.Empty)
            return Unauthorized();

        if (branchId == Guid.Empty)
            throw Invalid(nameof(branchId), "A non-empty branch ID is required.");

        var referenceDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, BusinessTimeZone).DateTime);
        if (request.Date is not null &&
            !DateOnly.TryParseExact(request.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out referenceDate))
            throw Invalid(nameof(request.Date), "Date must use YYYY-MM-DD.");

        var (from, to) = GetRange(referenceDate, request.Period);
        var status = request.Status?.Trim().ToLowerInvariant();
        if (status is not (null or "paid" or "unpaid") && !BookingStatuses.IsSupported(status))
            throw Invalid(nameof(request.Status), "Unsupported booking status.");

        var method = request.PaymentMethod?.Trim().ToUpperInvariant();
        if (method is not null && !PaymentMethods.All.Contains(method))
            throw Invalid(nameof(request.PaymentMethod), "Unsupported payment method.");

        if (request.Sort is not ("playDateDesc" or "playDateAsc"))
            throw Invalid(nameof(request.Sort), "Sort must be playDateDesc or playDateAsc.");

        var filter = new BranchBookingFilter(from, to, request.Page, request.PageSize,
            status, method, request.Search?.Trim(), request.Sort == "playDateAsc");
        var result = await repository.SearchAsync(userId, branchId, filter, cancellationToken);
        var page = PagedResponse<BranchBookingListItem>.Create(result.Items, filter.Page, filter.PageSize, result.Summary.TotalBookings);
        return Success(new BranchBookingPage(page.Items, page.PageNumber, page.PageSize, page.TotalRecords,
            page.TotalPages, page.HasNextPage, page.HasPreviousPage, result.Summary));
    }

    [HttpGet("{bookingId}")]
    [ProducesResponseType(typeof(ApiResponse<BranchBookingListItem>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(
        [FromRoute] Guid branchId, [FromRoute] Guid bookingId, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not Guid userId || userId == Guid.Empty)
            return Unauthorized();

        if (branchId == Guid.Empty)
            throw Invalid(nameof(branchId), "A non-empty branch ID is required.");

        if (bookingId == Guid.Empty)
            throw Invalid(nameof(bookingId), "A non-empty booking ID is required.");

        var booking = await repository.GetAsync(userId, branchId, bookingId, cancellationToken);
        return booking is null
            ? Error(new Error("Booking.NotFound", "Booking not found."))
            : Success(booking);
    }

    private static (DateOnly From, DateOnly To) GetRange(DateOnly date, string period)
    {
        try
        {
            return period switch
            {
                "day" => (date, date.AddDays(1)),
                "week" => GetWeek(date),
                "month" => (new DateOnly(date.Year, date.Month, 1), new DateOnly(date.Year, date.Month, 1).AddMonths(1)),
                _ => throw Invalid(nameof(BranchBookingListRequest.Period), "Period must be day, week or month.")
            };
        }
        catch (ArgumentOutOfRangeException)
        {
            throw Invalid(nameof(BranchBookingListRequest.Date), "The selected period is outside the supported date range.");
        }
    }

    private static (DateOnly From, DateOnly To) GetWeek(DateOnly date)
    {
        var monday = date.AddDays(-(((int)date.DayOfWeek + 6) % 7));
        return (monday, monday.AddDays(7));
    }

    private static FluentValidation.ValidationException Invalid(string field, string message) =>
        new([new ValidationFailure(field, message)]);
}

public sealed class BranchBookingListRequest
{
    public string Period { get; init; } = "day";
    public string? Date { get; init; }
    [Range(1, int.MaxValue)] public int Page { get; init; } = 1;
    [Range(1, 100)] public int PageSize { get; init; } = 20;
    public string? Status { get; init; }
    public string? PaymentMethod { get; init; }
    [StringLength(200)] public string? Search { get; init; }
    public string Sort { get; init; } = "playDateDesc";
}

public sealed record BranchBookingPage(
    IReadOnlyCollection<BranchBookingListItem> Items, int PageNumber, int PageSize, long TotalRecords,
    int TotalPages, bool HasNextPage, bool HasPreviousPage, BranchBookingSummary Summary);
