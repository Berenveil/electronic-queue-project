namespace App.Data.Entities;

public class Schedule
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public DateOnly WorkDate { get; set; }
    public string ReceptionStatus { get; set; } = ReceptionState.Waiting;
    public string? LastChange { get; set; }
    public int Revision { get; set; } = 1;
    public ICollection<ScheduleInterval> Intervals { get; set; } = [];

    public Employee Employee { get; set; } = null!;
}

public static class ReceptionState
{
    public const string Waiting = "waiting";
    public const string InProgress = "in_progress";
    public const string Paused = "paused";
    public const string Finished = "finished";
}
