using App.Data;
using App.Data.Entities;
using App.Features.Tickets;
using Microsoft.EntityFrameworkCore;

namespace App.Features.Queue;

public record RoomPanel(int EmployeeId, string DoctorName, string Status, bool IsBusy);
public record QueueSummary(RoomPanel? Room, int WaitingCount, int? AverageWaitMinutes, int PeriodDays);
public record ReceptionStatusRequest(string Status);

public class QueueService(AppDbContext db, TimeZoneInfo clinicTimeZone)
{
    private const int PeriodDays = 7;

    private IQueryable<RoomPanel> RoomsOn(DateOnly date, int? employeeId = null) =>
        db.Schedules.AsNoTracking().Where(s => s.WorkDate == date && (employeeId == null || s.EmployeeId == employeeId))
            .OrderBy(s => s.Employee.LastName).ThenBy(s => s.Employee.FirstName)
            .Select(s => new RoomPanel(s.EmployeeId,
                (s.Employee.LastName + " " + s.Employee.FirstName + " " + (s.Employee.MiddleName ?? "")).Trim(),
                s.ReceptionStatus, s.ReceptionStatus == ReceptionState.InProgress || db.Appointments.Any(a =>
                    a.EmployeeId == s.EmployeeId && DateOnly.FromDateTime(a.ScheduledAt) == date && a.Status == "in_progress")));

    public Task<List<RoomPanel>> GetBoardAsync(DateOnly date) => RoomsOn(date).ToListAsync();

    public async Task<QueueSummary> GetSummaryAsync(int employeeId, DateOnly date)
    {
        var room = await RoomsOn(date, employeeId).SingleOrDefaultAsync();
        if (room is null && !await db.Employees.AnyAsync(e => e.Id == employeeId))
            throw new TicketException("Врач не найден", 404);
        var waiting = await db.Appointments.CountAsync(a => a.EmployeeId == employeeId &&
            DateOnly.FromDateTime(a.ScheduledAt) == date && a.Status == "waiting");
        if (waiting == 0) return new QueueSummary(room, 0, null, PeriodDays);

        var now = DateTime.UtcNow;
        var since = now.AddDays(-PeriodDays);
        var visits = await db.Appointments.AsNoTracking()
            .Where(a => a.EmployeeId == employeeId && a.Status == "completed" &&
                a.CompletedAtUtc >= since && a.CompletedAtUtc <= now && a.CalledAtUtc != null)
            .Select(a => new { a.ScheduledAt, a.CreatedAt, Called = a.CalledAtUtc!.Value })
            .ToListAsync();
        int? average = null;
        if (visits.Count > 0)
        {
            var minutes = visits.Average(v =>
            {
                var bookedFor = TimeZoneInfo.ConvertTimeToUtc(v.ScheduledAt, clinicTimeZone);
                var start = bookedFor > v.CreatedAt ? bookedFor : v.CreatedAt;
                return Math.Max(0, (v.Called - start).TotalMinutes);
            });
            average = (int)Math.Round(minutes, MidpointRounding.AwayFromZero);
        }
        return new QueueSummary(room, waiting, average, PeriodDays);
    }

    public async Task SetStatusAsync(int employeeId, DateOnly date, string status)
    {
        if (status is not (ReceptionState.Waiting or ReceptionState.InProgress or ReceptionState.Paused or ReceptionState.Finished))
            throw new TicketException("Неизвестный статус приёма.");
        await using var transaction = await db.Database.BeginTransactionAsync();
        var schedule = await db.Schedules.SingleOrDefaultAsync(s => s.EmployeeId == employeeId && s.WorkDate == date)
            ?? throw new TicketException("На этот день у врача нет расписания.", 404);
        if ((status is ReceptionState.Waiting or ReceptionState.Finished) && await db.Appointments.AnyAsync(a =>
            a.EmployeeId == employeeId && DateOnly.FromDateTime(a.ScheduledAt) == date && a.Status == "in_progress"))
            throw new TicketException("Сначала завершите текущий приём пациента.", 409);

        schedule.ReceptionStatus = status;
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }
}
