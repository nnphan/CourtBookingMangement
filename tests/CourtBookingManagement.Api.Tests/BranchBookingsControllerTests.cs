using CourtBookingManagement.Api.Common.Responses;
using CourtBookingManagement.Api.Controllers;
using CourtBookingManagement.Application.Auth.Interfaces;
using CourtBookingManagement.Application.Bookings.DTOs;
using CourtBookingManagement.Application.Bookings.Interfaces;
using FluentValidation;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Xunit;

namespace CourtBookingManagement.Api.Tests;

public sealed class BranchBookingsControllerTests
{
    [Theory]
    [InlineData("day", "2028-02-29", "2028-02-29", "2028-03-01")]
    [InlineData("week", "2027-01-03", "2026-12-28", "2027-01-04")]
    [InlineData("month", "2026-12-31", "2026-12-01", "2027-01-01")]
    public async Task SearchUsesPlayDateRangeAndPreservesSummaryOnAnEmptyPage(
        string period, string date, string from, string to)
    {
        var userId = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        var currentUser = new Mock<ICurrentUserService>();
        currentUser.SetupGet(user => user.UserId).Returns(userId);
        var repository = new Mock<IBranchBookingReadRepository>(MockBehavior.Strict);
        var filter = new BranchBookingFilter(
            DateOnly.ParseExact(from, "yyyy-MM-dd"), DateOnly.ParseExact(to, "yyyy-MM-dd"),
            4, 20, "confirmed", "CASH", "Sân 02", true);
        var summary = new BranchBookingSummary(21, 500_000m, 0m);
        using var cancellation = new CancellationTokenSource();
        repository.Setup(repo => repo.SearchAsync(userId, branchId, filter, cancellation.Token))
            .ReturnsAsync(new BranchBookingListResult([], summary));
        var controller = new BranchBookingsController(currentUser.Object, repository.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var result = await controller.Search(branchId, new BranchBookingListRequest
        {
            Period = period, Date = date, Page = 4, Status = " CONFIRMED ",
            PaymentMethod = "cash", Search = " Sân 02 ", Sort = "playDateAsc"
        }, cancellation.Token);

        var response = Assert.IsType<ApiResponse<BranchBookingPage>>(Assert.IsType<OkObjectResult>(result).Value);
        var page = Assert.IsType<BranchBookingPage>(response.Data);
        Assert.Empty(page.Items);
        Assert.Equal(21L, page.TotalRecords);
        Assert.Equal(2, page.TotalPages);
        Assert.Equal(4, page.PageNumber);
        Assert.Equal(summary, page.Summary);
        repository.VerifyAll();
    }

    [Fact]
    public async Task SearchRejectsAnUnrecognizedSortBeforeQuerying()
    {
        var currentUser = new Mock<ICurrentUserService>();
        currentUser.SetupGet(user => user.UserId).Returns(Guid.NewGuid());
        var repository = new Mock<IBranchBookingReadRepository>(MockBehavior.Strict);
        var controller = new BranchBookingsController(currentUser.Object, repository.Object);

        await Assert.ThrowsAsync<ValidationException>(() => controller.Search(Guid.NewGuid(),
            new BranchBookingListRequest { Sort = "bookingCode" }, CancellationToken.None));
        repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GetPassesTheActorAndBothRouteIdsAndReturnsEverySlot()
    {
        var userId = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        var bookingId = Guid.NewGuid();
        BranchBookingSlot[] slots =
        [
            new(Guid.NewGuid(), Guid.NewGuid(), "Court 1", new DateOnly(2026, 12, 1),
                new TimeOnly(23, 0), new TimeOnly(23, 30), "CONFIRMED"),
            new(Guid.NewGuid(), Guid.NewGuid(), "Court 2", new DateOnly(2026, 12, 2),
                new TimeOnly(0, 0), new TimeOnly(1, 0), "CONFIRMED")
        ];
        var booking = new BranchBookingListItem(bookingId, "BK123", DateTimeOffset.UnixEpoch,
            branchId, "Branch A", null, slots, 100_000m, 0m, "VND", "CASH", "CONFIRMED");
        var currentUser = new Mock<ICurrentUserService>();
        currentUser.SetupGet(user => user.UserId).Returns(userId);
        var repository = new Mock<IBranchBookingReadRepository>(MockBehavior.Strict);
        using var cancellation = new CancellationTokenSource();
        repository.Setup(repo => repo.GetAsync(userId, branchId, bookingId, cancellation.Token))
            .ReturnsAsync(booking);
        var controller = new BranchBookingsController(currentUser.Object, repository.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var result = await controller.Get(branchId, bookingId, cancellation.Token);

        var response = Assert.IsType<ApiResponse<BranchBookingListItem>>(
            Assert.IsType<OkObjectResult>(result).Value);
        Assert.Same(booking, response.Data);
        repository.VerifyAll();
    }

    [Fact]
    public async Task GetReturnsTheGenericNotFoundEnvelopeForAnInvisibleBooking()
    {
        var currentUser = new Mock<ICurrentUserService>();
        var userId = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        var bookingId = Guid.NewGuid();
        currentUser.SetupGet(user => user.UserId).Returns(userId);
        var repository = new Mock<IBranchBookingReadRepository>(MockBehavior.Strict);
        repository.Setup(repo => repo.GetAsync(userId, branchId, bookingId, CancellationToken.None))
            .ReturnsAsync((BranchBookingListItem?)null);
        var controller = new BranchBookingsController(currentUser.Object, repository.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var result = Assert.IsType<ObjectResult>(
            await controller.Get(branchId, bookingId, CancellationToken.None));

        Assert.Equal(StatusCodes.Status404NotFound, result.StatusCode);
        var error = Assert.IsType<ApiErrorResponse>(result.Value);
        Assert.Equal("Booking.NotFound", error.ErrorCode);
        Assert.Equal("Booking not found.", error.Message);
        repository.VerifyAll();
    }
}
