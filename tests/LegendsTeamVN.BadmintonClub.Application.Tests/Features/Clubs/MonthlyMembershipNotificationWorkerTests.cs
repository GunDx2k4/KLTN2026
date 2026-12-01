using System.Text.Json;
using LegendsTeamVN.BadmintonClub.Application.Abstractions;
using LegendsTeamVN.BadmintonClub.Application.Features.Clubs.MonthlyMembership;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using LegendsTeamVN.BadmintonClub.Infrastructure.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace LegendsTeamVN.BadmintonClub.Application.Tests.Features.Clubs;

public sealed class MonthlyMembershipNotificationWorkerTests
{
    [Fact]
    public async Task PushFailureIsRetriedAndCompletesOnlyAfterDelivery()
    {
        var group = Guid.NewGuid(); var userId = Guid.NewGuid();
        var member = new GroupMember(group, userId, Guid.NewGuid(), "DAILY");
        typeof(GroupMember).GetProperty(nameof(GroupMember.User))!.SetValue(member, new AppUser(userId, "Thành viên"));
        var now = DateTime.UtcNow;
        Assert.True(member.RequestMonthlyUpgrade(now).IsSuccess);
        var push = new MonthlyMembershipPush(group, member.MonthlyUpgradeRequestId!.Value, userId, false, "Quyền lợi hội viên tháng đã có hiệu lực", "Mở hồ sơ.");
        var message = new OutboxMessage(MonthlyMembershipPush.Kind, userId, JsonSerializer.Serialize(push), now);
        var lease = Guid.NewGuid(); message.Claim(lease, now);
        var outbox = Substitute.For<IOutboxRepository>();
        outbox.ClaimAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns(message);
        var repository = Substitute.For<IMonthlyMembershipRepository>();
        repository.FindUpgradeRequestAsync(group, member.MonthlyUpgradeRequestId!.Value, Arg.Any<CancellationToken>()).Returns(member);
        var devices = Substitute.For<IDeviceRepository>();
        devices.GetActiveTokensAsync(userId, Arg.Any<CancellationToken>()).Returns(new[] { "token" });
        var sender = Substitute.For<INotificationService>();
        sender.SendMulticastNotificationAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<Dictionary<string, string>>(), Arg.Any<CancellationToken>()).Returns(0, 1);
        var services = new ServiceCollection().AddSingleton(outbox).AddSingleton(repository).AddSingleton(devices).AddSingleton(sender).BuildServiceProvider();
        await using (services)
        {
            var worker = new MonthlyMembershipNotificationWorker(services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System,
                NullLogger<MonthlyMembershipNotificationWorker>.Instance);
            await worker.DeliverOnceAsync(CancellationToken.None);
            await outbox.Received(1).FailAsync(message.Id, lease, Arg.Any<DateTime>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
            await outbox.DidNotReceiveWithAnyArgs().CompleteAsync(default, default, default, default);
            await worker.DeliverOnceAsync(CancellationToken.None);
            await outbox.Received(1).CompleteAsync(message.Id, lease, Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
            await sender.Received(2).SendMulticastNotificationAsync(Arg.Any<IReadOnlyList<string>>(), push.Title, push.Content,
                Arg.Is<Dictionary<string, string>>(data => data["eventId"] == message.Id.ToString()), Arg.Any<CancellationToken>());
        }
    }
    [Fact]
    public async Task RevokedReviewerDoesNotReceivePush()
    {
        var group = Guid.NewGuid(); var userId = Guid.NewGuid(); var reviewer = Guid.NewGuid();
        var member = new GroupMember(group, userId, Guid.NewGuid(), "DAILY");
        var now = DateTime.UtcNow;
        Assert.True(member.RequestMonthlyUpgrade(now).IsSuccess);
        var push = new MonthlyMembershipPush(group, member.MonthlyUpgradeRequestId!.Value, reviewer, true, "Có hồ sơ chờ duyệt", "Mở hồ sơ.");
        var message = new OutboxMessage(MonthlyMembershipPush.Kind, reviewer, JsonSerializer.Serialize(push), now);
        var lease = Guid.NewGuid(); message.Claim(lease, now);
        var outbox = Substitute.For<IOutboxRepository>();
        outbox.ClaimAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns(message);
        var repository = Substitute.For<IMonthlyMembershipRepository>();
        repository.FindUpgradeRequestAsync(group, member.MonthlyUpgradeRequestId!.Value, Arg.Any<CancellationToken>()).Returns(member);
        var authorization = Substitute.For<IGroupAuthorizationService>();
        authorization.HasCurrentPermissionAsync(reviewer, group, Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(false);
        var devices = Substitute.For<IDeviceRepository>();
        var services = new ServiceCollection().AddSingleton(outbox).AddSingleton(repository).AddSingleton(authorization).AddSingleton(devices).BuildServiceProvider();
        await using (services)
        {
            var worker = new MonthlyMembershipNotificationWorker(services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System,
                NullLogger<MonthlyMembershipNotificationWorker>.Instance);
            await worker.DeliverOnceAsync(CancellationToken.None);
            await devices.DidNotReceiveWithAnyArgs().GetActiveTokensAsync(default, default);
            await outbox.Received(1).CompleteAsync(message.Id, lease, Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
        }
    }
}

