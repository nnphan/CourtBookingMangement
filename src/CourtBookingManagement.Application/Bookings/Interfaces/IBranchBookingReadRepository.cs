using CourtBookingManagement.Application.Bookings.DTOs;

namespace CourtBookingManagement.Application.Bookings.Interfaces;

public interface IBranchBookingReadRepository
{
    Task<BranchBookingListResult> SearchAsync(
        Guid userId, Guid branchId, BranchBookingFilter filter, CancellationToken cancellationToken);

    Task<BranchBookingListItem?> GetAsync(
        Guid userId, Guid branchId, Guid bookingId, CancellationToken cancellationToken);
}
