using CourtBookingManagement.Application.Matching.Models;

namespace CourtBookingManagement.Application.Matching.Models.Responses;

public sealed class PersonalizedPlayerMatchSearchResponse
{
    public IReadOnlyList<PersonalizedPlayerMatchResponse> Items { get; set; } = [];

    public PlayerMatchPreferenceWeights AppliedWeights { get; set; } = new()
    {
        DateWeight = 20,
        SkillWeight = 20,
        TimeWeight = 20,
        BranchWeight = 20,
        GenderWeight = 20
    };

    public bool CandidateLimitReached { get; set; }
}
