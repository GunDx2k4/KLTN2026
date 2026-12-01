using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using LegendsTeamVN.BadmintonClub.Persistence.Repositories;
using LegendsTeamVN.BadmintonClub.Persistence.Seeders;
using LegendsTeamVN.Core.Application.Data;
using LegendsTeamVN.Core.Persistence.DependencyInjection.Extensions;
using LegendsTeamVN.Core.Utilities.Options;
using Microsoft.Extensions.DependencyInjection;

namespace LegendsTeamVN.BadmintonClub.Persistence.DependencyInjection.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddPersistence(this IServiceCollection services, ConnectionStringsOptions connectionStrings)
    {
        services.AddInterceptorPersistence();

        services.AddPostgreSQLDbContextUnitOfWork<BadmintonDbContext>(connectionStrings);

        services.AddScoped<LegendsTeamVN.BadmintonClub.Application.Abstractions.IReputationRepository, ReputationRepository>();
        services.AddScoped<LegendsTeamVN.BadmintonClub.Application.Abstractions.IReputationReadRepository, ReputationReadRepository>();
        services.AddScoped<LegendsTeamVN.BadmintonClub.Application.Abstractions.IMonthlyMembershipRepository, MonthlyMembershipRepository>();
        services.AddScoped<IClubRepository, ClubRepository>();
        services.AddScoped<IClubMemberRepository, ClubMemberRepository>();
        services.AddScoped<IGroupRoleRepository, GroupRoleRepository>();
        services.AddScoped<IJoinRequestRepository, JoinRequestRepository>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IDeviceRepository, DeviceRepository>();
        services.AddScoped<ISessionRepository, SessionRepository>();
        services.AddScoped<LegendsTeamVN.BadmintonClub.Application.Abstractions.ISessionAdvanceRepository, SessionAdvanceRepository>();
        services.AddScoped<LegendsTeamVN.BadmintonClub.Application.Abstractions.ISessionShortageRepository, SessionShortageRepository>();
        services.AddScoped<IPaymentRepository, PaymentRepository>();
        services.AddScoped<IReconciliationRepository, ReconciliationRepository>();
        services.AddScoped<IClubBankOutflowRepository, ClubBankOutflowRepository>();
        services.AddScoped<LegendsTeamVN.BadmintonClub.Application.Abstractions.ILedgerReadRepository, LedgerReadRepository>();
        services.AddScoped<LegendsTeamVN.BadmintonClub.Application.Abstractions.ILedgerWriteRepository, LedgerWriteRepository>();
        services.AddScoped<ISepaySetupRepository, SepaySetupRepository>();
        services.AddScoped<IOutboxRepository, OutboxRepository>();
        services.AddScoped<INotificationRepository, NotificationRepository>();
        services.AddScoped<IBookingRepository, BookingRepository>();
        services.AddScoped<LegendsTeamVN.BadmintonClub.Application.Abstractions.IBookingPriorityRepository, BookingPriorityRepository>();
        services.AddScoped<LegendsTeamVN.BadmintonClub.Application.Abstractions.IPublicBookingOpeningRepository, PublicBookingOpeningRepository>();
        services.AddScoped<IRecruitmentRepository, RecruitmentRepository>();
        services.AddScoped<IScheduleRepository, ScheduleRepository>();
        services.AddScoped<LegendsTeamVN.BadmintonClub.Application.Abstractions.IGroupAuthorizationService, LegendsTeamVN.BadmintonClub.Persistence.Services.GroupAuthorizationService>();

        return services;
    }

    public static IServiceCollection AddDataSeederBadminton(this IServiceCollection services)
    {
        services.AddTransient<GroupPermissionSeeder>();
        services.AddTransient<BadmintonUserSeeder>();
        services.AddTransient<BadmintonDemoDataSeeder>();
        services.AddTransient<AttendanceDemoDataSeeder>();
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddEnumerable(
            services,
            ServiceDescriptor.Transient<IDataSeeder, GroupPermissionSeeder>()
        );
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddEnumerable(
            services,
            ServiceDescriptor.Transient<IDataSeeder, BadmintonUserSeeder>()
        );
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddEnumerable(
            services,
            ServiceDescriptor.Transient<IDataSeeder, BadmintonDemoDataSeeder>()
        );
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddEnumerable(
            services,
            ServiceDescriptor.Transient<IDataSeeder, AttendanceDemoDataSeeder>()
        );
        return services;
    }
}

