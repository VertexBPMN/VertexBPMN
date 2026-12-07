using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VertexBPMN.Infrastructure.Persistence.Migrations.Bpmn;

/// <inheritdoc />
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0048", Justification = "EF migration filenames include their timestamps.")]
public partial class AddTimerStartSubscriptions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "TimerStartSubscriptions",
            columns: table => new
            {
                DefinitionId = table.Column<Guid>(nullable: false),
                StartEventId = table.Column<string>(maxLength: 256, nullable: false),
                DueUtcTicks = table.Column<long>(nullable: false),
                Cron = table.Column<string>(nullable: true),
                CronTimeZone = table.Column<string>(nullable: true),
                IntervalTicks = table.Column<long>(nullable: true),
                Remaining = table.Column<int>(nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TimerStartSubscriptions", x => new { x.DefinitionId, x.StartEventId });
                table.ForeignKey(
                    name: "FK_TimerStartSubscriptions_ProcessDefinitions_DefinitionId",
                    column: x => x.DefinitionId,
                    principalTable: "ProcessDefinitions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_TimerStartSubscriptions_DueUtcTicks",
            table: "TimerStartSubscriptions",
            column: "DueUtcTicks");
        migrationBuilder.Sql("""
            INSERT INTO "TimerStartSubscriptions" ("DefinitionId", "StartEventId", "DueUtcTicks")
            SELECT d."Id", '', 0 FROM "ProcessDefinitions" d
            WHERE d."BpmnXml" LIKE '%timerEventDefinition%'
              AND NOT EXISTS (SELECT 1 FROM "ProcessDefinitions" newer
                  WHERE newer."TenantScope" = d."TenantScope" AND newer."Key" = d."Key" AND newer."Version" > d."Version")
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "TimerStartSubscriptions");
    }
}
