namespace CourtBookingManagement.Application.Bookings.DTOs;

public sealed record BranchBookingFilter(
    DateOnly FromInclusive,
    DateOnly ToExclusive,
    int Page,
    int PageSize,
    string? Status,
    string? PaymentMethod,
    string? Search,
    bool Ascending);

public sealed record BranchBookingSlot(
    Guid BookingDetailId, Guid CourtId, string CourtName, DateOnly BookingDate,
    TimeOnly StartTime, TimeOnly EndTime, string Status);

public sealed record BranchBookingListItem(
    Guid BookingId, string BookingCode, DateTimeOffset CreatedAt, Guid BranchId,
    string BranchName, string? CustomerName, IReadOnlyList<BranchBookingSlot> Slots,
    decimal TotalAmount, decimal? RevenueAmount, string Currency, string? PaymentMethod,
    string BookingStatus, string PaymentStatus = "UNPAID");

public sealed record BranchBookingSummary(long TotalBookings, decimal TotalAmount, decimal? RevenueAmount);

public sealed record BranchBookingListResult(
    IReadOnlyCollection<BranchBookingListItem> Items, BranchBookingSummary Summary);
