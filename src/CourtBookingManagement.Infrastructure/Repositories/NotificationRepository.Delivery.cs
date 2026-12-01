using System.Data.Common;
using Dapper;

namespace CourtBookingManagement.Infrastructure.Repositories;

public sealed partial class NotificationRepository
{
    public async Task<Guid[]> ClaimBookingEventsAsync(CancellationToken ct)
    {
        using var connection = sqlConnectionFactory.CreateConnection();
        var events = await connection.QueryAsync<Guid>(new CommandDefinition("""
            WITH claim AS (
                SELECT booking_id FROM notification.booking_confirmed_outbox
                WHERE published_at IS NULL AND retry_at <= clock_timestamp()
                ORDER BY occurred_at, booking_id LIMIT 10 FOR UPDATE SKIP LOCKED
            )
            UPDATE notification.booking_confirmed_outbox o
            SET retry_at = clock_timestamp() + interval '2 minutes'
            FROM claim WHERE o.booking_id = claim.booking_id
            RETURNING o.booking_id;
            """, cancellationToken: ct));
        return events.ToArray();
    }

    public async Task<IReadOnlyList<BookingNotificationDelivery>> MaterializeBookingEventAsync(Guid bookingId, CancellationToken ct)
    {
        await using var connection = (DbConnection)sqlConnectionFactory.CreateConnection();
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        var args = new { BookingId = bookingId };
        await connection.ExecuteAsync(new CommandDefinition("""
            WITH inserted AS (
                INSERT INTO notification.notifications (type, branch_id, booking_id, title, message, data, occurred_at)
                SELECT 'BOOKING_CONFIRMED', b.branch_id, b.id,
                       U&'C\00F3 \0111\01A1n \0111\1EB7t s\00E2n m\1EDBi',
                       concat_ws(' ', coalesce(b.contact_name, customer.full_name, ''),
                           U&'\0111\00E3 \0111\1EB7t', coalesce(slot.court_name, branch.name),
                           CASE WHEN slot.booking_date IS NOT NULL
                               THEN concat(left(slot.start_time::text, 5), ' - ', left(slot.end_time::text, 5),
                                           ', ', to_char(slot.booking_date, 'DD/MM/YYYY')) END,
                           '(' || b.booking_code || ')'),
                       jsonb_build_object('branchName', branch.name, 'bookingCode', b.booking_code,
                           'courtId', slot.court_id, 'courtName', coalesce(slot.court_name, ''),
                           'bookingDate', slot.booking_date, 'startTime', slot.start_time, 'endTime', slot.end_time,
                           'customerDisplayName', coalesce(b.contact_name, customer.full_name, ''),
                           'totalAmount', b.total_amount, 'paymentMethod', b.payment_method),
                       event.occurred_at
                FROM notification.booking_confirmed_outbox event
                JOIN booking.bookings b ON b.id = event.booking_id
                JOIN core.branches branch ON branch.id = b.branch_id
                LEFT JOIN customer.customers customer ON customer.id = b.customer_id
                LEFT JOIN LATERAL (
                    SELECT d.court_id, c.name AS court_name, d.booking_date, d.start_time, d.end_time
                    FROM booking.booking_details d JOIN core.courts c ON c.id = d.court_id
                    WHERE d.booking_id = b.id ORDER BY d.booking_date, d.start_time, d.id LIMIT 1
                ) slot ON true
                WHERE event.booking_id = @BookingId
                ON CONFLICT (type, booking_id) DO NOTHING
                RETURNING id, branch_id
            )
            INSERT INTO notification.notification_recipients (notification_id, recipient_user_id)
            SELECT n.id, scope.user_id
            FROM inserted n CROSS JOIN LATERAL notification.branch_recipients(n.branch_id, 'notification.view') scope
            ON CONFLICT DO NOTHING;
            """, args, transaction, cancellationToken: ct));

        var deliveries = (await connection.QueryAsync<BookingNotificationDelivery>(new CommandDefinition("""
            SELECT n.id AS NotificationId, r.recipient_user_id AS UserId
            FROM notification.notifications n
            JOIN notification.notification_recipients r ON r.notification_id = n.id
            JOIN LATERAL notification.branch_recipients(n.branch_id, 'notification.view') s ON s.user_id = r.recipient_user_id
            WHERE n.type = 'BOOKING_CONFIRMED' AND n.booking_id = @BookingId
            """, args, transaction, cancellationToken: ct))).AsList();
        await transaction.CommitAsync(ct);
        return deliveries;
    }

    public async Task CompleteBookingEventAsync(Guid bookingId, CancellationToken ct)
    {
        using var connection = sqlConnectionFactory.CreateConnection();
        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE notification.booking_confirmed_outbox SET published_at = clock_timestamp()
            WHERE booking_id = @BookingId AND published_at IS NULL;
            """, new { BookingId = bookingId }, cancellationToken: ct));
    }
}

public sealed record BookingNotificationDelivery(Guid NotificationId, Guid UserId);
