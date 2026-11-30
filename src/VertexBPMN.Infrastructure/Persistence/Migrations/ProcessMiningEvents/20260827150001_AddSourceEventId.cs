using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using VertexBPMN.Infrastructure.Persistence.Services;

#nullable disable

namespace VertexBPMN.Infrastructure.Persistence.Migrations.ProcessMiningEvents;

[DbContext(typeof(ProcessMiningEventDbContext))]
[Migration("20260827150001_AddSourceEventId")]
[SuppressMessage("Meziantou.Analyzer", "MA0048", Justification = "EF migration snapshot / generated code.")]
public class AddSourceEventId : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "SourceEventId",
            table: "Events",
            type: ActiveProvider == "Microsoft.EntityFrameworkCore.SqlServer" ? "uniqueidentifier" : "TEXT",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_Events_SourceEventId",
            table: "Events",
            column: "SourceEventId",
            unique: true,
            filter: ActiveProvider == "Microsoft.EntityFrameworkCore.SqlServer" ? "[SourceEventId] IS NOT NULL" : null);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Events_SourceEventId",
            table: "Events");

        migrationBuilder.DropColumn(
            name: "SourceEventId",
            table: "Events");
    }
}
