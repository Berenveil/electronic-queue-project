namespace App.Data.Entities;

public class ScheduleInterval
{
    public int ScheduleId { get; set; }
    public TimeOnly Start { get; set; }
    public TimeOnly End { get; set; }
}
