using CourtBookingManagement.Application.Notifications.Models;
using Dapper;

namespace CourtBookingManagement.Infrastructure.Repositories;

public sealed partial class NotificationRepository
{
    private const string BookingInbox = """
        FROM notification.notification_recipients r
        JOIN notification.notifications n ON n.id = r.notification_id
        WHERE r.recipient_user_id = @UserId
          AND EXISTS (SELECT 1 FROM notification.branch_recipients(n.branch_id, 'notification.view') s
                      WHERE s.user_id = @UserId)
        """;

    private const string BookingFilters = """
          AND (CAST(@BranchId AS uuid) IS NULL OR n.branch_id = @BranchId)
          AND (CAST(@Type AS text) IS NULL OR n.type = @Type)
          AND (CAST(@IsRead AS boolean) IS NULL OR (r.read_at IS NOT NULL) = @IsRead)
          AND (CAST(@FromDate AS date) IS NULL OR (n.occurred_at AT TIME ZONE 'Asia/Ho_Chi_Minh')::date >= @FromDate)
          AND (CAST(@ToDate AS date) IS NULL OR (n.occurred_at AT TIME ZONE 'Asia/Ho_Chi_Minh')::date <= @ToDate)
          AND (CAST(@Search AS text) IS NULL OR strpos(lower(concat_ws(' ', n.title, n.message, n.data->>'bookingCode',
               n.data->>'branchName', n.data->>'courtName')), lower(@Search)) > 0)
        """;

    private const string BookingColumns = """
        SELECT n.id AS Id, n.type AS NotificationType, n.title AS Title, n.message AS Message,
            n.branch_id AS BranchId, n.data->>'branchName' AS BranchName, n.booking_id AS BookingId,
            n.data->>'bookingCode' AS BookingCode, n.data->>'courtName' AS CourtName,
            n.data->>'bookingDate' AS BookingDate, n.data->>'startTime' AS StartTime,
            n.data->>'endTime' AS EndTime, n.data->>'customerDisplayName' AS CustomerDisplayName,
            (n.data->>'totalAmount')::numeric AS TotalAmount, n.data->>'paymentMethod' AS PaymentMethod,
            n.occurred_at AS CreatedAt, r.read_at IS NOT NULL AS IsRead, r.read_at AS ReadAt
        """;

    public async Task<BookingNotificationPage> ListBookingsAsync(Guid userId, BookingNotificationQuery request, CancellationToken ct)
    {
        var direction = request.SortDirection == "asc" ? "ASC" : "DESC";
        var sql = $"""
            {BookingColumns}
            {BookingInbox}
            {BookingFilters}
            ORDER BY n.occurred_at {direction}, n.id {direction} LIMIT @PageSize OFFSET @Offset;
            SELECT count(*) {BookingInbox} {BookingFilters};
            SELECT count(*) AS Total, count(*) FILTER (WHERE r.read_at IS NULL) AS Unread {BookingInbox};
            """;
        using var connection = sqlConnectionFactory.CreateConnection();
        using var results = await connection.QueryMultipleAsync(new CommandDefinition(sql, new
        {
            UserId = userId, request.BranchId, Type = request.NotificationType, request.IsRead,
            FromDate = request.FromDate?.ToDateTime(TimeOnly.MinValue),
            ToDate = request.ToDate?.ToDateTime(TimeOnly.MinValue),
            Search = string.IsNullOrWhiteSpace(request.Search) ? null : request.Search.Trim(),
            request.PageSize, Offset = ((long)request.Page - 1) * request.PageSize
        }, cancellationToken: ct));

        var items = (await results.ReadAsync<BookingNotification>()).AsList();
        var total = await results.ReadSingleAsync<long>();
        var counts = await results.ReadSingleAsync<InboxCounts>();
        return new(items, request.Page, request.PageSize, total, (total + request.PageSize - 1) / request.PageSize,
            counts.Unread, counts.Total);
    }

    public async Task<long> CountUnreadBookingsAsync(Guid userId, CancellationToken ct)
    {
        using var connection = sqlConnectionFactory.CreateConnection();
        return await connection.ExecuteScalarAsync<long>(new CommandDefinition(
            $"SELECT count(*) {BookingInbox} AND r.read_at IS NULL", new { UserId = userId }, cancellationToken: ct));
    }

    public async Task<Guid?> GetInboxBookingAsync(Guid userId, Guid notificationId, CancellationToken ct)
    {
        using var connection = sqlConnectionFactory.CreateConnection();
        return await connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition($"""
            SELECT n.booking_id {BookingInbox} AND n.id = @NotificationId
              AND EXISTS (SELECT 1 FROM notification.branch_recipients(n.branch_id, 'booking.view') s
                          WHERE s.user_id = @UserId)
            """, new { UserId = userId, NotificationId = notificationId }, cancellationToken: ct));
    }

    public async Task<BookingNotificationRead?> ReadOneBookingAsync(Guid userId, Guid noticeId, CancellationToken ct)
    {
        using var connection = sqlConnectionFactory.CreateConnection();
        return await connection.QuerySingleOrDefaultAsync<BookingNotificationRead>(new CommandDefinition($"""
            UPDATE notification.notification_recipients item SET read_at = COALESCE(item.read_at, clock_timestamp())
            WHERE item.recipient_user_id = @UserId AND item.notification_id IN (
                SELECT n.id {BookingInbox} AND n.id = @NoticeId
                  AND EXISTS (SELECT 1 FROM notification.branch_recipients(n.branch_id, 'notification.mark-read') s
                              WHERE s.user_id = @UserId))
            RETURNING item.notification_id AS NotificationId, item.read_at AS ReadAt
            """, new { UserId = userId, NoticeId = noticeId }, cancellationToken: ct));
    }

    public async Task<int> ReadBookingBatchAsync(Guid userId, Guid[]? ids, BookingNotificationReadAll? filter, CancellationToken ct)
    {
        var permission = ids is null ? "notification.manage-own" : "notification.mark-read";
        using var connection = sqlConnectionFactory.CreateConnection();
        return await connection.ExecuteAsync(new CommandDefinition($"""
            UPDATE notification.notification_recipients item SET read_at = clock_timestamp()
            WHERE item.recipient_user_id = @UserId AND item.read_at IS NULL AND item.notification_id IN (
                SELECT n.id {BookingInbox}
                  AND (CAST(@Ids AS uuid[]) IS NULL OR n.id = ANY(@Ids))
                  AND (CAST(@BranchId AS uuid) IS NULL OR n.branch_id = @BranchId)
                  AND (CAST(@Type AS text) IS NULL OR n.type = @Type)
                  AND (CAST(@Before AS timestamptz) IS NULL OR n.occurred_at <= @Before)
                  AND EXISTS (SELECT 1 FROM notification.branch_recipients(n.branch_id, @Permission) s
                              WHERE s.user_id = @UserId))
            """, new
        {
            UserId = userId, Ids = ids, BranchId = filter?.BranchId, Type = filter?.NotificationType,
            Before = filter?.Before?.UtcDateTime, Permission = permission
        }, cancellationToken: ct));
    }

    private sealed record InboxCounts(long Total, long Unread);
}

