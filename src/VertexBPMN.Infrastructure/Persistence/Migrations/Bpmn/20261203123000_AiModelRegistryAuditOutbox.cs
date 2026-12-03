using Microsoft.EntityFrameworkCore.Migrations;

namespace VertexBPMN.Infrastructure.Persistence.Migrations.Bpmn;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0048", Justification = "EF migration filenames include their timestamps.")]
public partial class AiModelRegistryAuditOutbox : SharedBpmnMigration
{
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		var postgres = ActiveProvider == "Npgsql.EntityFrameworkCore.PostgreSQL";
		var tenantCollation = ActiveProvider == "Microsoft.EntityFrameworkCore.SqlServer" ? "Latin1_General_100_BIN2" : null;
		migrationBuilder.CreateTable(
			name: "AiModelAuditRecords",
			columns: table => new
			{
				Id = table.Column<Guid>(type: postgres ? "uuid" : "TEXT", nullable: false),
				TenantId = table.Column<string>(type: postgres ? "character varying(64)" : "TEXT", maxLength: 64, nullable: false, collation: tenantCollation),
				UserId = table.Column<string>(type: postgres ? "character varying(512)" : "TEXT", maxLength: 512, nullable: false),
				Action = table.Column<string>(type: postgres ? "character varying(64)" : "TEXT", maxLength: 64, nullable: false),
				ResourceId = table.Column<string>(type: postgres ? "character varying(64)" : "TEXT", maxLength: 64, nullable: false),
				TimestampUtcTicks = table.Column<long>(type: postgres ? "bigint" : "INTEGER", nullable: false)
			},
			constraints: table => table.PrimaryKey("PK_AiModelAuditRecords", row => row.Id));
		migrationBuilder.CreateIndex(name: "IX_AiModelAuditRecords_TimestampUtcTicks", table: "AiModelAuditRecords", column: "TimestampUtcTicks");
	}

	protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable(name: "AiModelAuditRecords");
}
