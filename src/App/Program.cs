using App.Data;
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
app.UseStaticFiles();

app.MapGet("/api/health", () => new { status = "ok" });

app.MapGet("/api/doctors", async (AppDbContext db) =>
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

app.MapGet("/api/doctors/{employeeId:int}/slots", async (
    int employeeId, int serviceId, DateOnly date, TicketService service) =>
{
    try
    {
        var slots = await service.GetAvailableSlotsAsync(employeeId, serviceId, date);
        return Results.Ok(slots);
    }
    catch (TicketException ex)
    {
        return Results.Json(new { error = ex.Message }, statusCode: ex.StatusCode);
    }
});

app.MapPost("/api/tickets", async (CreateTicketRequest request, TicketService service) =>
{
    try
    {
        var result = await service.CreateTicketAsync(request);
        return Results.Created($"/api/tickets/{result.TicketNumber}", result);
    }
    catch (TicketException ex)
    {
        return Results.Json(new { error = ex.Message }, statusCode: ex.StatusCode);
    }
});

app.MapGet("/api/tickets/{ticketNumber}", async (string ticketNumber, TicketService service) =>
{
    try
    {
        return Results.Ok(await service.GetByTicketNumberAsync(ticketNumber));
    }
    catch (TicketException ex)
    {
        return Results.Json(new { error = ex.Message }, statusCode: ex.StatusCode);
    }
});

app.MapPost("/api/tickets/{ticketNumber}/cancel", async (string ticketNumber, TicketService service) =>
{
    try
    {
        return Results.Ok(await service.CancelAsync(ticketNumber));
    }
    catch (TicketException ex)
    {
        return Results.Json(new { error = ex.Message }, statusCode: ex.StatusCode);
    }
});

app.MapPost("/api/tickets/{ticketNumber}/no-show", async (string ticketNumber, TicketService service) =>
{
    try
    {
        return Results.Ok(await service.MarkNoShowAsync(ticketNumber));
    }
    catch (TicketException ex)
    {
        return Results.Json(new { error = ex.Message }, statusCode: ex.StatusCode);
    }
});

app.MapPost("/api/tickets/{ticketNumber}/start", async (string ticketNumber, TicketService service) =>
{
    try
    {
        return Results.Ok(await service.StartAsync(ticketNumber));
    }
    catch (TicketException ex)
    {
        return Results.Json(new { error = ex.Message }, statusCode: ex.StatusCode);
    }
});

app.MapPost("/api/tickets/{ticketNumber}/complete", async (string ticketNumber, TicketService service) =>
{
    try
    {
        return Results.Ok(await service.CompleteAsync(ticketNumber));
    }
    catch (TicketException ex)
    {
        return Results.Json(new { error = ex.Message }, statusCode: ex.StatusCode);
    }
});

app.MapGet("/api/doctors/{employeeId:int}/schedule", async (
    int employeeId, DateOnly? date, TicketService service) =>
{
    try
    {
        var day = date ?? new DateOnly(2026, 1, 5);
        return Results.Ok(await service.GetDoctorDayScheduleAsync(employeeId, day));
    }
    catch (TicketException ex)
    {
        return Results.Json(new { error = ex.Message }, statusCode: ex.StatusCode);
    }
});

app.MapPost("/api/doctors/{employeeId:int}/call-next", async (int employeeId, TicketService service) =>
{
    try
    {
        return Results.Ok(await service.CallNextAsync(employeeId));
    }
    catch (TicketException ex)
    {
        return Results.Json(new { error = ex.Message }, statusCode: ex.StatusCode);
    }
});

app.Run();