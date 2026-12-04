using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace App.Migrations
{
    /// <inheritdoc />
    public partial class QueueAndDayIntervals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Appointments_EmployeeId_ScheduledAt",
                table: "Appointments");

            migrationBuilder.AddColumn<string>(
                name: "ReceptionStatus",
                table: "Schedules",
                type: "TEXT",
                maxLength: 20,
                nullable: false,
                defaultValue: "waiting");

            migrationBuilder.AddColumn<int>(
                name: "Revision",
                table: "Schedules",
                type: "INTEGER",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<DateTime>(
                name: "CalledAtUtc",
                table: "Appointments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CompletedAtUtc",
                table: "Appointments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ScheduleIntervals",
                columns: table => new
                {
                    ScheduleId = table.Column<int>(type: "INTEGER", nullable: false),
                    Start = table.Column<TimeOnly>(type: "TEXT", nullable: false),
                    End = table.Column<TimeOnly>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScheduleIntervals", x => new { x.ScheduleId, x.Start });
                    table.ForeignKey(
                        name: "FK_ScheduleIntervals_Schedules_ScheduleId",
                        column: x => x.ScheduleId,
                        principalTable: "Schedules",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.Sql("""
                INSERT INTO ScheduleIntervals (ScheduleId, Start, End)
                SELECT Id, ShiftStart, ShiftEnd FROM Schedules;
                UPDATE Schedules SET ReceptionStatus = 'in_progress'
                WHERE EXISTS (
                    SELECT 1 FROM Appointments a
                    WHERE a.EmployeeId = Schedules.EmployeeId
                      AND date(a.ScheduledAt) = Schedules.WorkDate AND a.Status = 'in_progress'
                );
                ALTER TABLE Schedules DROP COLUMN ShiftStart;
                ALTER TABLE Schedules DROP COLUMN ShiftEnd;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Appointments_EmployeeId_CompletedAtUtc",
                table: "Appointments",
                columns: new[] { "EmployeeId", "CompletedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Appointments_EmployeeId_ScheduledAt",
                table: "Appointments",
                columns: new[] { "EmployeeId", "ScheduledAt" },
                unique: true,
                filter: "Status NOT IN ('cancelled', 'no_show')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE Schedules ADD COLUMN ShiftStart TEXT NOT NULL DEFAULT '00:00:00';
                ALTER TABLE Schedules ADD COLUMN ShiftEnd TEXT NOT NULL DEFAULT '00:00:00';
                UPDATE Schedules SET
                    ShiftStart = COALESCE((SELECT MIN(Start) FROM ScheduleIntervals WHERE ScheduleId = Schedules.Id), '00:00:00'),
                    ShiftEnd = COALESCE((SELECT MAX(End) FROM ScheduleIntervals WHERE ScheduleId = Schedules.Id), '00:00:00');
                """);

            migrationBuilder.DropTable(
                name: "ScheduleIntervals");

            migrationBuilder.DropIndex(
                name: "IX_Appointments_EmployeeId_CompletedAtUtc",
                table: "Appointments");

            migrationBuilder.DropIndex(
                name: "IX_Appointments_EmployeeId_ScheduledAt",
                table: "Appointments");

            migrationBuilder.Sql("""
                ALTER TABLE Schedules DROP COLUMN ReceptionStatus;
                ALTER TABLE Schedules DROP COLUMN Revision;
                ALTER TABLE Appointments DROP COLUMN CalledAtUtc;
                ALTER TABLE Appointments DROP COLUMN CompletedAtUtc;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Appointments_EmployeeId_ScheduledAt",
                table: "Appointments",
                columns: new[] { "EmployeeId", "ScheduledAt" },
                unique: true);
        }
    }
}
