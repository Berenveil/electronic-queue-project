using App.Data;
using App.Data.Entities;
using App.Features.Tickets;
using Microsoft.EntityFrameworkCore;

namespace App.Features.Schedules;

public record WorkInterval(TimeOnly Start, TimeOnly End)
{
    public string FormatTime() => $"{Start:HH:mm}–{End:HH:mm}";
    public bool Overlaps(WorkInterval other) => Start < other.End && other.Start < End;
}

public record DayAvailability(int Revision, List<WorkInterval> Intervals, List<WorkInterval> Booked, string? LastChange);
public record EditIntervalRequest(int Revision, string Action, TimeOnly Start, TimeOnly End, TimeOnly? NewStart);

public class AvailabilityService(AppDbContext db)
{
    public async Task<DayAvailability> GetDayAsync(int employeeId, DateOnly date)
    {
        var schedule = await db.Schedules.AsNoTracking()
            .SingleOrDefaultAsync(s => s.EmployeeId == employeeId && s.WorkDate == date);
        if (schedule is null)
        {
            if (!await db.Employees.AnyAsync(e => e.Id == employeeId))
                throw new TicketException("Врач не найден", 404);
            return new DayAvailability(0, [], [], null);
        }

        var intervals = await db.ScheduleIntervals.AsNoTracking()
            .Where(i => i.ScheduleId == schedule.Id)
            .OrderBy(i => i.Start)
            .Select(i => new WorkInterval(i.Start, i.End))
            .ToListAsync();
        var appointments = await db.Appointments.AsNoTracking()
            .Where(a => a.EmployeeId == employeeId && DateOnly.FromDateTime(a.ScheduledAt) == date
                && a.Status != "cancelled" && a.Status != "no_show")
            .OrderBy(a => a.ScheduledAt)
            .Select(a => new { a.ScheduledAt, a.Service.DurationMin })
            .ToListAsync();
        var booked = appointments.Select(a => new WorkInterval(
            TimeOnly.FromDateTime(a.ScheduledAt), TimeOnly.FromDateTime(a.ScheduledAt.AddMinutes(a.DurationMin))
        )).ToList();
        return new DayAvailability(schedule.Revision, intervals, booked, schedule.LastChange);
    }

    public async Task EditAsync(int employeeId, DateOnly date, EditIntervalRequest request)
    {
        var source = new WorkInterval(request.Start, request.End);
        if (source.Start >= source.End || request.Action is not ("move" or "block" or "add"))
            throw new TicketException("Выберите действие и укажите интервал в пределах одного дня.");

        // SQLite reserves the writer before we read availability or check existing tickets.
        await using var transaction = await db.Database.BeginTransactionAsync();
        var day = await GetDayAsync(employeeId, date);
        if (request.Revision != day.Revision)
            throw new TicketException("Расписание уже изменилось. Обновите его и проверьте время.", 409);

        if (day.Booked.Any(source.Overlaps))
            throw new TicketException("В этот интервал уже записан пациент.", 409);

        var intervals = day.Intervals;
        string change;
        if (request.Action == "add")
        {
            if (intervals.Any(source.Overlaps))
                throw new TicketException("Это время пересекается с открытым интервалом.", 409);
            change = $"открыт интервал {source.FormatTime()}.";
            // Reopening a break restores continuous hours for longer services too.
            var before = intervals.Find(i => i.End == source.Start);
            var after = intervals.Find(i => i.Start == source.End);
            intervals.RemoveAll(i => i == before || i == after);
            intervals.Add(new WorkInterval(before?.Start ?? source.Start, after?.End ?? source.End));
        }
        else
        {
            if (!Covers(intervals, source))
                throw new TicketException("Выбранное время не входит в доступные часы приёма.", 409);
            intervals = Exclude(intervals, source);
            change = $"закрыт интервал {source.FormatTime()}.";
            if (request.Action == "move")
            {
                if (request.NewStart is not TimeOnly start)
                    throw new TicketException("Укажите новое время начала.");
                if (start == source.Start)
                    throw new TicketException("Новое время совпадает с исходным.");
                var end = start.ToTimeSpan() + (source.End - source.Start);
                if (end >= TimeSpan.FromDays(1))
                    throw new TicketException("Перенесённый интервал должен закончиться в тот же день.");
                var target = new WorkInterval(start, TimeOnly.FromTimeSpan(end));
                if (day.Booked.Any(target.Overlaps))
                    throw new TicketException("На новое время уже записан пациент.", 409);
                if (day.Intervals.Any(i => i.Overlaps(target) && !i.Overlaps(source)))
                    throw new TicketException("Новое время пересекается с другим интервалом приёма.", 409);

                // Keep the new start as a slot boundary even when moving within open hours.
                intervals = Exclude(intervals, target);
                intervals.Add(target);
                change = $"интервал {source.FormatTime()} перенесён на {target.FormatTime()}.";
            }
        }

        var schedule = await db.Schedules.SingleOrDefaultAsync(s => s.EmployeeId == employeeId && s.WorkDate == date);
        if (schedule is null)
        {
            schedule = new Schedule { EmployeeId = employeeId, WorkDate = date };
            db.Schedules.Add(schedule);
        }
        else
        {
            schedule.Revision++;
            await db.ScheduleIntervals.Where(i => i.ScheduleId == schedule.Id).ExecuteDeleteAsync();
        }
        schedule.LastChange = change;
        foreach (var interval in intervals)
            schedule.Intervals.Add(new ScheduleInterval { Start = interval.Start, End = interval.End });
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    private static bool Covers(List<WorkInterval> intervals, WorkInterval requested)
    {
        var cursor = requested.Start;
        foreach (var interval in intervals)
        {
            if (interval.Start > cursor) break;
            if (interval.End > cursor) cursor = interval.End;
            if (cursor >= requested.End) return true;
        }
        return false;
    }

    private static List<WorkInterval> Exclude(List<WorkInterval> intervals, WorkInterval cut)
    {
        var result = new List<WorkInterval>();
        foreach (var interval in intervals)
        {
            if (!interval.Overlaps(cut))
            {
                result.Add(interval);
                continue;
            }
            if (interval.Start < cut.Start) result.Add(interval with { End = cut.Start });
            if (cut.End < interval.End) result.Add(interval with { Start = cut.End });
        }
        return result;
    }
}
