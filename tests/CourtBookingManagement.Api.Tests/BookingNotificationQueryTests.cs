using CourtBookingManagement.Application.Notifications.Models;
using Xunit;

namespace CourtBookingManagement.Api.Tests;

public class BookingNotificationQueryTests
{
    private static readonly BookingNotificationQuery Defaults = new(null, null, null, null, null, null, null);

    [Theory]
    [InlineData(1, 20, "desc", true)]
    [InlineData(2, 100, "asc", true)]
    [InlineData(0, 20, "desc", false)]
    [InlineData(1, 101, "desc", false)]
    [InlineData(1, 20, "unexpected", false)]
    public void ValidatesPagingAndSort(int page, int pageSize, string sort, bool valid)
    {
        Assert.Equal(valid, (Defaults with { Page = page, PageSize = pageSize, SortDirection = sort }).IsValid);
    }

    [Fact]
    public void RejectsInvalidDateRangeTypeAndSearch()
    {
        Assert.False((Defaults with { FromDate = new(2026, 12, 3), ToDate = new(2026, 12, 1) }).IsValid);
        Assert.False((Defaults with { NotificationType = "OTHER" }).IsValid);
        Assert.False((Defaults with { Search = new string('a', 201) }).IsValid);
    }
}
