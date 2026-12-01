using CourtBookingManagement.Api.Common.Responses;
using CourtBookingManagement.Api.Realtime;
using CourtBookingManagement.Application.Auth.Interfaces;
using CourtBookingManagement.Application.Bookings.DTOs;
using CourtBookingManagement.Application.Bookings.Interfaces;
using CourtBookingManagement.Application.Notifications.Models;
using CourtBookingManagement.Infrastructure.Auth;
using CourtBookingManagement.Infrastructure.Repositories;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace CourtBookingManagement.Api.Controllers;

[ApiController]
[Permission("notification.view")]
[Route("api/me/notifications")]
public sealed class BookingNotificationsController(
    NotificationRepository repository, ICurrentUserService currentUser, IBookingService bookings, NotificationPublisher publisher) : ApiControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<BookingNotificationPage>), 200)]
    public async Task<IActionResult> List([FromQuery] BookingNotificationQuery query, CancellationToken ct)
    {
        if (currentUser.UserId is not Guid userId) return Unauthorized();
        if (!query.IsValid) return Invalid("NOTIFICATION_FILTER_INVALID");
        return Success(await repository.ListBookingsAsync(userId, query, ct), "Notifications retrieved.");
    }

    [HttpGet("recent")]
    [ProducesResponseType(typeof(ApiResponse<BookingNotificationPage>), 200)]
    public Task<IActionResult> Recent([FromQuery] int limit = 8, CancellationToken ct = default) =>
        limit is < 1 or > 10
            ? Task.FromResult(Invalid("NOTIFICATION_FILTER_INVALID"))
            : List(new(null, null, null, null, null, null, null, PageSize: limit), ct);

    [HttpGet("unread-count")]
    [ProducesResponseType(typeof(ApiResponse<BookingNotificationUnread>), 200)]
    public async Task<IActionResult> Unread(CancellationToken ct)
    {
        if (currentUser.UserId is not Guid userId) return Unauthorized();
        return Success(new BookingNotificationUnread(await repository.CountUnreadBookingsAsync(userId, ct)), "Unread count retrieved.");
    }

    [HttpPost("{id:guid}/read")]
    [Permission("notification.mark-read")]
    [ProducesResponseType(typeof(ApiResponse<BookingNotificationRead>), 200)]
    public async Task<IActionResult> Read(Guid id, CancellationToken ct)
    {
        if (currentUser.UserId is not Guid userId) return Unauthorized();
        var result = await repository.ReadOneBookingAsync(userId, id, ct);
        if (result is null) return Missing();
        await publisher.ReadAsync(userId, ct);
        return Success(result, "Notification marked as read.");
    }

    [HttpPost("mark-read")]
    [Permission("notification.mark-read")]
    [ProducesResponseType(typeof(ApiResponse<BookingNotificationChanged>), 200)]
    public async Task<IActionResult> ReadBatch(BookingNotificationBatch request, CancellationToken ct)
    {
        if (currentUser.UserId is not Guid userId) return Unauthorized();
        if (request.NotificationIds is not { Length: >= 1 and <= 100 } ids || ids.Contains(Guid.Empty))
            return Invalid("NOTIFICATION_BATCH_LIMIT_EXCEEDED");
        var count = await repository.ReadBookingBatchAsync(userId, ids.Distinct().ToArray(), null, ct);
        if (count > 0) await publisher.ReadAsync(userId, ct);
        return Success(new BookingNotificationChanged(count), "Inbox updated.");
    }

    [HttpPost("read-all")]
    [Permission("notification.manage-own")]
    [ProducesResponseType(typeof(ApiResponse<BookingNotificationChanged>), 200)]
    public async Task<IActionResult> ReadAll(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] BookingNotificationReadAll? filter, CancellationToken ct)
    {
        if (currentUser.UserId is not Guid userId) return Unauthorized();
        if (filter?.NotificationType is not (null or "BOOKING_CONFIRMED"))
            return Invalid("NOTIFICATION_FILTER_INVALID");
        var count = await repository.ReadBookingBatchAsync(userId, null, filter, ct);
        if (count > 0) await publisher.ReadAsync(userId, ct);
        return Success(new BookingNotificationChanged(count), "Inbox updated.");
    }

    [HttpGet("{id:guid}/booking")]
    [Permission("booking.view")]
    [ProducesResponseType(typeof(ApiResponse<BookingDetailResponse>), 200)]
    public async Task<IActionResult> Booking(Guid id, CancellationToken ct)
    {
        if (currentUser.UserId is not Guid userId) return Unauthorized();
        var bookingId = await repository.GetInboxBookingAsync(userId, id, ct);
        if (bookingId is null) return Missing();
        return FromResult(await bookings.GetByIdAsync(bookingId.Value, ct), "Booking retrieved.");
    }

    private IActionResult Invalid(string code) =>
        BadRequest(new ApiErrorResponse(false, code, "Invalid notification request.", HttpContext.TraceIdentifier, DateTimeOffset.UtcNow));
    private IActionResult Missing() =>
        NotFound(new ApiErrorResponse(false, "NOTIFICATION_NOT_FOUND", "Notification not found.", HttpContext.TraceIdentifier, DateTimeOffset.UtcNow));
}
