using System.Text.Json;
using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Application.Features.Bookings.Priority;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using LegendsTeamVN.BadmintonClub.Infrastructure.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace LegendsTeamVN.BadmintonClub.Application.Tests.Features.Bookings;

public sealed class BookingPromotionNotificationTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WorkerCompletesSuccessfulDeliveryAndRetriesFailure(bool successful)
    {
        var destination = Guid.NewGuid();
        var session = Guid.NewGuid();
        var lease = Guid.NewGuid();
        var message = new OutboxMessage(BookingPromotionPush.Kind, destination,
            JsonSerializer.Serialize(new BookingPromotionPush(session, "title", "content")), DateTime.UtcNow);
        message.Claim(lease, DateTime.UtcNow);
        var outbox = Substitute.For<IOutboxRepository>();
        outbox.ClaimAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns(message);
        var devices = Substitute.For<IDeviceRepository>();
        devices.GetActiveTokensAsync(destination, Arg.Any<CancellationToken>()).Returns(new[] { "token" });
        var sender = Substitute.For<INotificationService>();
        sender.SendMulticastNotificationAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<Dictionary<string, string>>(), Arg.Any<CancellationToken>()).Returns(successful ? 1 : 0);
        await using var provider = new ServiceCollection().AddSingleton(outbox).AddSingleton(devices).AddSingleton(sender).BuildServiceProvider();
        var worker = new BookingPromotionNotificationWorker(provider.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System,
            NullLogger<BookingPromotionNotificationWorker>.Instance);

        await worker.DeliverOnceAsync(CancellationToken.None);

        if (successful)
            await outbox.Received(1).CompleteAsync(message.Id, lease, Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
        else
            await outbox.Received(1).FailAsync(message.Id, lease, Arg.Any<DateTime>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }
}
