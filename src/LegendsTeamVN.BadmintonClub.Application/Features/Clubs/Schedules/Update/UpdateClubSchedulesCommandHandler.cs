using System.Globalization;
using LegendsTeamVN.BadmintonClub.Domain.Entities;
using LegendsTeamVN.BadmintonClub.Domain.Enums;
using LegendsTeamVN.BadmintonClub.Domain.Repositories;
using LegendsTeamVN.BadmintonClub.Domain.Services;
using LegendsTeamVN.Core.Application.Messaging.CQRS;
using LegendsTeamVN.Core.Utilities.Results;
using Microsoft.EntityFrameworkCore;

namespace LegendsTeamVN.BadmintonClub.Application.Features.Clubs.Schedules.Update;

public sealed class UpdateClubSchedulesCommandHandler(
    IClubRepository clubRepository,
    IScheduleRepository scheduleRepository,
    ISessionRepository sessionRepository,
    TimeProvider clock) : ICommandHandler<UpdateClubSchedulesCommand>
{
    public async Task<Result> Handle(UpdateClubSchedulesCommand command, CancellationToken cancellationToken)
    {
        var club = await clubRepository.FindByIdAsync(command.ClubId, cancellationToken);
        if (club is null)
        {
            return Result.Failure(Error.NotFound("Club.NotFound", "Không tìm thấy câu lạc bộ."));
        }

        if (command.Request.CourtCount.HasValue || command.Request.CourtRentalCost.HasValue)
        {
            club.UpdateCourtDefaults(
                command.Request.CourtCount ?? club.CourtCount,
                command.Request.CourtRentalCost ?? club.CourtRentalCost
            );
            clubRepository.Update(club);
        }

        var existingSchedules = await scheduleRepository.FindAll(s => s.GroupId == command.ClubId).ToListAsync(cancellationToken);
        scheduleRepository.RemoveMultiple(existingSchedules);

        // Deduplicate schedules by DayOfWeek to ensure only 1 active schedule per weekday
        var distinctItems = command.Request.Schedules
            .GroupBy(s => s.DayOfWeek)
            .Select(g => g.First())
            .ToList();

        var newSchedules = new List<GroupSchedule>();
        foreach (var item in distinctItems)
        {
            if (TimeOnly.TryParse(item.StartTime, CultureInfo.InvariantCulture, out var startTime) &&
                TimeOnly.TryParse(item.EndTime, CultureInfo.InvariantCulture, out var endTime))
            {
                var newSchedule = new GroupSchedule(
                    groupId: command.ClubId,
                    dayOfWeek: item.DayOfWeek,
                    startTime: startTime,
                    endTime: endTime,
                    isActive: true
                );

                scheduleRepository.Add(newSchedule);
                newSchedules.Add(newSchedule);
            }
        }

        // Tự động sinh lịch tập cho 60 ngày tới dựa trên khung giờ cố định
        var nowUtc = clock.GetUtcNow();
        var maxHorizonUtc = nowUtc.AddDays(60).UtcDateTime;

        var futureSessions = await sessionRepository.FindAll(
            s => s.GroupId == command.ClubId && !s.IsDeleted && s.StartTime >= nowUtc.UtcDateTime && s.StartTime <= maxHorizonUtc,
            s => s.Bookings
        ).AsTracking().ToListAsync(cancellationToken);

        var futureOpenSessions = futureSessions
            .Where(s => s.Status == SessionStatus.OPEN)
            .ToList();

        var occurrences = RecurringScheduleEngine.CalculateOccurrences(newSchedules, nowUtc, daysAhead: 60);
        var validOccurrenceStartTimes = occurrences.Select(o => o.StartUtc).ToList();
        var newActiveDaysOfWeek = newSchedules.Select(s => s.DayOfWeek).ToHashSet();

        // Dọn dẹp các buổi chơi định kỳ tự động cũ không còn nằm trong lịch mới hoặc bị trùng lặp
        var sessionsToRemove = new List<BadmintonSession>();
        var seenStartTimes = new List<DateTime>();

        foreach (var session in futureOpenSessions)
        {
            var hasActiveBookings = session.Bookings.Any(b => !b.IsDeleted && b.Status is BookingStatus.CONFIRMED or BookingStatus.WAITING or BookingStatus.CHECKED_IN);
            if (!hasActiveBookings && session.Title.StartsWith("Buổi sinh hoạt"))
            {
                var sessionVn = new DateTimeOffset(session.StartTime, TimeSpan.Zero).ToOffset(RecurringScheduleEngine.VietnamTimeOffset);
                var sessionDow = (int)sessionVn.DayOfWeek;

                var isStillInSchedule = newActiveDaysOfWeek.Contains(sessionDow);
                var matchesOccurrence = validOccurrenceStartTimes.Any(t => Math.Abs((t - session.StartTime).TotalMinutes) < 30);
                var isDuplicate = seenStartTimes.Any(t => Math.Abs((t - session.StartTime).TotalMinutes) < 30);

                if (!isStillInSchedule || !matchesOccurrence || isDuplicate)
                {
                    sessionsToRemove.Add(session);
                    continue;
                }
            }

            seenStartTimes.Add(session.StartTime);
        }

        if (sessionsToRemove.Count > 0)
        {
            sessionRepository.RemoveMultiple(sessionsToRemove);
            foreach (var s in sessionsToRemove)
            {
                futureOpenSessions.Remove(s);
            }
        }

        // Tạo các buổi chơi mới cho các occurrence chưa có buổi chơi (tính cả các buổi đã khóa/đang chơi/hoàn thành)
        var removedSet = sessionsToRemove.ToHashSet();
        var remainingStartTimes = futureSessions
            .Where(s => !removedSet.Contains(s))
            .Select(s => s.StartTime)
            .ToList();
        foreach (var (schedule, startUtc, endUtc) in occurrences)
        {
            if (!remainingStartTimes.Any(t => Math.Abs((t - startUtc).TotalMinutes) < 30))
            {
                var session = club.CreateRecurringSession(schedule, startUtc, endUtc);
                sessionRepository.Add(session);
                remainingStartTimes.Add(startUtc);
            }
        }

        // Đồng bộ cập nhật số sân và tiền thuê cho các buổi chơi sắp tới chưa chốt
        if (command.Request.CourtCount.HasValue || command.Request.CourtRentalCost.HasValue)
        {
            foreach (var s in futureOpenSessions)
            {
                s.UpdateCourtInfo(
                    command.Request.CourtCount ?? club.CourtCount,
                    command.Request.CourtRentalCost ?? club.CourtRentalCost
                );
            }
        }

        return Result.Success();
    }
}
