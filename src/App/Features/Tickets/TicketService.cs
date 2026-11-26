using App.Data;
using App.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace App.Features.Tickets;

public class TicketService(AppDbContext db)
{
    public async Task<TicketResponse> CreateTicketAsync(CreateTicketRequest request)
    {
        var employee = await db.Employees
            .Include(e => e.Profession)
            .FirstOrDefaultAsync(e => e.Id == request.EmployeeId)
            ?? throw new TicketException("Врач не найден", 404);

        var service = await db.Services
            .FirstOrDefaultAsync(s => s.Id == request.ServiceId)
            ?? throw new TicketException("Услуга не найдена", 404);

        var canDoService = await db.EmployeeServices
            .AnyAsync(es => es.EmployeeId == request.EmployeeId && es.ServiceId == request.ServiceId);

        if (!canDoService)
            throw new TicketException("Этот врач не оказывает выбранную услугу");

        var workDate = DateOnly.FromDateTime(request.ScheduledAt);
        var schedule = await db.Schedules
            .FirstOrDefaultAsync(s => s.EmployeeId == request.EmployeeId && s.WorkDate == workDate);

        if (schedule is null)
            throw new TicketException("Врач не работает в выбранный день");

        var shiftStart = workDate.ToDateTime(schedule.ShiftStart);
        var shiftEnd = workDate.ToDateTime(schedule.ShiftEnd);
        var appointmentEnd = request.ScheduledAt.AddMinutes(service.DurationMin);

        if (request.ScheduledAt < shiftStart || appointmentEnd > shiftEnd)
            throw new TicketException("Выбранное время вне рабочего графика врача");

        var hasConflict = await db.Appointments.AnyAsync(a =>
            a.EmployeeId == request.EmployeeId &&
            a.Status != "cancelled" &&
            a.Status != "no_show" &&
            a.ScheduledAt < appointmentEnd &&
            request.ScheduledAt < a.ScheduledAt.AddMinutes(
                db.Services.Where(s => s.Id == a.ServiceId).Select(s => s.DurationMin).FirstOrDefault()));

        // упрощённо: точное совпадение слота
        var exactConflict = await db.Appointments.AnyAsync(a =>
            a.EmployeeId == request.EmployeeId &&
            a.ScheduledAt == request.ScheduledAt &&
            a.Status != "cancelled" &&
            a.Status != "no_show");

        if (exactConflict)
            throw new TicketException("Выбранное время уже занято. Выберите другое время");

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
        var service = await db.Services.FirstOrDefaultAsync(s => s.Id == serviceId)
            ?? throw new TicketException("Услуга не найдена", 404);

        var canDo = await db.EmployeeServices
            .AnyAsync(es => es.EmployeeId == employeeId && es.ServiceId == serviceId);
        if (!canDo)
            throw new TicketException("Этот врач не оказывает выбранную услугу");

        var schedule = await db.Schedules
            .FirstOrDefaultAsync(s => s.EmployeeId == employeeId && s.WorkDate == date);

        if (schedule is null)
            return [];

        var shiftStart = date.ToDateTime(schedule.ShiftStart);
        var shiftEnd = date.ToDateTime(schedule.ShiftEnd);
        var duration = service.DurationMin;

        var busy = await db.Appointments
            .Where(a => a.EmployeeId == employeeId
                        && a.Status != "cancelled"
                        && a.Status != "no_show"
                        && DateOnly.FromDateTime(a.ScheduledAt) == date)
            .Select(a => new { a.ScheduledAt, a.ServiceId })
            .ToListAsync();

        var serviceDurations = await db.Services
            .ToDictionaryAsync(s => s.Id, s => s.DurationMin);

        var slots = new List<TimeSlotDto>();
        for (var t = shiftStart; t.AddMinutes(duration) <= shiftEnd; t = t.AddMinutes(duration))
        {
            var end = t.AddMinutes(duration);
            var conflict = busy.Any(b =>
            {
                var bEnd = b.ScheduledAt.AddMinutes(serviceDurations.GetValueOrDefault(b.ServiceId, duration));
                return b.ScheduledAt < end && t < bEnd;
            });
            if (!conflict)
                slots.Add(new TimeSlotDto(t, end));
        }

        return slots;
    }

    public async Task<TicketResponse> CancelAsync(string ticketNumber)
    {
        var appointment = await db.Appointments
            .FirstOrDefaultAsync(a => a.TicketNumber == ticketNumber)
            ?? throw new TicketException("Талон не найден", 404);

        if (appointment.Status is "cancelled" or "completed" or "no_show")
            throw new TicketException("Эту запись уже нельзя отменить");

        if (appointment.Status is "called" or "in_progress")
            throw new TicketException("Приём уже начат, отмена невозможна");

        appointment.Status = "cancelled";
        await db.SaveChangesAsync();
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

    public async Task<CallNextResponse> CallNextAsync(int employeeId)
    {
        var alreadyCalled = await db.Appointments
            .AnyAsync(a => a.EmployeeId == employeeId && a.Status == "called");
        if (alreadyCalled)
            throw new TicketException("Сначала завершите или отметьте текущего вызванного пациента");

        var next = await db.Appointments
            .Include(a => a.Client)
            .Where(a => a.EmployeeId == employeeId && a.Status == "waiting")
            .OrderBy(a => a.ScheduledAt)
            .FirstOrDefaultAsync()
            ?? throw new TicketException("Нет ожидающих пациентов", 404);

        next.Status = "called";
        await db.SaveChangesAsync();

        return new CallNextResponse(
            next.TicketNumber,
            $"{next.Client.LastName} {next.Client.FirstName}".Trim(),
            next.ScheduledAt,
            next.Status);
    }

    public async Task<TicketResponse> MarkNoShowAsync(string ticketNumber)
    {
        var appointment = await db.Appointments
            .FirstOrDefaultAsync(a => a.TicketNumber == ticketNumber)
            ?? throw new TicketException("Талон не найден", 404);

        if (appointment.Status is not ("waiting" or "called"))
            throw new TicketException("Неявку можно поставить только для ожидающего или вызванного");

        appointment.Status = "no_show";
        await db.SaveChangesAsync();
        return await GetByTicketNumberAsync(ticketNumber);
    }

    public async Task<TicketResponse> StartAsync(string ticketNumber)
    {
        var appointment = await db.Appointments
            .FirstOrDefaultAsync(a => a.TicketNumber == ticketNumber)
            ?? throw new TicketException("Талон не найден", 404);

        if (appointment.Status != "called")
            throw new TicketException("Начать можно только вызванного пациента");

        appointment.Status = "in_progress";
        await db.SaveChangesAsync();
        return await GetByTicketNumberAsync(ticketNumber);
    }

    public async Task<TicketResponse> CompleteAsync(string ticketNumber)
    {
        var appointment = await db.Appointments
            .FirstOrDefaultAsync(a => a.TicketNumber == ticketNumber)
            ?? throw new TicketException("Талон не найден", 404);

        if (appointment.Status is not ("called" or "in_progress"))
            throw new TicketException("Завершить можно только текущий приём");

        appointment.Status = "completed";
        await db.SaveChangesAsync();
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
        a.Room?.Number);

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