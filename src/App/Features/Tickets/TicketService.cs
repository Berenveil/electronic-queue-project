using App.Data;
using App.Data.Entities;
using App.Features.Schedules;
using Microsoft.EntityFrameworkCore;

namespace App.Features.Tickets;

public class TicketService(AppDbContext db, AvailabilityService availability)
{
    public async Task<TicketResponse> CreateTicketAsync(CreateTicketRequest request)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        var employee = await db.Employees
            .FirstOrDefaultAsync(e => e.Id == request.EmployeeId)
            ?? throw new TicketException("Врач не найден", 404);

        var service = await GetDoctorServiceAsync(employee.Id, request.ServiceId);
        var workDate = DateOnly.FromDateTime(request.ScheduledAt);
        var day = await availability.GetDayAsync(request.EmployeeId, workDate);
        if (day.Revision == 0)
            throw new TicketException("Врач не работает в выбранный день");

        var appointmentEnd = request.ScheduledAt.AddMinutes(service.DurationMin);
        var requested = new WorkInterval(TimeOnly.FromDateTime(request.ScheduledAt), TimeOnly.FromDateTime(appointmentEnd));
        if (DateOnly.FromDateTime(appointmentEnd) != workDate ||
            !day.Intervals.Any(i => i.Start <= requested.Start && requested.End <= i.End))
            throw new TicketException("Выбранное время недоступно. Выберите другое время.", 409);
        if (day.Booked.Any(requested.Overlaps))
            throw new TicketException("Выбранное время уже занято. Выберите другое время.", 409);

        var phone = request.Phone.Trim();
        var client = await db.Clients.FirstOrDefaultAsync(c => c.Phone == phone);

        if (client is null)
        {
            if (string.IsNullOrWhiteSpace(request.LastName) || string.IsNullOrWhiteSpace(request.FirstName))
                throw new TicketException("Для нового пациента укажите фамилию и имя");

            client = new Client
            {
                LastName = request.LastName.Trim(),
                FirstName = request.FirstName.Trim(),
                MiddleName = request.MiddleName?.Trim(),
                Phone = phone,
                Email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim(),
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            db.Clients.Add(client);
            await db.SaveChangesAsync();
        }
        else if (!string.IsNullOrWhiteSpace(request.Email) && string.IsNullOrWhiteSpace(client.Email))
        {
            client.Email = request.Email.Trim();
            client.UpdatedAt = DateTime.UtcNow;
        }

        var ticketNumber = await GenerateTicketNumberAsync();

        var appointment = new Appointment
        {
            TicketNumber = ticketNumber,
            ClientId = client.Id,
            EmployeeId = employee.Id,
            ServiceId = service.Id,
            ScheduledAt = request.ScheduledAt,
            Status = "waiting",
            PriceFinal = service.Price,
            CreatedAt = DateTime.UtcNow
        };

        db.Appointments.Add(appointment);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();

        return await GetByTicketNumberAsync(ticketNumber);
    }

    public async Task<TicketResponse> GetByTicketNumberAsync(string ticketNumber)
    {
        var appointment = await db.Appointments
            .Include(a => a.Client)
            .Include(a => a.Employee)
            .Include(a => a.Service)
            .Include(a => a.Room)
            .FirstOrDefaultAsync(a => a.TicketNumber == ticketNumber)
            ?? throw new TicketException("Талон не найден", 404);

        return Map(appointment);
    }

    public async Task<List<TimeSlotDto>> GetAvailableSlotsAsync(int employeeId, int serviceId, DateOnly date)
    {
        var service = await GetDoctorServiceAsync(employeeId, serviceId);
        var day = await availability.GetDayAsync(employeeId, date);
        var duration = service.DurationMin;
        var slots = new List<TimeSlotDto>();
        foreach (var interval in day.Intervals)
        {
            var until = date.ToDateTime(interval.End);
            for (var t = date.ToDateTime(interval.Start); t.AddMinutes(duration) <= until; t = t.AddMinutes(duration))
            {
                var end = t.AddMinutes(duration);
                var slot = new WorkInterval(TimeOnly.FromDateTime(t), TimeOnly.FromDateTime(end));
                if (!day.Booked.Any(slot.Overlaps)) slots.Add(new TimeSlotDto(t, end));
            }
        }

        return slots;
    }

    public async Task<TicketResponse> CancelAsync(string ticketNumber)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        var appointment = await db.Appointments
            .FirstOrDefaultAsync(a => a.TicketNumber == ticketNumber)
            ?? throw new TicketException("Талон не найден", 404);

        if (appointment.Status is "cancelled" or "completed" or "no_show")
            throw new TicketException("Эту запись уже нельзя отменить");

        if (appointment.Status is "called" or "in_progress")
            throw new TicketException("Приём уже начат, отмена невозможна");

        appointment.Status = "cancelled";
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return await GetByTicketNumberAsync(ticketNumber);
    }

    public async Task<List<DoctorDayAppointmentDto>> GetDoctorDayScheduleAsync(int employeeId, DateOnly date)
    {
        if (!await db.Employees.AnyAsync(e => e.Id == employeeId))
            throw new TicketException("Врач не найден", 404);

        return await db.Appointments
            .AsNoTracking()
            .Include(a => a.Client)
            .Include(a => a.Service)
            .Where(a => a.EmployeeId == employeeId
                        && DateOnly.FromDateTime(a.ScheduledAt) == date
                        && a.Status != "cancelled")
            .OrderBy(a => a.ScheduledAt)
            .Select(a => new DoctorDayAppointmentDto(
                a.Id,
                a.TicketNumber,
                a.ScheduledAt,
                a.Status,
                (a.Client.LastName + " " + a.Client.FirstName + " " + (a.Client.MiddleName ?? "")).Trim(),
                a.Service.Name,
                a.Service.DurationMin
            ))
            .ToListAsync();
    }

    public async Task<CallNextResponse> CallNextAsync(int employeeId, DateOnly? date = null)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        var queue = db.Appointments.Where(a => a.EmployeeId == employeeId);
        if (date.HasValue)
            queue = queue.Where(a => DateOnly.FromDateTime(a.ScheduledAt) == date.Value);
        var alreadyCalled = await queue.AnyAsync(a => a.Status == "called" || a.Status == "in_progress");
        if (alreadyCalled)
            throw new TicketException("Сначала завершите или отметьте текущего вызванного пациента");

        var next = await queue
            .Include(a => a.Client)
            .Where(a => a.Status == "waiting")
            .OrderBy(a => a.ScheduledAt)
            .FirstOrDefaultAsync()
            ?? throw new TicketException("Нет ожидающих пациентов", 404);

        EnsureReceptionOpen(await GetScheduleAsync(next));
        next.Status = "called";
        next.CalledAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync();
        await transaction.CommitAsync();

        return new CallNextResponse(
            next.TicketNumber,
            $"{next.Client.LastName} {next.Client.FirstName}".Trim(),
            next.ScheduledAt,
            next.Status);
    }

    public async Task<TicketResponse> MarkNoShowAsync(string ticketNumber)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        var appointment = await db.Appointments
            .FirstOrDefaultAsync(a => a.TicketNumber == ticketNumber)
            ?? throw new TicketException("Талон не найден", 404);

        if (appointment.Status is not ("waiting" or "called"))
            throw new TicketException("Неявку можно поставить только для ожидающего или вызванного");

        appointment.Status = "no_show";
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return await GetByTicketNumberAsync(ticketNumber);
    }

    public async Task<TicketResponse> StartAsync(string ticketNumber)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        var appointment = await db.Appointments
            .FirstOrDefaultAsync(a => a.TicketNumber == ticketNumber)
            ?? throw new TicketException("Талон не найден", 404);

        if (appointment.Status != "called")
            throw new TicketException("Начать можно только вызванного пациента");

        var schedule = await GetScheduleAsync(appointment);
        EnsureReceptionOpen(schedule);
        if (schedule != null) schedule.ReceptionStatus = ReceptionState.InProgress;
        appointment.Status = "in_progress";
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return await GetByTicketNumberAsync(ticketNumber);
    }

    public async Task<TicketResponse> CompleteAsync(string ticketNumber)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        var appointment = await db.Appointments
            .FirstOrDefaultAsync(a => a.TicketNumber == ticketNumber)
            ?? throw new TicketException("Талон не найден", 404);

        if (appointment.Status is not ("called" or "in_progress"))
            throw new TicketException("Завершить можно только текущий приём");

        var schedule = await GetScheduleAsync(appointment);
        if (schedule?.ReceptionStatus == ReceptionState.InProgress && !await db.Appointments.AnyAsync(a =>
            a.EmployeeId == appointment.EmployeeId && a.Id != appointment.Id && a.Status == "in_progress" &&
            DateOnly.FromDateTime(a.ScheduledAt) == schedule.WorkDate))
            schedule.ReceptionStatus = ReceptionState.Waiting;
        appointment.Status = "completed";
        appointment.CompletedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return await GetByTicketNumberAsync(ticketNumber);
    }

    private static TicketResponse Map(Appointment a) => new(
        a.Id,
        a.TicketNumber,
        a.Status,
        a.ScheduledAt,
        a.Service.DurationMin,
        a.PriceFinal ?? a.Service.Price,
        $"{a.Client.LastName} {a.Client.FirstName} {a.Client.MiddleName}".Trim(),
        $"{a.Employee.LastName} {a.Employee.FirstName} {a.Employee.MiddleName}".Trim(),
        a.Service.Name,
        a.Room?.Number,
        a.EmployeeId);

    private Task<Schedule?> GetScheduleAsync(Appointment appointment)
    {
        var date = DateOnly.FromDateTime(appointment.ScheduledAt);
        return db.Schedules.SingleOrDefaultAsync(s => s.EmployeeId == appointment.EmployeeId && s.WorkDate == date);
    }

    private async Task<Service> GetDoctorServiceAsync(int employeeId, int serviceId)
    {
        var service = await db.Services.FindAsync(serviceId) ?? throw new TicketException("Услуга не найдена", 404);
        if (!await db.EmployeeServices.AnyAsync(es => es.EmployeeId == employeeId && es.ServiceId == serviceId))
            throw new TicketException("Этот врач не оказывает выбранную услугу");
        if (service.DurationMin <= 0)
            throw new TicketException("Для услуги не указана длительность приёма.");
        return service;
    }

    private static void EnsureReceptionOpen(Schedule? schedule)
    {
        if (schedule?.ReceptionStatus is ReceptionState.Paused or ReceptionState.Finished)
            throw new TicketException("Сначала возобновите приём в кабинете врача.", 409);
    }

    private async Task<string> GenerateTicketNumberAsync()
    {
        var year = DateTime.UtcNow.Year;
        var prefix = $"T-{year}-";

        var last = await db.Appointments
            .Where(a => a.TicketNumber.StartsWith(prefix))
            .OrderByDescending(a => a.TicketNumber)
            .Select(a => a.TicketNumber)
            .FirstOrDefaultAsync();

        var nextNumber = 1;
        if (last is not null && int.TryParse(last.Replace(prefix, ""), out var n))
            nextNumber = n + 1;

        return $"{prefix}{nextNumber:D5}";
    }
}
