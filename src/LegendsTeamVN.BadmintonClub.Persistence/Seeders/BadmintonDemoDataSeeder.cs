using LegendsTeamVN.BadmintonClub.Domain.Constants;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Services;
using LegendsTeamVN.BadmintonClub.Persistence.Repositories;
using LegendsTeamVN.Core.Application.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LegendsTeamVN.BadmintonClub.Persistence.Seeders;

public class BadmintonDemoDataSeeder(
    BadmintonDbContext dbContext,
    ILogger<BadmintonDemoDataSeeder> logger) : IDataSeeder
{
    private static readonly TimeZoneInfo VietnamTimeZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");
    private static readonly DateOnly DemoMonthlyPeriod = new(2026, 12, 1);
    private static readonly DateTime DemoMonthlyStart = VnDateTimeUtc(DemoMonthlyPeriod, 0, 0);
    private static readonly DateTime DemoMonthlyExpiry = MonthlyContribution.PeriodEndUtc(DemoMonthlyPeriod);
    private static readonly DateTime DemoClubCreatedAt = DemoMonthlyStart.AddDays(-36);

    public int Order => 4;

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        logger.LogInformation("Ensuring Badminton demo clubs, members, schedules, and sessions are seeded...");

        var users = await dbContext.AppUsers.ToListAsync(cancellationToken);
        if (users.Count == 0)
        {
            logger.LogWarning("No AppUsers found. Skipping demo data seeding.");
            return;
        }

        var userDict = users.ToDictionary(u => u.EmailAddress ?? string.Empty, StringComparer.OrdinalIgnoreCase);

        var admin = userDict.GetValueOrDefault("admin@l7ungdz.id.vn") ?? users[0];
        var user1 = userDict.GetValueOrDefault("user1@l7ungdz.id.vn") ?? users[0];
        var user2 = userDict.GetValueOrDefault("user2@l7ungdz.id.vn") ?? (users.Count > 1 ? users[1] : users[0]);
        var user3 = userDict.GetValueOrDefault("user3@l7ungdz.id.vn") ?? (users.Count > 2 ? users[2] : users[0]);
        var user4 = userDict.GetValueOrDefault("user4@l7ungdz.id.vn") ?? users[0];
        var user5 = userDict.GetValueOrDefault("user5@l7ungdz.id.vn") ?? users[0];
        var user6 = userDict.GetValueOrDefault("user6@l7ungdz.id.vn") ?? users[0];
        var user7 = userDict.GetValueOrDefault("user7@l7ungdz.id.vn") ?? users[0];
        var user8 = userDict.GetValueOrDefault("user8@l7ungdz.id.vn") ?? users[0];

        var existingClub = await dbContext.ClubGroups.FirstOrDefaultAsync(c => c.Code == "CLB-CAUGIAY", cancellationToken);
        if (existingClub != null)
        {
            logger.LogInformation("Demo data already exists. Skipping.");
            return;
        }

        var allPermissions = await dbContext.GroupPermissions.ToListAsync(cancellationToken);
        var nowUtc = DateTime.UtcNow;
        var nowOffset = new DateTimeOffset(nowUtc, TimeSpan.Zero);
        var todayVn = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, VietnamTimeZone));

        // =========================================================================
        // 1. CLB Cầu Lông Phong Trào Cầu Giấy (Host: user1, FeeMode: DYNAMIC)
        // =========================================================================
        var club1 = new ClubGroup(
            groupName: "CLB Cầu Lông Phong Trào Cầu Giấy",
            description: "Nhóm cầu lông phong trào sinh hoạt đều đặn tối thứ 3 - 5 tại Cầu Giấy. Tinh thần thể thao vui vẻ, cọ xát, nâng cao thể lực sau giờ làm việc.",
            avatarUrl: "https://images.unsplash.com/photo-1626224583764-f87db24ac4ea?w=300",
            fixedVenueName: "Sân Cầu Lông Nhà Thi Đấu Cầu Giấy",
            fixedAddress: "35 Trần Quý Kiên, Dịch Vọng, Quận Cầu Giấy, Hà Nội",
            lat: 21.0368m,
            lng: 105.7925m,
            minSkillLevel: SkillLevel.TB,
            maxSkillLevel: SkillLevel.K,
            groupQualityScore: 4.90m,
            isRecruiting: true,
            isActive: true,
            code: "CLB-CAUGIAY"
        );
        club1.UpdateCourtDefaults(2, 350000m);
        await dbContext.ClubGroups.AddAsync(club1, cancellationToken);
        await SaveDemoChangesAsync(cancellationToken);

        var (c1Host, c1Deputy, c1Treasurer, c1Member, _) = await CreateClubRolesAsync(club1, allPermissions, cancellationToken);
        var c1Members = new List<GroupMember>
        {
            new(club1.Id, user1.Id, c1Host.Id, "MONTHLY", DemoMonthlyExpiry, ClubMemberStatus.ACTIVE, "Trần Việt Dũng (Host)"),
            new(club1.Id, user2.Id, c1Deputy.Id, "MONTHLY", DemoMonthlyExpiry, ClubMemberStatus.ACTIVE, "Phương Mai"),
            new(club1.Id, user3.Id, c1Treasurer.Id, "MONTHLY", DemoMonthlyExpiry, ClubMemberStatus.ACTIVE, "Lê Thăng Long"),
            new(club1.Id, user4.Id, c1Member.Id, "MONTHLY", DemoMonthlyExpiry, ClubMemberStatus.ACTIVE, "Phạm Tuấn Anh"),
            new(club1.Id, user5.Id, c1Member.Id, "MONTHLY", DemoMonthlyExpiry, ClubMemberStatus.ACTIVE, "Vũ Hoàng Minh"),
            new(club1.Id, user6.Id, c1Member.Id, "DAILY", null, ClubMemberStatus.ACTIVE, "Đặng Phương Thảo"),
            new(club1.Id, user7.Id, c1Member.Id, "DAILY", null, ClubMemberStatus.ACTIVE, "Hoàng Quốc Bảo")
        };
        var extraMonthlyPlayer = Random.Shared.Next(2) == 0 ? user6 : user7;
        var extraMonthlyMember = c1Members.Single(m => m.UserId == extraMonthlyPlayer.Id);
        extraMonthlyMember.UpdateMemberType("MONTHLY", DemoMonthlyExpiry);
        dbContext.GroupMembers.AddRange(c1Members);

        var c1Schedules = new List<GroupSchedule>
        {
            new(club1.Id, (int)DayOfWeek.Tuesday, new TimeOnly(18, 30), new TimeOnly(21, 0), true),
            new(club1.Id, (int)DayOfWeek.Thursday, new TimeOnly(18, 30), new TimeOnly(21, 0), true)
        };
        dbContext.GroupSchedules.AddRange(c1Schedules);

        var c1Rule = new GroupFeeRule(
            club1.Id,
            FeeMode.DYNAMIC,
            monthlyFee: 350000,
            dailyMemberFee: 40000,
            guestFee: 50000,
            femaleDiscountMonthly: 50000,
            femaleDiscountDaily: 5000,
            femaleDiscountGuest: 10000);
        dbContext.GroupFeeRules.Add(c1Rule);

        dbContext.JoinRequests.AddRange(
            new JoinRequest(club1.Id, user8.Id, "Em chào anh Dũng, em mới tập đánh được nửa năm ở khu Hoàng Mai, muốn xin vào CLB mình giao lưu học hỏi ạ!", JoinRequestStatus.PENDING),
            new JoinRequest(club1.Id, user7.Id, "Xin gia nhập nhóm cầu lông Cầu Giấy cọ xát", JoinRequestStatus.APPROVED)
        );

        // =========================================================================
        // 2. CLB Cầu Lông Đống Đa Warriors (Host: admin, FeeMode: DYNAMIC)
        // =========================================================================
        var club2 = new ClubGroup(
            groupName: "CLB Cầu Lông Đống Đa Warriors",
            description: "Nhóm tập trung các bạn trẻ đam mê cầu lông khu vực Đống Đa, Ba Đình. Đánh vui là chính, nâng cao sức khỏe sau giờ hành chính.",
            avatarUrl: "https://images.unsplash.com/photo-1541534741688-6078c6bfb5c5?w=300",
            fixedVenueName: "Nhà Thi Đấu Trịnh Hoài Đức",
            fixedAddress: "12 Trịnh Hoài Đức, Cát Linh, Quận Đống Đa, Hà Nội",
            lat: 21.0312m,
            lng: 105.8335m,
            minSkillLevel: SkillLevel.TBY,
            maxSkillLevel: SkillLevel.TBK,
            groupQualityScore: 4.80m,
            isRecruiting: true,
            isActive: true,
            code: "CLB-DONGDA"
        );
        club2.UpdateCourtDefaults(2, 360000m);
        await dbContext.ClubGroups.AddAsync(club2, cancellationToken);
        await SaveDemoChangesAsync(cancellationToken);

        var (c2Host, _, _, c2Member, _) = await CreateClubRolesAsync(club2, allPermissions, cancellationToken);
        var c2Members = new List<GroupMember>
        {
            new(club2.Id, admin.Id, c2Host.Id, "MONTHLY", DemoMonthlyExpiry, ClubMemberStatus.ACTIVE, "Tuấn Dũng (Host)"),
            new(club2.Id, user1.Id, c2Member.Id, "MONTHLY", DemoMonthlyExpiry, ClubMemberStatus.ACTIVE, "Việt Dũng"),
            new(club2.Id, user2.Id, c2Member.Id, "MONTHLY", DemoMonthlyExpiry, ClubMemberStatus.ACTIVE, "Phương Mai"),
            new(club2.Id, user4.Id, c2Member.Id, "DAILY", null, ClubMemberStatus.ACTIVE, "Tuấn Anh"),
            new(club2.Id, user5.Id, c2Member.Id, "MONTHLY", DemoMonthlyExpiry, ClubMemberStatus.ACTIVE, "Hoàng Minh")
        };
        dbContext.GroupMembers.AddRange(c2Members);

        var c2Schedules = new List<GroupSchedule>
        {
            new(club2.Id, (int)DayOfWeek.Monday, new TimeOnly(19, 30), new TimeOnly(22, 0), true),
            new(club2.Id, (int)DayOfWeek.Wednesday, new TimeOnly(19, 30), new TimeOnly(22, 0), true)
        };
        dbContext.GroupSchedules.AddRange(c2Schedules);

        var c2Rule = new GroupFeeRule(
            club2.Id,
            FeeMode.DYNAMIC,
            monthlyFee: 400000,
            dailyMemberFee: 45000,
            guestFee: 50000,
            femaleDiscountMonthly: 50000,
            femaleDiscountDaily: 5000,
            femaleDiscountGuest: 10000);
        dbContext.GroupFeeRules.Add(c2Rule);

        // =========================================================================
        // 3. CLB Cầu Lông Hồ Tây Gió Lộng (Host: user2, FeeMode: FIXED)
        // =========================================================================
        var club3 = new ClubGroup(
            groupName: "CLB Cầu Lông Hồ Tây Gió Lộng",
            description: "Nhóm cầu lông sinh hoạt sáng cuối tuần gần Hồ Tây. Không khí trong lành, tập luyện kỹ chiến thuật đánh đôi nhịp nhàng.",
            avatarUrl: "https://images.unsplash.com/photo-1574629810360-7efbbe195018?w=300",
            fixedVenueName: "Sân Cầu Lông Tây Hồ",
            fixedAddress: "101 Xuân Diệu, Phường Quảng An, Quận Tây Hồ, Hà Nội",
            lat: 21.0615m,
            lng: 105.8285m,
            minSkillLevel: SkillLevel.TB,
            maxSkillLevel: SkillLevel.K,
            groupQualityScore: 4.75m,
            isRecruiting: false,
            isActive: true,
            code: "CLB-HOTAY"
        );
        club3.UpdateCourtDefaults(2, 300000m);
        await dbContext.ClubGroups.AddAsync(club3, cancellationToken);
        await SaveDemoChangesAsync(cancellationToken);

        var (c3Host, _, _, c3Member, _) = await CreateClubRolesAsync(club3, allPermissions, cancellationToken);
        var c3Members = new List<GroupMember>
        {
            new(club3.Id, user2.Id, c3Host.Id, "MONTHLY", DemoMonthlyExpiry, ClubMemberStatus.ACTIVE, "Phương Mai (Host)"),
            new(club3.Id, user3.Id, c3Member.Id, "MONTHLY", DemoMonthlyExpiry, ClubMemberStatus.ACTIVE, "Thăng Long"),
            new(club3.Id, user5.Id, c3Member.Id, "MONTHLY", DemoMonthlyExpiry, ClubMemberStatus.ACTIVE, "Hoàng Minh"),
            new(club3.Id, user7.Id, c3Member.Id, "DAILY", null, ClubMemberStatus.ACTIVE, "Quốc Bảo")
        };
        dbContext.GroupMembers.AddRange(c3Members);
        dbContext.GroupSchedules.AddRange(
            new GroupSchedule(club3.Id, (int)DayOfWeek.Saturday, new TimeOnly(7, 30), new TimeOnly(10, 30), true),
            new GroupSchedule(club3.Id, (int)DayOfWeek.Sunday, new TimeOnly(7, 30), new TimeOnly(10, 30), true)
        );
        var c3Rule = new GroupFeeRule(
            club3.Id,
            FeeMode.FIXED,
            monthlyFee: 500000,
            dailyMemberFee: 60000,
            guestFee: 70000,
            femaleDiscountMonthly: 50000,
            femaleDiscountDaily: 10000,
            femaleDiscountGuest: 10000);
        dbContext.GroupFeeRules.Add(c3Rule);

        // =========================================================================
        // 4. CLB Cầu Lông Bách Khoa - Xây Dựng (Host: user3, FeeMode: FIXED)
        // =========================================================================
        var club4 = new ClubGroup(
            groupName: "CLB Cầu Lông Bách Khoa - Xây Dựng",
            description: "Sân chơi thể thao cho sinh viên và cựu sinh viên Bách Khoa, Xây Dựng khu vực Giải Phóng - Hai Bà Trưng.",
            avatarUrl: "https://images.unsplash.com/photo-1517649763962-0c623266ddc0?w=300",
            fixedVenueName: "Nhà Thi Đấu Bách Khoa",
            fixedAddress: "40 Tạ Quang Bửu, Phường Bách Khoa, Quận Hai Bà Trưng, Hà Nội",
            lat: 21.0055m,
            lng: 105.8458m,
            minSkillLevel: SkillLevel.NB,
            maxSkillLevel: SkillLevel.TB,
            groupQualityScore: 4.60m,
            isRecruiting: true,
            isActive: true,
            code: "CLB-BKXD"
        );
        club4.UpdateCourtDefaults(1, 200000m);
        await dbContext.ClubGroups.AddAsync(club4, cancellationToken);
        await SaveDemoChangesAsync(cancellationToken);

        var (c4Host, _, _, c4Member, _) = await CreateClubRolesAsync(club4, allPermissions, cancellationToken);
        var c4Members = new List<GroupMember>
        {
            new(club4.Id, user3.Id, c4Host.Id, "MONTHLY", DemoMonthlyExpiry, ClubMemberStatus.ACTIVE, "Thăng Long (Host)"),
            new(club4.Id, user4.Id, c4Member.Id, "MONTHLY", DemoMonthlyExpiry, ClubMemberStatus.ACTIVE, "Tuấn Anh"),
            new(club4.Id, user6.Id, c4Member.Id, "DAILY", null, ClubMemberStatus.ACTIVE, "Phương Thảo"),
            new(club4.Id, user8.Id, c4Member.Id, "DAILY", null, ClubMemberStatus.ACTIVE, "Khánh Linh")
        };
        dbContext.GroupMembers.AddRange(c4Members);
        dbContext.GroupSchedules.AddRange(
            new GroupSchedule(club4.Id, (int)DayOfWeek.Tuesday, new TimeOnly(16, 0), new TimeOnly(18, 0), true),
            new GroupSchedule(club4.Id, (int)DayOfWeek.Thursday, new TimeOnly(16, 0), new TimeOnly(18, 0), true)
        );
        dbContext.GroupFeeRules.Add(new GroupFeeRule(
            club4.Id,
            FeeMode.FIXED,
            monthlyFee: 250000,
            dailyMemberFee: 35000,
            guestFee: 45000,
            femaleDiscountMonthly: 30000,
            femaleDiscountDaily: 5000,
            femaleDiscountGuest: 5000));

        dbContext.JoinRequests.Add(
            new JoinRequest(club4.Id, user1.Id, "Chào CLB Bách Khoa, mình cựu sinh viên K58 muốn tham gia sinh hoạt cùng anh em vào các buổi chiều tối!", JoinRequestStatus.PENDING)
        );

        // =========================================================================
        // 5. CLB Cầu Lông Hà Đông Smashers (Host: user5, FeeMode: DYNAMIC)
        // =========================================================================
        var club5 = new ClubGroup(
            groupName: "CLB Cầu Lông Hà Đông Smashers",
            description: "Nhóm tập hợp các tay vợt phong trào khu vực Hà Đông, Thanh Xuân. Giao lưu cọ xát nhiệt tình, tinh thần fair-play, bia cỏ sau trận.",
            avatarUrl: "https://images.unsplash.com/photo-1508214751196-bcfd4ca60f91?w=300",
            fixedVenueName: "Sân Cầu Lông Hà Trì",
            fixedAddress: "Đường Hà Trì, Phường Hà Cầu, Quận Hà Đông, Hà Nội",
            lat: 20.9635m,
            lng: 105.7782m,
            minSkillLevel: SkillLevel.TBK,
            maxSkillLevel: SkillLevel.K,
            groupQualityScore: 4.95m,
            isRecruiting: true,
            isActive: true,
            code: "CLB-HADONG"
        );
        club5.UpdateCourtDefaults(2, 320000m);
        await dbContext.ClubGroups.AddAsync(club5, cancellationToken);
        await SaveDemoChangesAsync(cancellationToken);

        var (c5Host, _, _, c5Member, _) = await CreateClubRolesAsync(club5, allPermissions, cancellationToken);
        var c5Members = new List<GroupMember>
        {
            new(club5.Id, user5.Id, c5Host.Id, "MONTHLY", DemoMonthlyExpiry, ClubMemberStatus.ACTIVE, "Hoàng Minh (Host)"),
            new(club5.Id, user3.Id, c5Member.Id, "MONTHLY", DemoMonthlyExpiry, ClubMemberStatus.ACTIVE, "Thăng Long"),
            new(club5.Id, user7.Id, c5Member.Id, "DAILY", null, ClubMemberStatus.ACTIVE, "Quốc Bảo")
        };
        dbContext.GroupMembers.AddRange(c5Members);
        dbContext.GroupSchedules.AddRange(
            new GroupSchedule(club5.Id, (int)DayOfWeek.Saturday, new TimeOnly(14, 0), new TimeOnly(17, 0), true)
        );
        var c5Rule = new GroupFeeRule(
            club5.Id,
            FeeMode.DYNAMIC,
            monthlyFee: 450000,
            dailyMemberFee: 50000,
            guestFee: 60000,
            femaleDiscountMonthly: 50000,
            femaleDiscountDaily: 10000,
            femaleDiscountGuest: 10000);
        dbContext.GroupFeeRules.Add(c5Rule);

        // =========================================================================
        // 6. CLB Cầu Lông Thanh Xuân Vui Khỏe (Host: admin, FeeMode: FIXED)
        // =========================================================================
        var club6 = new ClubGroup(
            groupName: "CLB Cầu Lông Thanh Xuân Vui Khỏe",
            description: "Giao lưu rèn luyện sức khỏe cuối tuần cho người mới chơi hoặc gia đình. Không áp lực thành tích, có hỗ trợ chỉnh dáng đập cầu.",
            avatarUrl: "https://images.unsplash.com/photo-1461896836934-ffe607ba8211?w=300",
            fixedVenueName: "Nhà Thi Đấu Thanh Xuân",
            fixedAddress: "166 Khuất Duy Tiến, Nhân Chính, Quận Thanh Xuân, Hà Nội",
            lat: 20.9982m,
            lng: 105.7989m,
            minSkillLevel: SkillLevel.Y,
            maxSkillLevel: SkillLevel.TB,
            groupQualityScore: 4.40m,
            isRecruiting: true,
            isActive: true,
            code: "CLB-THANHXUAN"
        );
        club6.UpdateCourtDefaults(1, 220000m);
        await dbContext.ClubGroups.AddAsync(club6, cancellationToken);
        await SaveDemoChangesAsync(cancellationToken);

        var (c6Host, _, _, c6Member, _) = await CreateClubRolesAsync(club6, allPermissions, cancellationToken);
        dbContext.GroupMembers.AddRange(
            new GroupMember(club6.Id, admin.Id, c6Host.Id, "MONTHLY", DemoMonthlyExpiry, ClubMemberStatus.ACTIVE, "Tuấn Dũng (Host)"),
            new GroupMember(club6.Id, user6.Id, c6Member.Id, "DAILY", null, ClubMemberStatus.ACTIVE, "Phương Thảo"),
            new GroupMember(club6.Id, user8.Id, c6Member.Id, "DAILY", null, ClubMemberStatus.ACTIVE, "Khánh Linh")
        );
        dbContext.GroupSchedules.AddRange(
            new GroupSchedule(club6.Id, (int)DayOfWeek.Sunday, new TimeOnly(14, 30), new TimeOnly(17, 30), true)
        );
        dbContext.GroupFeeRules.Add(new GroupFeeRule(
            club6.Id,
            FeeMode.FIXED,
            monthlyFee: 300000,
            dailyMemberFee: 40000,
            guestFee: 50000,
            femaleDiscountMonthly: 30000,
            femaleDiscountDaily: 5000,
            femaleDiscountGuest: 5000));

        await SaveDemoChangesAsync(cancellationToken);

        // =========================================================================
        // ĐÓNG QUỸ THÁNG HIỆN TẠI (MonthlyContributions -> kích hoạt VIP Early Booking & Queue)
        // =========================================================================
        var currentMonth = MonthlyContribution.CurrentMonth(nowUtc);
        SeedMonthlyContribution(club1.Id, extraMonthlyMember, c1Rule, extraMonthlyPlayer, currentMonth, user1.Id, nowUtc, markPaid: true);
        SeedMonthlyContribution(club1.Id, c1Members[0], c1Rule, user1, currentMonth, user1.Id, nowUtc, markPaid: true);
        SeedMonthlyContribution(club1.Id, c1Members[1], c1Rule, user2, currentMonth, user1.Id, nowUtc, markPaid: true);
        SeedMonthlyContribution(club1.Id, c1Members[2], c1Rule, user3, currentMonth, user1.Id, nowUtc, markPaid: true);
        SeedMonthlyContribution(club1.Id, c1Members[3], c1Rule, user4, currentMonth, user1.Id, nowUtc, markPaid: false);
        SeedMonthlyContribution(club1.Id, c1Members[4], c1Rule, user5, currentMonth, user1.Id, nowUtc, markPaid: true);

        SeedMonthlyContribution(club2.Id, c2Members[0], c2Rule, admin, currentMonth, admin.Id, nowUtc, markPaid: true);
        SeedMonthlyContribution(club2.Id, c2Members[1], c2Rule, user1, currentMonth, admin.Id, nowUtc, markPaid: true);
        SeedMonthlyContribution(club2.Id, c2Members[2], c2Rule, user2, currentMonth, admin.Id, nowUtc, markPaid: true);
        SeedMonthlyContribution(club2.Id, c2Members[4], c2Rule, user5, currentMonth, admin.Id, nowUtc, markPaid: false);

        SeedMonthlyContribution(club3.Id, c3Members[0], c3Rule, user2, currentMonth, user2.Id, nowUtc, markPaid: true);
        SeedMonthlyContribution(club3.Id, c3Members[1], c3Rule, user3, currentMonth, user2.Id, nowUtc, markPaid: true);

        // =========================================================================
        // TIMELINE BUỔI CHƠI ĐỘNG THEO THỜI ĐIỂM HIỆN TẠI (Asia/Ho_Chi_Minh)
        // =========================================================================
        var seededStartsByClub = new Dictionary<Guid, List<DateTime>>();

        // 1. Lịch sử tuần -14 ngày: CLB Cầu Giấy (COMPLETED - DYNAMIC)
        var dPast1 = VnDateTimeUtc(todayVn.AddDays(-14), 18, 30);
        var sPast1 = CreateSettledSession(
            club1.Id,
            "Buổi giao lưu khai sân đầu kỳ",
            dPast1,
            dPast1.AddHours(2.5),
            "Sân Cầu Lông NTĐ Cầu Giấy, 35 Trần Quý Kiên, Cầu Giấy, Hà Nội",
            courtCount: 2,
            maxPlayers: 12,
            c1Rule,
            [user1, user2, user3, user4, user5],
            c1Members,
            new SettlementCosts(ShuttlecockUsed: 4, ShuttlecockPrice: 25000, CourtRentalCost: 300000, ExtraExpense: 0),
            actorId: user1.Id,
            paidUserIds: [user1.Id, user2.Id, user3.Id, user4.Id, user5.Id],
            markCompleted: true,
            seededStartsByClub);
        dbContext.BadmintonSessions.Add(sPast1);

        // 2. Lịch sử tuần -9 ngày: CLB Cầu Giấy (COMPLETED - DYNAMIC có cả nữ vãng lai)
        var dPast2 = VnDateTimeUtc(todayVn.AddDays(-9), 18, 30);
        var sPast2 = CreateSettledSession(
            club1.Id,
            "Buổi tối cọ xát nâng cao thể lực",
            dPast2,
            dPast2.AddHours(2.5),
            "Sân Cầu Lông NTĐ Cầu Giấy, 35 Trần Quý Kiên, Cầu Giấy, Hà Nội",
            courtCount: 2,
            maxPlayers: 12,
            c1Rule,
            [user1, user2, user4, user6, user7],
            c1Members,
            new SettlementCosts(ShuttlecockUsed: 3, ShuttlecockPrice: 25000, CourtRentalCost: 300000, ExtraExpense: 25000),
            actorId: user1.Id,
            paidUserIds: [user1.Id, user2.Id, user4.Id, user6.Id, user7.Id],
            markCompleted: true,
            seededStartsByClub);
        dbContext.BadmintonSessions.Add(sPast2);

        // 3. Lịch sử -5 ngày: CLB Hồ Tây (COMPLETED - FIXED để mẫu cả 2 chế độ tính tiền)
        var dPast3 = VnDateTimeUtc(todayVn.AddDays(-5), 7, 30);
        var sPast3 = CreateSettledSession(
            club3.Id,
            "Buổi sáng cuối tuần Hồ Tây (Định mức cố định)",
            dPast3,
            dPast3.AddHours(3),
            "Sân Cầu Lông Tây Hồ, 101 Xuân Diệu, Quảng An, Tây Hồ, Hà Nội",
            courtCount: 2,
            maxPlayers: 12,
            c3Rule,
            [user2, user3, user5, user7, user8],
            c3Members,
            new SettlementCosts(ShuttlecockUsed: 5, ShuttlecockPrice: 25000, CourtRentalCost: 300000, ExtraExpense: 0),
            actorId: user2.Id,
            paidUserIds: [user2.Id, user3.Id, user5.Id, user7.Id, user8.Id],
            markCompleted: true,
            seededStartsByClub);
        dbContext.BadmintonSessions.Add(sPast3);

        // 4. Buổi vừa chốt chi phí hôm qua: CLB Hà Đông (CALCULATED - có người PAID và người UNPAID)
        var dCalc = VnDateTimeUtc(todayVn.AddDays(-1), 17, 30);
        var sCalc = CreateSettledSession(
            club5.Id,
            "Buổi giao lưu Hà Đông (Chờ thu đủ phí)",
            dCalc,
            dCalc.AddHours(2.5),
            "Sân Cầu Lông Hà Trì, Phường Hà Cầu, Quận Hà Đông, Hà Nội",
            courtCount: 2,
            maxPlayers: 12,
            c5Rule,
            [user5, user3, user7, user6],
            c5Members,
            new SettlementCosts(ShuttlecockUsed: 4, ShuttlecockPrice: 25000, CourtRentalCost: 300000, ExtraExpense: 0),
            actorId: user5.Id,
            paidUserIds: [user5.Id, user3.Id],
            markCompleted: false,
            seededStartsByClub);
        dbContext.BadmintonSessions.Add(sCalc);

        // 5. Hôm nay (Đang diễn ra - PLAYING): CLB Đống Đa Warriors (có Điểm danh & Xoay vòng trận đấu!)
        var dTodayStart = nowUtc.AddMinutes(-30);
        var sToday = new BadmintonSession(
            club2.Id,
            "Buổi rèn luyện sức bền hôm nay",
            dTodayStart,
            dTodayStart.AddHours(2.5),
            "Nhà Thi Đấu Trịnh Hoài Đức, 12 Trịnh Hoài Đức, Đống Đa, Hà Nội",
            courtCount: 2,
            targetPlayerPerCourt: 6,
            maxPlayers: 12,
            deadlineBooking: dTodayStart.AddHours(-2),
            courtRentalCost: 360000,
            status: SessionStatus.PLAYING,
            address: "12 Trịnh Hoài Đức, Đống Đa, Hà Nội",
            lat: 21.0312m,
            lng: 105.8335m
        );
        TrackSeededStart(seededStartsByClub, club2.Id, dTodayStart);

        foreach (var player in new[] { admin, user1, user2, user5 })
        {
            sToday.Bookings.Add(CreateCheckedInBooking(sToday.Id, player.Id, admin.Id, dTodayStart));
        }
        sToday.Bookings.Add(new SessionBooking(sToday.Id, user4.Id, null, BookingStatus.CONFIRMED, 0));
        sToday.CompleteAttendance(admin.Id, dTodayStart);
        var rotResult = sToday.InitializeRotation(admin.Id, nowUtc);
        if (rotResult.IsSuccess)
        {
            sToday.Matches.FirstOrDefault(m => m.CourtNumber == 1 && m.Status == MatchStatus.WAITING)?.StartMatch(nowUtc);
        }
        sToday.ClearDomainEvents();
        dbContext.BadmintonSessions.Add(sToday);

        // 6. Ngày mai - Chiều (OPEN + Shortage check): CLB Bách Khoa
        var dTomorrowBk = VnDateTimeUtc(todayVn.AddDays(1), 16, 0);
        var sTomorrowBk = new BadmintonSession(
            club4.Id,
            "Bách Khoa Rally – Giao lưu sinh viên",
            dTomorrowBk,
            dTomorrowBk.AddHours(2),
            "Nhà Thi Đấu Bách Khoa, 40 Tạ Quang Bửu, Hai Bà Trưng, Hà Nội",
            courtCount: 1,
            targetPlayerPerCourt: 6,
            maxPlayers: 6,
            deadlineBooking: dTomorrowBk.AddMinutes(-30),
            courtRentalCost: 200000,
            status: SessionStatus.OPEN,
            address: "40 Tạ Quang Bửu, Hai Bà Trưng, Hà Nội",
            lat: 21.0055m,
            lng: 105.8458m
        );
        sTomorrowBk.ConfigureShortage(minimumPlayers: 4, checkMinutes: 120, capacity: 6, startChanged: false);
        sTomorrowBk.ScheduleShortageCheck();
        TrackSeededStart(seededStartsByClub, club4.Id, dTomorrowBk);
        sTomorrowBk.Bookings.Add(new SessionBooking(sTomorrowBk.Id, user3.Id, null, BookingStatus.CONFIRMED, 0));
        sTomorrowBk.Bookings.Add(new SessionBooking(sTomorrowBk.Id, user4.Id, null, BookingStatus.CONFIRMED, 0));
        sTomorrowBk.Bookings.Add(new SessionBooking(sTomorrowBk.Id, user6.Id, null, BookingStatus.CONFIRMED, 0));
        dbContext.BadmintonSessions.Add(sTomorrowBk);

        // 7. Ngày mai - Tối (OPEN đầy chỗ + Hàng chờ WAITING): CLB Cầu Giấy
        var dTomorrowCg = VnDateTimeUtc(todayVn.AddDays(1), 18, 30);
        var sTomorrowCg = new BadmintonSession(
            club1.Id,
            "Cầu Giấy Doubles – Đổi cặp theo vòng",
            dTomorrowCg,
            dTomorrowCg.AddHours(2.5),
            "Sân Cầu Lông NTĐ Cầu Giấy, 35 Trần Quý Kiên, Cầu Giấy, Hà Nội",
            courtCount: 1,
            targetPlayerPerCourt: 6,
            maxPlayers: 6,
            courtRentalCost: 240000,
            status: SessionStatus.OPEN,
            address: "35 Trần Quý Kiên, Cầu Giấy, Hà Nội",
            lat: 21.0368m,
            lng: 105.7925m
        );
        TrackSeededStart(seededStartsByClub, club1.Id, dTomorrowCg);
        foreach (var pid in new[] { user1.Id, user2.Id, user5.Id, user6.Id, user7.Id, user4.Id })
        {
            sTomorrowCg.Bookings.Add(new SessionBooking(sTomorrowCg.Id, pid, null, BookingStatus.CONFIRMED, 0));
        }
        sTomorrowCg.Bookings.Add(new SessionBooking(sTomorrowCg.Id, user8.Id, null, BookingStatus.WAITING, 1));
        dbContext.BadmintonSessions.Add(sTomorrowCg);

        // 8. Ngày kia - Tối (OPEN có Tuyển Vãng Lai đang ACTIVE): CLB Đống Đa
        var dDay2Dd = VnDateTimeUtc(todayVn.AddDays(2), 19, 30);
        var sDay2Dd = new BadmintonSession(
            club2.Id,
            "Đống Đa Open Court – Đón khách giao lưu",
            dDay2Dd,
            dDay2Dd.AddHours(2.5),
            "Nhà Thi Đấu Trịnh Hoài Đức, 12 Trịnh Hoài Đức, Đống Đa, Hà Nội",
            courtCount: 2,
            targetPlayerPerCourt: 6,
            maxPlayers: 12,
            courtRentalCost: 360000,
            status: SessionStatus.OPEN,
            address: "12 Trịnh Hoài Đức, Đống Đa, Hà Nội",
            lat: 21.0312m,
            lng: 105.8335m
        );
        TrackSeededStart(seededStartsByClub, club2.Id, dDay2Dd);
        foreach (var pid in new[] { admin.Id, user1.Id, user2.Id, user4.Id, user5.Id, user7.Id })
        {
            sDay2Dd.Bookings.Add(new SessionBooking(sDay2Dd.Id, pid, null, BookingStatus.CONFIRMED, 0));
        }
        sDay2Dd.Recruitments.Add(new GuestRecruitment(sDay2Dd.Id, slotsNeeded: 4, minSkillLevel: SkillLevel.TB, sharedCost: 50000, scanRadiusKm: 8.0m, status: RecruitmentStatus.ACTIVE));
        dbContext.BadmintonSessions.Add(sDay2Dd);

        // 9. Sau 3 ngày - Tối (OPEN bật EarlyBooking ưu tiên Hội viên tháng VIP): CLB Cầu Giấy
        var dDay3Cg = VnDateTimeUtc(todayVn.AddDays(3), 18, 30);
        var sEarlyCg = new BadmintonSession(
            club1.Id,
            "Cầu Giấy Night Rally – Mở đăng ký sớm",
            dDay3Cg,
            dDay3Cg.AddHours(2.5),
            "Sân Cầu Lông NTĐ Cầu Giấy, 35 Trần Quý Kiên, Cầu Giấy, Hà Nội",
            courtCount: 2,
            targetPlayerPerCourt: 6,
            maxPlayers: 12,
            courtRentalCost: 350000,
            status: SessionStatus.OPEN,
            address: "35 Trần Quý Kiên, Cầu Giấy, Hà Nội",
            lat: 21.0368m,
            lng: 105.7925m
        );
        sEarlyCg.ConfigureEarlyBooking(true, 1440, nowUtc, sEarlyCg.DeadlineBooking, creating: true);
        TrackSeededStart(seededStartsByClub, club1.Id, dDay3Cg);
        sEarlyCg.Bookings.Add(new SessionBooking(sEarlyCg.Id, user1.Id, null, BookingStatus.CONFIRMED, 0));
        sEarlyCg.Bookings.Add(new SessionBooking(sEarlyCg.Id, user2.Id, null, BookingStatus.CONFIRMED, 0));
        dbContext.BadmintonSessions.Add(sEarlyCg);

        // 10. Cuối tuần tới (+5 ngày) - Sáng (OPEN): CLB Hồ Tây
        var dDay5Th = VnDateTimeUtc(todayVn.AddDays(5), 7, 30);
        var sDay5Th = new BadmintonSession(
            club3.Id,
            "Hồ Tây Sunrise – Đánh đôi buổi sáng",
            dDay5Th,
            dDay5Th.AddHours(3),
            "Sân Cầu Lông Tây Hồ, 101 Xuân Diệu, Phường Quảng An, Tây Hồ, Hà Nội",
            courtCount: 2,
            targetPlayerPerCourt: 6,
            maxPlayers: 10,
            courtRentalCost: 300000,
            status: SessionStatus.OPEN,
            address: "101 Xuân Diệu, Tây Hồ, Hà Nội",
            lat: 21.0615m,
            lng: 105.8285m
        );
        TrackSeededStart(seededStartsByClub, club3.Id, dDay5Th);
        foreach (var pid in new[] { user2.Id, user3.Id, user5.Id, user7.Id })
        {
            sDay5Th.Bookings.Add(new SessionBooking(sDay5Th.Id, pid, null, BookingStatus.CONFIRMED, 0));
        }
        sDay5Th.Recruitments.Add(new GuestRecruitment(sDay5Th.Id, slotsNeeded: 2, minSkillLevel: SkillLevel.TB, sharedCost: 60000, scanRadiusKm: 6.0m, status: RecruitmentStatus.ACTIVE));
        dbContext.BadmintonSessions.Add(sDay5Th);

        // Sinh thêm các buổi lịch định kỳ 30 ngày tới cho CLB 1 & CLB 2 (bỏ qua trùng ngày/giờ demo)
        SeedRecurringSessions(club1, c1Schedules, nowOffset, daysAhead: 30, seededStartsByClub);
        SeedRecurringSessions(club2, c2Schedules, nowOffset, daysAhead: 30, seededStartsByClub);

        // =========================================================================
        // Sổ Quỹ Thực Tế CLB Cầu Giấy & Đống Đa (GroupLedgers khớp số liệu thực tế)
        // =========================================================================
        foreach (var session in new[] { sPast1, sPast2 })
        {
            AddDemoExpense(session, user1.Id, LedgerCategory.COURT_RENT, session.CourtRentalCost, "Tiền thuê sân");
            AddDemoExpense(session, user1.Id, LedgerCategory.SHUTTLE_EXPENSE,
                session.ShuttlecockUsed * session.ShuttlecockPrice.GetValueOrDefault(), "Tiền cầu lông");
        }

        dbContext.Notifications.AddRange(
            new Notification(user1.Id, "Đơn gia nhập nhóm", "Bạn đã được duyệt làm thành viên của CLB Cầu Lông Đống Đa Warriors", NotificationType.QUEUE),
            new Notification(user1.Id, "Nhắc nhở buổi chơi", "Buổi sinh hoạt CLB Cầu Giấy sắp diễn ra. Hãy đến khởi động đúng giờ nhé!", NotificationType.SESSION),
            new Notification(user1.Id, "Yêu cầu gia nhập mới", "Thành viên Bùi Khánh Linh vừa gửi đơn xin gia nhập CLB Cầu Lông Phong Trào Cầu Giấy", NotificationType.QUEUE),
            new Notification(admin.Id, "Thông báo hệ thống", "Hệ thống quản lý nhóm cầu lông LegendsTeamVN đã đồng bộ dữ liệu mẫu mới nhất", NotificationType.SESSION)
        );

        await SaveDemoChangesAsync(cancellationToken);
        await FinalizeDemoReputationAsync(club1, sPast1, [user1, user2, user3, user4, user5], 2, cancellationToken);
        await FinalizeDemoReputationAsync(club1, sPast2, [user1, user2, user4, user6, user7], 2, cancellationToken);
        await FinalizeDemoReputationAsync(club3, sPast3, [user2, user3, user5, user7, user8], 2, cancellationToken);
        await SeedReputationExampleAsync(club1, [user1, user2, user3], cancellationToken);
        logger.LogInformation("Clean, dynamic Badminton demo timeline seeded successfully.");
    }

    private void SeedMonthlyContribution(
        Guid clubId,
        GroupMember member,
        GroupFeeRule rule,
        AppUser user,
        DateOnly month,
        Guid actorId,
        DateTime utcNow,
        bool markPaid)
    {
        var issued = MonthlyContribution.Issue(member, rule, user.Gender, month, actorId, utcNow);
        if (issued.IsFailure) return;

        var contribution = issued.Value;
        if (markPaid)
        {
            var collected = contribution.ConfirmCollection(member, contribution.AmountDue, actorId, utcNow);
            if (collected.IsFailure) throw new InvalidOperationException(collected.Error.Message);
            var receipt = GroupLedger.CreateMonthlyReceipt(contribution, Guid.NewGuid());
            if (receipt.IsFailure) throw new InvalidOperationException(receipt.Error.Message);
            receipt.Value.ClearDomainEvents();
            dbContext.GroupLedgers.Add(receipt.Value);
        }

        contribution.ClearDomainEvents();
        dbContext.MonthlyContributions.Add(contribution);
    }

    private void AddDemoExpense(BadmintonSession session, Guid actorId, LedgerCategory category, decimal amount, string description)
    {
        var expense = new GroupLedger(session.GroupId, actorId, TransactionType.OUTFLOW, category, amount, description, session.Id);
        dbContext.GroupLedgers.Add(expense).Property(l => l.CreatedAt).CurrentValue = session.CompletedAt!.Value;
    }

    private BadmintonSession CreateSettledSession(
        Guid clubId,
        string title,
        DateTime startUtc,
        DateTime endUtc,
        string courtLocation,
        int courtCount,
        int maxPlayers,
        GroupFeeRule rule,
        IReadOnlyCollection<AppUser> players,
        IReadOnlyCollection<GroupMember> memberships,
        SettlementCosts costs,
        Guid actorId,
        IReadOnlyCollection<Guid> paidUserIds,
        bool markCompleted,
        IDictionary<Guid, List<DateTime>> seededStartsByClub)
    {
        var session = new BadmintonSession(
            clubId,
            title,
            startUtc,
            endUtc,
            courtLocation,
            courtCount: courtCount,
            targetPlayerPerCourt: Math.Max(4, maxPlayers / Math.Max(1, courtCount)),
            maxPlayers: maxPlayers,
            deadlineBooking: startUtc.AddHours(-2),
            courtRentalCost: costs.CourtRentalCost,
            status: SessionStatus.LOCKED);

        TrackSeededStart(seededStartsByClub, clubId, startUtc);

        foreach (var player in players)
        {
            session.Bookings.Add(CreateCheckedInBooking(session.Id, player.Id, actorId, startUtc));
        }

        var attendanceResult = session.CompleteAttendance(actorId, startUtc);
        if (attendanceResult.IsFailure)
            throw new InvalidOperationException(attendanceResult.Error.Message);

        if (markCompleted)
            AddDemoFinishedMatch(session);

        var publishUtc = endUtc.AddMinutes(10);
        if (publishUtc > DateTime.UtcNow)
            publishUtc = DateTime.UtcNow;

        var requestHash = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        var publishResult = session.PublishSettlement(
            rule,
            players,
            memberships.Select(member => member.MonthlyMembershipSince > startUtc
                ? new GroupMember(member.GroupId, member.UserId, member.RoleId, "DAILY") : member).ToArray(),
            costs,
            [],
            Guid.NewGuid(),
            requestHash,
            actorId,
            publishUtc,
            confirmRemainingNoShows: true);
        if (publishResult.IsFailure)
            throw new InvalidOperationException(publishResult.Error.Message);

        var paidSet = paidUserIds.ToHashSet();
        foreach (var fee in session.Fees)
        {
            if (paidSet.Contains(fee.UserId) && fee.Amount > 0 && fee.PaymentStatus == PaymentStatus.UNPAID)
            {
                fee.ConfirmCashPayment(session, actorId, publishUtc);
                var receipt = GroupLedger.CreateSessionFeeReceipt(session, fee);
                receipt.ClearDomainEvents();
                dbContext.GroupLedgers.Add(receipt);
            }
            fee.ClearDomainEvents();
        }

        if (markCompleted)
        {
            var completed = session.ChangeOperationalStatus(SessionStatus.COMPLETED, true, actorId, publishUtc);
            if (completed.IsFailure) throw new InvalidOperationException(completed.Error.Message);
        }

        session.ClearDomainEvents();
        return session;
    }

    private void SeedRecurringSessions(
        ClubGroup club,
        IEnumerable<GroupSchedule> schedules,
        DateTimeOffset nowOffset,
        int daysAhead,
        IDictionary<Guid, List<DateTime>> seededStartsByClub)
    {
        var occurrences = RecurringScheduleEngine.CalculateOccurrences(schedules, nowOffset, daysAhead);
        foreach (var (schedule, startUtc, endUtc) in occurrences)
        {
            if (HasNearbySession(seededStartsByClub, club.Id, startUtc))
            {
                continue;
            }

            var session = club.CreateRecurringSession(schedule, startUtc, endUtc);
            TrackSeededStart(seededStartsByClub, club.Id, startUtc);
            dbContext.BadmintonSessions.Add(session);
        }
    }

    private static void TrackSeededStart(IDictionary<Guid, List<DateTime>> map, Guid clubId, DateTime startUtc)
    {
        if (!map.TryGetValue(clubId, out var list))
        {
            list = new List<DateTime>();
            map[clubId] = list;
        }
        list.Add(startUtc);
    }

    private static bool HasNearbySession(IDictionary<Guid, List<DateTime>> map, Guid clubId, DateTime startUtc)
    {
        return map.TryGetValue(clubId, out var list) &&
               list.Any(existing => Math.Abs((existing - startUtc).TotalHours) < 12);
    }

    private static DateTime VnDateTimeUtc(DateOnly dateVn, int hour, int minute)
    {
        var local = dateVn.ToDateTime(new TimeOnly(hour, minute), DateTimeKind.Unspecified);
        return TimeZoneInfo.ConvertTimeToUtc(local, VietnamTimeZone);
    }

    private async Task SeedReputationExampleAsync(ClubGroup club, AppUser[] players, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var end = now.AddHours(-2);
        var attendanceClosedAt = end.AddMinutes(-1);
        var session = new BadmintonSession(club.Id, "Buổi mẫu đánh giá uy tín", end.AddHours(-2), end,
            club.FixedVenueName ?? "Sân cầu lông", courtCount: 1, maxPlayers: 4);
        foreach (var player in players)
        {
            var booking = new SessionBooking(session.Id, player.Id);
            if (player.Id == players[2].Id)
                booking.MarkNoShow(players[0].Id, attendanceClosedAt);
            else
                booking.MarkPresent(player.Id, session.StartTime);
            session.Bookings.Add(booking);
        }
        var ids = players.Select(p => p.Id).ToArray();
        var attendance = session.CompleteAttendance(players[0].Id, attendanceClosedAt);
        if (attendance.IsFailure) throw new InvalidOperationException(attendance.Error.Message);
        AddDemoFinishedMatch(session);
        var memberships = await dbContext.GroupMembers.Where(m => m.GroupId == club.Id && ids.Contains(m.UserId)).ToListAsync(cancellationToken);
        var rule = await dbContext.GroupFeeRules.Where(r => r.GroupId == club.Id).OrderByDescending(r => r.AppliedAt).FirstAsync(cancellationToken);
        var published = session.PublishSettlement(rule, players, memberships, new SettlementCosts(0, 0, 0, 0), [],
            Guid.NewGuid(), new string('a', 64), players[0].Id, end);
        if (published.IsFailure) throw new InvalidOperationException(published.Error.Message);
        var completed = session.ChangeOperationalStatus(SessionStatus.COMPLETED, true, players[0].Id, end);
        if (completed.IsFailure) throw new InvalidOperationException(completed.Error.Message);
        session.ClearDomainEvents();
        dbContext.BadmintonSessions.Add(session);
        await FinalizeDemoReputationAsync(club, session, players, 2, cancellationToken);
    }

    private async Task FinalizeDemoReputationAsync(ClubGroup club, BadmintonSession session,
        AppUser[] players, int reviewCount, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var members = await dbContext.GroupMembers.Where(m => m.GroupId == club.Id && !m.IsDeleted && m.Status == ClubMemberStatus.ACTIVE &&
                (m.MemberType == "MONTHLY" || m.MemberType == "DAILY") && m.User.IsActive && !m.User.IsDeleted)
            .Select(m => m.RoleEntity.GroupId == club.Id && !m.RoleEntity.IsDeleted &&
                m.RoleEntity.RolePermissions.Any(p => p.Permission.PermissionCode == GroupPermissions.Finance.LedgerView)).ToListAsync(cancellationToken);
        var attending = session.Bookings.Count(b => b.Status == BookingStatus.CHECKED_IN);
        var ledger = await dbContext.GroupLedgers.Where(l => l.SessionId == session.Id).ToListAsync(cancellationToken);
        var courtsUsed = session.Matches.Where(m => m.Status == MatchStatus.FINISHED).Select(m => m.CourtNumber).Distinct().Count();
        var expenses = ledger.Count(l => l.TransactionType == TransactionType.OUTFLOW);
        var quality = new QualitySessionEvidence(0, expenses, members.Count(x => x), members.Count, attending, courtsUsed);
        if (!session.AssessReputation(quality, session.Fees.ToArray(), ledger, [], now))
            throw new InvalidOperationException("Không thể tạo bằng chứng uy tín cho buổi mẫu.");
        session.ClearDomainEvents();
        foreach (var booking in session.Bookings.Where(b => b.ReputationReviewEligible).Take(reviewCount))
            dbContext.GroupReviews.Add(GroupReview.CreateForSession(session, booking, booking.UserId == players[0].Id ? 5 : 4,
                "Buổi mẫu để kiểm tra đánh giá và điểm uy tín.", now));
        var repository = new ReputationRepository(dbContext);
        var ids = players.Select(p => p.Id).ToArray();
        var history = await repository.GetHistoriesAsync(ids, cancellationToken);
        foreach (var player in players)
        {
            player.RebuildReputation(history[player.Id], now);
            player.ClearDomainEvents();
        }
        var sources = await repository.GetQualitySourcesAsync(club.Id, cancellationToken);
        club.RebuildQuality(sources.Ratings, sources.Sessions, now);
        await SaveDemoChangesAsync(cancellationToken);
    }

    private static void AddDemoFinishedMatch(BadmintonSession session)
    {
        var players = session.Bookings.Where(b => b.Status == BookingStatus.CHECKED_IN).Take(4).ToArray();
        var start = session.StartTime.AddMinutes(5);
        var match = new SessionMatch(session.Id, 1, 1, start);
        for (var i = 0; i < players.Length; i++)
            match.Players.Add(new MatchPlayer(match.Id, players[i].UserId, i < players.Length / 2 ? SideTeam.TEAM_A : SideTeam.TEAM_B));
        match.StartMatch(start);
        match.EndMatch(start.AddMinutes(20));
        session.Matches.Add(match);
    }

    private async Task SaveDemoChangesAsync(CancellationToken cancellationToken)
    {
        foreach (var entry in dbContext.ChangeTracker.Entries<ClubGroup>().Where(e => e.State == EntityState.Added))
            entry.Property(c => c.CreatedAt).CurrentValue = DemoClubCreatedAt;
        foreach (var entry in dbContext.ChangeTracker.Entries<GroupFeeRule>().Where(e => e.State == EntityState.Added))
            entry.Property(r => r.AppliedAt).CurrentValue = DemoClubCreatedAt;

        foreach (var entry in dbContext.ChangeTracker.Entries<GroupMember>()
                     .Where(e => e.State == EntityState.Added && e.Entity.Status == ClubMemberStatus.ACTIVE))
        {
            entry.Property(m => m.JoinedAt).CurrentValue = DemoMonthlyStart.AddDays(-35 + Random.Shared.Next(14));
            if (entry.Entity.MemberType == "MONTHLY")
                entry.Property(m => m.MonthlyMembershipSince).CurrentValue = DemoMonthlyStart;
        }
        var newSessions = dbContext.ChangeTracker.Entries<BadmintonSession>().Where(e => e.State == EntityState.Added)
            .ToDictionary(e => e.Entity.Id, e => e.Entity);
        foreach (var entry in dbContext.ChangeTracker.Entries<SessionBooking>().Where(e => e.State == EntityState.Added))
        {
            if (!newSessions.TryGetValue(entry.Entity.SessionId, out var session) || entry.Entity.BookedAt <= session.DeadlineBooking)
                continue;
            var bookedAt = session.DeadlineBooking.AddMinutes(-30);
            entry.Property(b => b.BookedAt).CurrentValue = bookedAt;
            entry.Property(b => b.QueueEnteredAt).CurrentValue = bookedAt;
        }
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static SessionBooking CreateCheckedInBooking(Guid sessionId, Guid userId, Guid actorId, DateTime markedAt)
    {
        var booking = new SessionBooking(sessionId, userId);
        booking.MarkPresent(actorId, markedAt);
        return booking;
    }

    private async Task<(GroupRole hostRole, GroupRole deputyRole, GroupRole treasurerRole, GroupRole memberRole, GroupRole guestRole)> CreateClubRolesAsync(
        ClubGroup club,
        List<GroupPermission> allPermissions,
        CancellationToken cancellationToken)
    {
        var hostRole = new GroupRole(club.Id, "Host", "Chủ phòng sở hữu toàn quyền quản trị", isDefault: false);
        var deputyRole = new GroupRole(club.Id, "Phó nhóm", "Hỗ trợ Host điều hành buổi chơi và thành viên", isDefault: false);
        var treasurerRole = new GroupRole(club.Id, "Thủ quỹ", "Quản lý thu chi và quỹ nhóm", isDefault: false);
        var memberRole = new GroupRole(club.Id, "Thành viên", "Thành viên chính thức của câu lạc bộ", isDefault: true);
        var guestRole = new GroupRole(club.Id, "Khách vãng lai", "Người chơi tham gia giao lưu theo buổi", isDefault: false);

        dbContext.GroupRoles.AddRange(hostRole, deputyRole, treasurerRole, memberRole, guestRole);
        await SaveDemoChangesAsync(cancellationToken);

        await GroupPermissionSeeder.AssignRolePermissionsAsync(dbContext, hostRole.Id, "Host", allPermissions, cancellationToken);
        await GroupPermissionSeeder.AssignRolePermissionsAsync(dbContext, deputyRole.Id, "Phó nhóm", allPermissions, cancellationToken);
        await GroupPermissionSeeder.AssignRolePermissionsAsync(dbContext, treasurerRole.Id, "Thủ quỹ", allPermissions, cancellationToken);
        await GroupPermissionSeeder.AssignRolePermissionsAsync(dbContext, memberRole.Id, "Thành viên", allPermissions, cancellationToken);
        await GroupPermissionSeeder.AssignRolePermissionsAsync(dbContext, guestRole.Id, "Khách vãng lai", allPermissions, cancellationToken);

        await SaveDemoChangesAsync(cancellationToken);
        return (hostRole, deputyRole, treasurerRole, memberRole, guestRole);
    }
}
