using CourtBookingManagement.Api.Common.Responses;
using CourtBookingManagement.Api.Common.Constants;
using CourtBookingManagement.Api.Realtime;
using CourtBookingManagement.Application.Bookings.DTOs;
using CourtBookingManagement.Application.Bookings.Interfaces;
using CourtBookingManagement.Application.Auth.Interfaces;
using CourtBookingManagement.Application.CourtStatus.DTOs;
using CourtBookingManagement.Application.CourtStatus.Interfaces;
using CourtBookingManagement.Infrastructure.Auth;
using Microsoft.AspNetCore.Authorization;
using CourtBookingManagement.Application.Options;
using CourtBookingManagement.Application.Payments.Interfaces;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Mvc;
using BookingCreateRequest = CourtBookingManagement.Application.Bookings.DTOs.CreateBookingRequest;
using BookingDetailResponseDto = CourtBookingManagement.Application.Bookings.DTOs.BookingDetailResponse;

namespace CourtBookingManagement.Api.Controllers;

[ApiController]
[Route("api/bookings")]
public sealed class BookingsController(ICourtStatusService courtStatusService, IBookingService bookingService,
    CourtSelectionPublisher publisher, CourtSelectionIdentity selectionIdentity,
    ICurrentUserService currentUser, IBranchAuthorizationService branchAuthorization) : ApiControllerBase
{
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(ApiResponse<BookingDetailResponseDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct) =>
        FromResult(await bookingService.GetByIdAsync(id, ct), "Booking retrieved successfully.");

    [HttpPatch("{id:guid}")]
     [Permission(Permissions.BookingStatusUpdate)]
    [ProducesResponseType(typeof(ApiResponse<UpdateBookingStatusResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateStatus(
        Guid id,
        [FromBody] UpdateBookingStatusRequest request,
        CancellationToken ct) =>
        FromResult(
            await bookingService.UpdateStatusAsync(id, request, ct),
            "Booking status updated successfully.");

    [HttpPost]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ApiResponse<CreateBookingResponse>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create(
        [FromBody] BookingCreateRequest request,
        [FromHeader(Name = "Idempotency-Key")] Guid? idempotencyKey,
        [FromHeader(Name = CourtSelectionIdentity.GuestHeader)] string? guestToken,
        CancellationToken ct)
    {
        var owner = request.SelectionHoldId is null ? null : selectionIdentity.Resolve(request.OwnerSessionId, guestToken);
        if (request.SelectionHoldId is not null && owner is null) return Unauthorized();
        var result = await bookingService.CreateAsync(request, idempotencyKey, ct, owner?.SubjectId);
        if (result.IsSuccess)
        {
            var eventName = string.Equals(result.Value.Status, "CONFIRMED", StringComparison.OrdinalIgnoreCase)
                ? CourtSelectionPublisher.SlotsBooked : CourtSelectionPublisher.Invalidated;
            await Task.WhenAll(request.Details.Select(detail => detail.BookingDate).Distinct()
                .Select(date => publisher.PublishAsync(new(request.BranchId, date), eventName)));
        }
        return result.IsSuccess
            ? Created(result.Value, nameof(Get), new { id = result.Value.BookingId }, "Booking created successfully.")
            : Error(result.Error);
    }

    [HttpPost("calculate-price")]
    [Permission("booking.create")]
    [ProducesResponseType(typeof(ApiResponse<CalculateBookingPriceResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> CalculatePrice(
        [FromBody] CalculateBookingPriceRequest request,
        CancellationToken cancellationToken)
    {
        var result = await bookingService.CalculatePriceAsync(request, cancellationToken);
        return result.IsSuccess
            ? Success(result.Value, "Price calculated successfully.")
            : Error(result.Error);
    }

    [HttpGet("my-bookings")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<MyBookingResponse>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetMyBookings(CancellationToken cancellationToken)
    {
        var result = await bookingService.GetMyBookingsAsync(cancellationToken);
        return FromResult(result);
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, UpdateBookingRequest request, CancellationToken ct) => FromResult(await courtStatusService.UpdateBookingAsync(id, request, ct));

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken ct) => FromResult(await courtStatusService.CancelBookingAsync(id, ct), "Booking cancelled successfully.");

    [HttpPut("{id:guid}/cash-schedule")]
    [Permission("booking.update")]
    public Task<IActionResult> ChangeCashSchedule(Guid id, ChangeCashScheduleRequest request, CancellationToken ct) =>
        SaveCashScheduleAsync(id, request, "booking.update", ct);

    [HttpDelete("{id:guid}/cash-schedule")]
    [Permission("booking.cancel")]
    public Task<IActionResult> CancelCashSchedule(Guid id, CancellationToken ct) =>
        SaveCashScheduleAsync(id, null, "booking.cancel", ct);

    private async Task<IActionResult> SaveCashScheduleAsync(Guid id, ChangeCashScheduleRequest? change,
        string permission, CancellationToken ct)
    {
        if (currentUser.UserId is not Guid actorId) return Unauthorized();
        var booking = await bookingService.GetByIdAsync(id, ct);
        if (booking.IsFailure) return Error(booking.Error);

        await branchAuthorization.EnsureCanAccessAsync(actorId, booking.Value.BranchId, permission, ct);
        var result = await bookingService.ChangeCashScheduleAsync(booking.Value, actorId, change, ct);
        if (result.IsSuccess)
        {
            await Task.WhenAll(booking.Value.Details.Select(detail => detail.BookingDate).Distinct()
                .Select(date => publisher.PublishAsync(new(booking.Value.BranchId, date), CourtSelectionPublisher.Invalidated)));
        }

        return FromResult(result);
    }

    [HttpGet("{id:guid}/counter-payment/qr")]
    [Permission("payment.create")]
    public async Task<IActionResult> GetCounterPaymentQr(Guid id, [FromServices] IOptions<SePayOptions> options,
        [FromServices] ISePayQrUrlBuilder qr, CancellationToken ct)
    {
        if (currentUser.UserId is not Guid actorId) return Unauthorized();
        var booking = await bookingService.GetByIdAsync(id, ct);
        if (booking.IsFailure) return Error(booking.Error);
        await branchAuthorization.EnsureCanAccessAsync(actorId, booking.Value.BranchId, "payment.create", ct);

        var remaining = booking.Value.TotalAmount - booking.Value.PaidAmount;
        if (remaining <= 0 || decimal.Truncate(remaining) != remaining ||
            booking.Value.BookingStatus.ToUpperInvariant() is not ("PENDING" or "CONFIRMED" or "CHECKED_IN"))
            return Error(new("Booking.StatusConflict", "Lịch này không còn số tiền cần thu."));
        var settings = options.Value;
        if (!settings.IsConfigured)
            return Error(new("Payment.SePayNotConfigured", "Chưa cấu hình tài khoản nhận chuyển khoản."));

        return Success(new {
            Amount = remaining, PaymentCode = booking.Value.BookingCode,
            QrUrl = qr.Build((long)remaining, booking.Value.BookingCode, settings),
            settings.BankCode, settings.BankAccountNumber, settings.AccountHolderName
        });
    }

    [HttpGet("{id:guid}/counter-payment/status")]
    [Permission("payment.create")]
    public async Task<IActionResult> GetCounterPaymentStatus(Guid id, CancellationToken ct)
    {
        if (currentUser.UserId is not Guid actorId) return Unauthorized();
        var booking = await bookingService.GetByIdAsync(id, ct);
        if (booking.IsFailure) return Error(booking.Error);
        await branchAuthorization.EnsureCanAccessAsync(actorId, booking.Value.BranchId, "payment.create", ct);

        return Success(new { IsPaid = booking.Value.PaidAmount >= booking.Value.TotalAmount });
    }

    [HttpPost("{id:guid}/counter-payment")]
    [Permission("payment.create")]
    public async Task<IActionResult> CollectCounterPayment(Guid id, CollectBookingPaymentRequest request, CancellationToken ct)
    {
        if (currentUser.UserId is not Guid actorId) return Unauthorized();
        var booking = await bookingService.GetByIdAsync(id, ct);
        if (booking.IsFailure) return Error(booking.Error);
        await branchAuthorization.EnsureCanAccessAsync(actorId, booking.Value.BranchId, "payment.create", ct);
        var result = await bookingService.CollectCounterPaymentAsync(booking.Value, actorId, request, ct);
        if (result.IsSuccess)
        {
            await Task.WhenAll(booking.Value.Details.Select(detail => detail.BookingDate).Distinct()
                .Select(date => publisher.PublishAsync(new(booking.Value.BranchId, date), CourtSelectionPublisher.Invalidated)));
        }
        return FromResult(result);
    }
}
