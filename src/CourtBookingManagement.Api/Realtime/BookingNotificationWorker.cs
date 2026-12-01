using CourtBookingManagement.Infrastructure.Auth;
using CourtBookingManagement.Infrastructure.Repositories;
using Microsoft.AspNetCore.SignalR;

namespace CourtBookingManagement.Api.Realtime;

[Permission("notification.view")]
public sealed class NotificationHub : Hub;

public sealed class NotificationPublisher(IHubContext<NotificationHub> hub, ILogger<NotificationPublisher> logger)
{
    public Task CreatedAsync(BookingNotificationDelivery delivery, CancellationToken ct) =>
        hub.Clients.User(delivery.UserId.ToString()).SendAsync(
            "NotificationCreated", new { delivery.NotificationId }, ct);

    public async Task ReadAsync(Guid userId, CancellationToken ct)
    {
        try
        {
            await hub.Clients.User(userId.ToString()).SendAsync("NotificationsRead", ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Failed to publish inbox read update for {UserId}", userId);
        }
    }
}

public sealed class BookingNotificationWorker(
    IServiceScopeFactory scopes, NotificationPublisher publisher, ILogger<BookingNotificationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var repository = scope.ServiceProvider.GetRequiredService<NotificationRepository>();
                foreach (var bookingId in await repository.ClaimBookingEventsAsync(stoppingToken))
                {
                    try
                    {
                        var deliveries = await repository.MaterializeBookingEventAsync(bookingId, stoppingToken);
                        foreach (var delivery in deliveries)
                            await publisher.CreatedAsync(delivery, stoppingToken);
                        await repository.CompleteBookingEventAsync(bookingId, stoppingToken);
                        logger.LogInformation("Processed BOOKING_CONFIRMED {BookingId} for {RecipientCount} recipients",
                            bookingId, deliveries.Count);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        logger.LogWarning(exception, "Failed delivery for BOOKING_CONFIRMED {BookingId}", bookingId);
                    }
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "Failed to claim booking notification events");
            }
        }
    }
}
