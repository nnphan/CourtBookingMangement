using CourtBookingManagement.Application.Common.Constants;
using CourtBookingManagement.Application.Matching.Models;

namespace CourtBookingManagement.Application.Matching.Services;

public static class MatchScoreCalculator
{
    public static decimal CalculateSkillScore(string? userLevel, string? roomLevel)
    {
        var userIndex = Array.IndexOf(SkillLevels.All, Normalize(userLevel));
        var roomIndex = Array.IndexOf(SkillLevels.All, Normalize(roomLevel));
        if (userIndex < 0 || roomIndex < 0)
        {
            return 0m;
        }

        return Math.Abs(userIndex - roomIndex) switch
        {
            0 => 100m,
            1 => 70m,
            2 => 40m,
            _ => 10m
        };
    }

    public static decimal CalculateTimeScore(TimeOnly? searchStart, TimeOnly? searchEnd, TimeOnly roomStart, TimeOnly roomEnd)
    {
        if (searchStart is not TimeOnly start || searchEnd is not TimeOnly end
            || start >= end || roomStart >= roomEnd)
        {
            return 0m;
        }

        var overlapStart = Math.Max(start.Ticks, roomStart.Ticks);
        var overlapEnd = Math.Min(end.Ticks, roomEnd.Ticks);
        if (overlapEnd <= overlapStart)
        {
            return 0m;
        }

        var unionStart = Math.Min(start.Ticks, roomStart.Ticks);
        var unionEnd = Math.Max(end.Ticks, roomEnd.Ticks);
        return (overlapEnd - overlapStart) * 100m / (unionEnd - unionStart);
    }

    public static decimal CalculateDateScore(DateOnly? preferredDate, DateOnly matchDate) =>
        preferredDate == matchDate ? 100m : 0m;

    public static decimal CalculateBranchScore(IReadOnlyList<Guid> searchBranchIds, Guid roomBranchId) =>
        roomBranchId != Guid.Empty && searchBranchIds.Contains(roomBranchId) ? 100m : 0m;

    public static decimal CalculateGenderScore(string? userGender, string? roomGender)
    {
        var desiredGender = Normalize(userGender);
        var preference = Normalize(roomGender);
        if (desiredGender is GenderPreferences.Both or "ANY" || preference is GenderPreferences.Both or "ANY")
        {
            return 100m;
        }

        return (preference is GenderPreferences.Male or GenderPreferences.Female or "OTHER")
            && preference == desiredGender ? 100m : 0m;
    }

    public static decimal CalculateMatchScore(
        decimal skillScore,
        decimal timeScore,
        decimal branchScore,
        decimal genderScore,
        PlayerMatchPreferenceWeights weights,
        decimal dateScore = 0m)
    {
        if (!AreWeightsValid(weights))
        {
            throw new ArgumentException("Weights must be between 0 and 10 with a positive total.", nameof(weights));
        }

        var weightedSum = skillScore * weights.SkillWeight
            + timeScore * weights.TimeWeight
            + branchScore * weights.BranchWeight
            + genderScore * weights.GenderWeight
            + dateScore * weights.DateWeight;

        return Math.Clamp(
            weightedSum / GetWeightTotal(weights),
            0m,
            100m);
    }

    public static decimal GetWeightTotal(PlayerMatchPreferenceWeights weights) =>
        weights.DateWeight + weights.SkillWeight + weights.TimeWeight + weights.BranchWeight + weights.GenderWeight;

    public static bool AreWeightsValid(PlayerMatchPreferenceWeights weights) =>
        AreWeightsInRange(weights) && GetWeightTotal(weights) > 0m;

    public static bool AreWeightsInRange(PlayerMatchPreferenceWeights weights) =>
        weights.DateWeight is >= 0m and <= 10m
        && weights.SkillWeight is >= 0m and <= 10m
        && weights.TimeWeight is >= 0m and <= 10m
        && weights.BranchWeight is >= 0m and <= 10m
        && weights.GenderWeight is >= 0m and <= 10m;

    public static decimal CalculateContribution(decimal score, decimal weight, decimal totalWeight) =>
        score * weight / totalWeight;

    private static string? Normalize(string? value) => value?.Trim().ToUpperInvariant();
}
