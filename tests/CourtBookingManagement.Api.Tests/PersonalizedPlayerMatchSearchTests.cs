using CourtBookingManagement.Application.Abstractions.Data;
using CourtBookingManagement.Application.Bookings.Interfaces;
using CourtBookingManagement.Application.Matching.Models;
using CourtBookingManagement.Application.Matching.Models.Requests;
using CourtBookingManagement.Application.Matching.Repositories;
using CourtBookingManagement.Application.Matching.Services;
using CourtBookingManagement.Application.Matching.Validators;
using FluentValidation;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace CourtBookingManagement.Api.Tests;

public sealed class PersonalizedPlayerMatchSearchTests
{
    [Theory]
    [InlineData("FEMALE", 100)]
    [InlineData("MALE", 80)]
    public async Task RanksRoomsUsingExplicitPreferencesWithoutReadingProfile(string preferredGender, int expectedScore)
    {
        var userId = Guid.NewGuid();
        var preferredBranch = Guid.NewGuid();
        var bestRoom = new PersonalizedMatchCandidate
        {
            RoomId = Guid.NewGuid(),
            BranchId = preferredBranch,
            GenderPolicy = "SPECIFIC",
            RequiredGender = "FEMALE",
            RequiredPlayerCount = 4
        };
        var candidates = Enumerable.Range(0, 300)
            .Select(_ => new PersonalizedMatchCandidate
            {
                RoomId = Guid.NewGuid(),
                BranchId = Guid.NewGuid(),
                GenderPolicy = "ANY",
                RequiredPlayerCount = 4
            })
            .Append(bestRoom)
            .ToArray();

        var repository = new Mock<IPlayerMatchRepository>(MockBehavior.Strict);
        repository.Setup(repo => repo.BranchesExistAsync(It.IsAny<IReadOnlyList<Guid>>(), CancellationToken.None))
            .ReturnsAsync(true);
        repository.Setup(repo => repo.SearchPersonalizedCandidatesAsync(
                userId, It.IsAny<PlayerMatchScoringCriteriaRequest>(), null, CancellationToken.None))
            .ReturnsAsync(candidates);

        var profiles = new Mock<IPlayerMatchingProfileService>(MockBehavior.Strict);
        var service = new PlayerMatchService(
            repository.Object,
            Mock.Of<IBookingRepository>(),
            Mock.Of<IValidator<CreatePlayerMatchRequest>>(),
            Mock.Of<IValidator<PlayerMatchDraftRequest>>(),
            Mock.Of<IValidator<PlayerMatchSearchRequest>>(),
            new PlayerMatchScoringCriteriaRequestValidator(),
            profiles.Object,
            Mock.Of<ISqlConnectionFactory>(),
            NullLogger<PlayerMatchService>.Instance);

        var result = await service.SearchPersonalizedAsync(new PersonalizedPlayerMatchSearchRequest
        {
            BranchIds = [preferredBranch],
            GenderPreference = preferredGender,
            PageSize = 1,
            Preferences = new PlayerMatchPreferenceWeights
            {
                BranchWeight = 8,
                GenderWeight = 2,
                SkillWeight = 0,
                TimeWeight = 0
            }
        }, userId, CancellationToken.None);

        Assert.True(result.IsSuccess);
        var topRoom = Assert.Single(result.Value.Data.Items);
        Assert.Equal(bestRoom.RoomId, topRoom.RoomId);
        Assert.Equal(100m, topRoom.ScoreBreakdown.BranchScore);
        Assert.Equal(preferredGender == "FEMALE" ? 100m : 0m, topRoom.ScoreBreakdown.GenderScore);
        Assert.Equal((decimal)expectedScore, topRoom.MatchScore);
        Assert.Equal(301, result.Value.Metadata.TotalCount);
    }
}
