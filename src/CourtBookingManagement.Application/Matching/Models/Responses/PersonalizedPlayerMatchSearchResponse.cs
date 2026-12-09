using CourtBookingManagement.Application.Matching.Models;

namespace CourtBookingManagement.Application.Matching.Models.Responses;

public sealed class PersonalizedPlayerMatchSearchResponse
{
    public IReadOnlyList<PersonalizedPlayerMatchResponse> Items { get; set; } = [];

    public required PlayerMatchPreferenceWeights AppliedWeights { get; set; }
}
