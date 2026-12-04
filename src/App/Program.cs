using App.Data;
using App.Features.Queue;
using App.Features.Schedules;
using App.Features.Tickets;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;

var builder = WebApplication.CreateBuilder(args);

var connectionString = new SqliteConnectionStringBuilder(
    builder.Configuration.GetConnectionString("DefaultConnection"));

if (!Path.IsPathRooted(connectionString.DataSource))
{
    connectionString.DataSource = Path.Combine(
        builder.Environment.ContentRootPath,
        connectionString.DataSource);
}

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlite(connectionString.ToString()));

builder.Services.AddSingleton(TimeZoneInfo.FindSystemTimeZoneById(builder.Configuration["ClinicTimeZone"]!));
builder.Services.AddScoped<AvailabilityService>();
builder.Services.AddScoped<QueueService>();
builder.Services.AddScoped<TicketService>();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.Migrate();

    if (!db.Professions.Any())
    {
        var sql = File.ReadAllText(
            Path.Combine(app.Environment.ContentRootPath, "Data", "Seed_all.sql"));
        using var transaction = db.Database.BeginTransaction();
        db.Database.ExecuteSqlRaw(sql);
        transaction.Commit();
    }
}

app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = file =>
    {
        if (Path.GetExtension(file.File.Name) is ".html" or ".js")
            file.Context.Response.Headers.CacheControl = "no-cache";
    }
});

var api = app.MapGroup("/api");
api.AddEndpointFilter(async (context, next) =>
{
    try
    {
        return await next(context);
    }
    catch (TicketException ex)
    {
        return Results.Json(new { error = ex.Message }, statusCode: ex.StatusCode);
    }
});

api.MapGet("/health", () => new { status = "ok" });

api.MapGet("/doctors", async (AppDbContext db) =>
{
    var doctors = await db.Employees
        .AsNoTracking()
        .OrderBy(e => e.LastName)
        .ThenBy(e => e.FirstName)
        .Select(e => new
        {
            id = e.Id,
            lastName = e.LastName,
            firstName = e.FirstName,
            middleName = e.MiddleName,
            profession = e.Profession.Name,
            services = e.EmployeeServices.Select(es => new
            {
                id = es.Service.Id,
                name = es.Service.Name,
                price = es.Service.Price,
                durationMin = es.Service.DurationMin
            }).ToList()
        })
        .ToListAsync();

    return Results.Ok(doctors);
});

api.MapGet("/doctors/{employeeId:int}/slots", (int employeeId, int serviceId, DateOnly date, TicketService service) =>
    service.GetAvailableSlotsAsync(employeeId, serviceId, date));

api.MapPost("/tickets", async (CreateTicketRequest request, TicketService service) =>
{
    var ticket = await service.CreateTicketAsync(request);
    return Results.Created($"/api/tickets/{ticket.TicketNumber}", ticket);
});

api.MapGet("/tickets/{ticketNumber}", (string ticketNumber, TicketService service) =>
    service.GetByTicketNumberAsync(ticketNumber));

api.MapPost("/tickets/{ticketNumber}/cancel", (string ticketNumber, TicketService service) =>
    service.CancelAsync(ticketNumber));

api.MapPost("/tickets/{ticketNumber}/no-show", (string ticketNumber, TicketService service) =>
    service.MarkNoShowAsync(ticketNumber));

api.MapPost("/tickets/{ticketNumber}/start", (string ticketNumber, TicketService service) =>
    service.StartAsync(ticketNumber));

api.MapPost("/tickets/{ticketNumber}/complete", (string ticketNumber, TicketService service) =>
    service.CompleteAsync(ticketNumber));

api.MapGet("/doctors/{employeeId:int}/schedule", (int employeeId, DateOnly? date, TicketService service) =>
    service.GetDoctorDayScheduleAsync(employeeId, date ?? new DateOnly(2026, 1, 5)));

api.MapPost("/doctors/{employeeId:int}/call-next", (int employeeId, DateOnly? date, TicketService service) =>
    service.CallNextAsync(employeeId, date));

api.MapGet("/doctors/{employeeId:int}/availability", (int employeeId, DateOnly date, AvailabilityService service) =>
    service.GetDayAsync(employeeId, date));

api.MapPost("/doctors/{employeeId:int}/availability", async (
    int employeeId, DateOnly date, EditIntervalRequest request, AvailabilityService service) =>
{
    await service.EditAsync(employeeId, date, request);
    return Results.NoContent();
});

api.MapGet("/doctors/{employeeId:int}/queue", (int employeeId, DateOnly date, QueueService service) =>
    service.GetSummaryAsync(employeeId, date));

api.MapPut("/doctors/{employeeId:int}/reception", async (
    int employeeId, DateOnly date, ReceptionStatusRequest request, QueueService service) =>
{
    await service.SetStatusAsync(employeeId, date, request.Status);
    return Results.NoContent();
});

api.MapGet("/rooms", (DateOnly date, QueueService service) => service.GetBoardAsync(date));

app.Run();
