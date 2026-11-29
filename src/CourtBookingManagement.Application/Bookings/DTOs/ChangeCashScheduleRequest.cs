namespace CourtBookingManagement.Application.Bookings.DTOs;

public sealed record ChangeCashScheduleRequest(Guid DetailId, Guid CourtId, TimeOnly StartTime, TimeOnly EndTime,
    string CustomerName, string PhoneNumber);
