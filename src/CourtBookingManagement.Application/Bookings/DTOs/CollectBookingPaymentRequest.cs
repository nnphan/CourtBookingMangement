namespace CourtBookingManagement.Application.Bookings.DTOs;

public sealed record CollectBookingPaymentRequest(string Method, decimal AmountDue, decimal? CashTendered, string? Note);
