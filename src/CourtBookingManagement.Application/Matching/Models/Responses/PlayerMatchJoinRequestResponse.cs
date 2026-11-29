using CourtBookingManagement.Application.Common.Constants;

namespace CourtBookingManagement.Application.Matching.Models.Responses;

public sealed class PlayerMatchJoinRequestResponse
{
    public Guid RequestId { get; init; }

    public Guid MatchId { get; init; }

    public Guid UserId { get; init; }

    public string? FullName { get; init; }

    public string? PhoneNumber { get; init; }

    public int? CurrentRating { get; init; }

    public string? SkillLevel => CurrentRating is int rating ? SkillLevels.FromRating(rating) : null;

    public string? Gender { get; init; }

    public string? PreferredStartTime { get; init; }

    public string? PreferredEndTime { get; init; }

    public string Status { get; init; } = string.Empty;

    public DateTime RequestedAt { get; init; }

    public string? Message { get; init; }

    public string? RejectionReason { get; init; }
}
