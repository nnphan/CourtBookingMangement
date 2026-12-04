using System.Diagnostics;
using System.Text.Json;
using CourtBookingManagement.Application.Abstractions.Data;
using CourtBookingManagement.Application.Auth.Exceptions;
using CourtBookingManagement.Application.Bookings.DTOs;
using CourtBookingManagement.Application.Bookings.Interfaces;
using Dapper;
using Microsoft.Extensions.Logging;

namespace CourtBookingManagement.Infrastructure.Repositories;

public sealed class BranchBookingReadRepository(
    ISqlConnectionFactory connectionFactory,
    ILogger<BranchBookingReadRepository> logger) : IBranchBookingReadRepository
{
    private const int SlowQueryThresholdMs = 500;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private const string AuthorizedBranch = """
        authorized_branch AS MATERIALIZED (
            SELECT b.id, b.name
            FROM core.branches b
            JOIN auth.users u ON u.id = @UserId AND u.is_active AND u.deleted_at IS NULL
            WHERE b.id = @BranchId AND b.is_active AND b.deleted_at IS NULL
              AND EXISTS (
                  SELECT 1
                  FROM auth.roles r
                  JOIN auth.role_permissions rp ON rp.role_id = r.id
                  JOIN auth.permissions p ON p.id = rp.permission_id AND p.code = 'booking.view'
                  WHERE r.is_active AND r.deleted_at IS NULL
                    AND (
                        (r.code = 'BRANCH_OWNER' AND EXISTS (
                            SELECT 1 FROM core.owners o
                            WHERE o.id = b.owner_id AND o.user_id = u.id
                              AND o.is_active AND o.deleted_at IS NULL
                        ))
                        OR (r.code IN ('BRANCH_MANAGER', 'STAFF') AND EXISTS (
                            SELECT 1 FROM auth.branch_user_roles a
                            WHERE a.user_id = u.id AND a.branch_id = b.id AND a.role_id = r.id
                              AND a.is_active AND a.removed_at IS NULL
                        ))
                    )
              )
        )
        """;

    private const string PaymentStatus = "CASE WHEN b.paid_amount >= b.total_amount THEN 'PAID' ELSE 'UNPAID' END";

    private static readonly string BookingColumns = $"""
        b.id, b.booking_code, b.created_at, b.branch_id, branch.name AS branch_name,
               customer.display_name, b.total_amount, upper(b.status) AS booking_status,
               method.code AS payment_method, {PaymentStatus} AS payment_status,
               CASE WHEN lower(b.status) = 'refunded' OR EXISTS (
                   SELECT 1 FROM payment.payments p
                   JOIN payment.refunds r ON r.payment_id = p.id
                   WHERE p.booking_id = b.id AND r.processed_at IS NOT NULL
               ) THEN NULL ELSE b.paid_amount END AS revenue_amount
        """;

    private const string BookingSource = """
        FROM authorized_branch branch
        JOIN booking.bookings b ON b.branch_id = branch.id
        LEFT JOIN customer.customers c ON c.id = b.customer_id
        CROSS JOIN LATERAL (
            SELECT coalesce(nullif(btrim(b.contact_name), ''), nullif(btrim(c.full_name), '')) AS display_name
        ) customer
        CROSS JOIN LATERAL (
            SELECT CASE upper(btrim(b.payment_method))
                WHEN 'BANKTRANSFER' THEN 'BANK_TRANSFER'
                ELSE nullif(upper(btrim(b.payment_method)), '')
            END AS code
        ) method
        """;

    private const string BookingJson = """
        jsonb_build_object(
            'bookingId', selected.id, 'bookingCode', selected.booking_code, 'createdAt', selected.created_at,
            'branchId', selected.branch_id, 'branchName', selected.branch_name,
            'customerName', selected.display_name, 'slots', coalesce(slots.data, '[]'::jsonb),
            'totalAmount', selected.total_amount, 'revenueAmount', selected.revenue_amount,
            'currency', 'VND', 'paymentMethod', selected.payment_method, 'bookingStatus', selected.booking_status,
            'paymentStatus', selected.payment_status
        )
        """;

    private const string SlotJson = """
        SELECT jsonb_agg(jsonb_build_object(
            'bookingDetailId', d.id, 'courtId', d.court_id,
            'courtName', coalesce(nullif(court.name, ''), court.court_number::text),
            'bookingDate', d.booking_date,
            'startTime', to_char(d.booking_date + d.start_time, 'HH24:MI:SS'),
            'endTime', to_char(d.booking_date + d.end_time, 'HH24:MI:SS'),
            'status', upper(d.status)
        ) ORDER BY d.booking_date, d.start_time, d.id) AS data
        FROM booking.booking_details d
        JOIN core.courts court ON court.id = d.court_id AND court.branch_id = selected.branch_id
        WHERE d.booking_id = selected.id
        """;

    public async Task<BranchBookingListResult> SearchAsync(
        Guid userId, Guid branchId, BranchBookingFilter filter, CancellationToken cancellationToken)
    {
        // These are fixed SQL keywords selected from the validated sort option.
        var direction = filter.Ascending ? "ASC" : "DESC";
        var sql = $"""
            WITH {AuthorizedBranch}, matched AS MATERIALIZED (
                SELECT {BookingColumns}, slot.booking_date, slot.start_time
                {BookingSource}
                JOIN LATERAL (
                    SELECT d.booking_date, d.start_time
                    FROM booking.booking_details d
                    JOIN core.courts court ON court.id = d.court_id AND court.branch_id = b.branch_id
                    WHERE d.booking_id = b.id
                      AND d.booking_date >= @FromInclusive AND d.booking_date < @ToExclusive
                    ORDER BY d.booking_date {direction}, d.start_time {direction}, d.id
                    LIMIT 1
                ) slot ON true
                WHERE b.is_active AND b.deleted_at IS NULL
                  AND (@Status IS NULL OR CASE WHEN @Status IN ('paid', 'unpaid')
                      THEN lower({PaymentStatus}) = @Status ELSE lower(b.status) = @Status END)
                  AND (@PaymentMethod IS NULL OR method.code = @PaymentMethod)
                  AND (
                      @Search IS NULL
                      OR strpos(lower(b.booking_code), lower(@Search)) > 0
                      OR strpos(lower(customer.display_name), lower(@Search)) > 0
                      OR EXISTS (
                          SELECT 1 FROM booking.booking_details d
                          JOIN core.courts court ON court.id = d.court_id AND court.branch_id = b.branch_id
                          WHERE d.booking_id = b.id
                            AND d.booking_date >= @FromInclusive AND d.booking_date < @ToExclusive
                            AND strpos(lower(coalesce(nullif(court.name, ''), court.court_number::text)), lower(@Search)) > 0
                      )
                  )
            ), page AS (
                SELECT * FROM matched
                ORDER BY booking_date {direction}, start_time {direction}, id, created_at
                LIMIT @PageSize OFFSET @Offset
            )
            SELECT EXISTS(SELECT 1 FROM authorized_branch) AS IsAuthorized,
                   summary.total_bookings AS TotalBookings,
                   summary.total_amount AS TotalAmount,
                   summary.revenue_amount AS RevenueAmount,
                   coalesce(items.data, '[]'::jsonb)::text AS ItemsJson
            FROM (
                SELECT count(*) AS total_bookings, coalesce(sum(total_amount), 0) AS total_amount,
                       CASE WHEN count(*) = count(revenue_amount)
                            THEN coalesce(sum(revenue_amount), 0) END AS revenue_amount
                FROM matched
            ) summary
            CROSS JOIN LATERAL (
                SELECT jsonb_agg({BookingJson}
                    ORDER BY selected.booking_date {direction}, selected.start_time {direction},
                             selected.id, selected.created_at) AS data
                FROM page selected
                CROSS JOIN LATERAL (
                    {SlotJson}
                      AND d.booking_date >= @FromInclusive AND d.booking_date < @ToExclusive
                ) slots
            ) items;
            """;

        var parameters = new
        {
            UserId = userId,
            BranchId = branchId,
            filter.FromInclusive,
            filter.ToExclusive,
            filter.Status,
            filter.PaymentMethod,
            Search = string.IsNullOrEmpty(filter.Search) ? null : filter.Search,
            filter.PageSize,
            Offset = ((long)filter.Page - 1) * filter.PageSize
        };

        using var connection = connectionFactory.CreateConnection();
        var started = Stopwatch.GetTimestamp();
        ListRow row;
        try
        {
            row = await connection.QuerySingleAsync<ListRow>(new CommandDefinition(
                sql, parameters, cancellationToken: cancellationToken));
        }
        finally
        {
            var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (elapsed >= SlowQueryThresholdMs)
                logger.LogWarning("Branch booking list query took {ElapsedMilliseconds:F0} ms.", elapsed);
        }

        if (!row.IsAuthorized)
            throw new BranchAccessDeniedException();

        var items = JsonSerializer.Deserialize<BranchBookingListItem[]>(row.ItemsJson, JsonOptions)!;
        return new BranchBookingListResult(items, new BranchBookingSummary(row.TotalBookings, row.TotalAmount, row.RevenueAmount));
    }

    public async Task<BranchBookingListItem?> GetAsync(
        Guid userId, Guid branchId, Guid bookingId, CancellationToken cancellationToken)
    {
        var sql = $"""
            WITH {AuthorizedBranch}, selected AS (
                SELECT {BookingColumns}
                {BookingSource}
                WHERE b.is_active AND b.deleted_at IS NULL AND b.id = @BookingId
            )
            SELECT {BookingJson}::text
            FROM selected
            CROSS JOIN LATERAL (
                {SlotJson}
            ) slots;
            """;

        using var connection = connectionFactory.CreateConnection();
        var json = await connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
            sql, new { UserId = userId, BranchId = branchId, BookingId = bookingId },
            cancellationToken: cancellationToken));

        return json is null ? null : JsonSerializer.Deserialize<BranchBookingListItem>(json, JsonOptions);
    }

    private sealed record ListRow(bool IsAuthorized, long TotalBookings, decimal TotalAmount, decimal? RevenueAmount, string ItemsJson);
}
