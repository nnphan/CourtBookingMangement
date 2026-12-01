namespace CourtBookingManagement.Application.Notifications.Models;

public sealed record BookingNotification(
    Guid Id, string NotificationType, string Title, string Message,
    Guid BranchId, string BranchName, Guid BookingId, string BookingCode,
    string CourtName, string? BookingDate, string? StartTime, string? EndTime,
    string CustomerDisplayName, decimal TotalAmount, string? PaymentMethod,
    DateTime CreatedAt, bool IsRead, DateTime? ReadAt);

public sealed record BookingNotificationPage(
    IReadOnlyList<BookingNotification> Items, int Page, int PageSize, long TotalItems,
    long TotalPages, long UnreadCount, long TotalInbox);

public sealed record BookingNotificationQuery(
    Guid? BranchId, bool? IsRead, string? NotificationType, DateOnly? FromDate, DateOnly? ToDate,
    string? Search, string? SortDirection, int Page = 1, int PageSize = 20)
{
    public bool IsValid => Page > 0 && PageSize is >= 1 and <= 100
        && (SortDirection is null or "asc" or "desc")
        && (NotificationType is null or "BOOKING_CONFIRMED")
        && (Search?.Length ?? 0) <= 200
        && !(FromDate.HasValue && ToDate.HasValue && FromDate > ToDate);
}

public sealed record BookingNotificationRead(Guid NotificationId, DateTime ReadAt);
public sealed record BookingNotificationBatch(Guid[]? NotificationIds);
public sealed record BookingNotificationReadAll(Guid? BranchId, string? NotificationType, DateTimeOffset? Before);
public sealed record BookingNotificationUnread(long UnreadCount);
public sealed record BookingNotificationChanged(int UpdatedCount);
