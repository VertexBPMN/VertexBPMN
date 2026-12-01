using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VertexBPMN.Infrastructure.Persistence.Migrations.Bpmn;

/// <inheritdoc />
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0048", Justification = "EF migration filename includes its timestamp.")]
public partial class ProcessModelDrafts : SharedBpmnMigration
{
	private static readonly string[] FlagColumns = ["Name", "Enabled"];
	private static readonly string[] AuditRevisionColumns = ["DraftId", "Revision"];
	private static readonly string[] DraftStateColumns = ["TenantId", "State"];
	/// <inheritdoc />
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		CreateDraftTables(migrationBuilder);
		migrationBuilder.InsertData(
			table: "FeatureFlags",
			columns: FlagColumns,
			columnTypes: ActiveProvider switch
			{
				"Npgsql.EntityFrameworkCore.PostgreSQL" => ["text", "boolean"],
				"Microsoft.EntityFrameworkCore.SqlServer" => ["nvarchar(128)", "bit"],
				_ => ["TEXT", "INTEGER"]
			},
			values: new object[] { "ai-modeling", false });

		migrationBuilder.CreateIndex(
			name: "IX_ModelingAuditRecords_DraftId_Revision",
			table: "ModelingAuditRecords",
			columns: AuditRevisionColumns,
			unique: true);

		migrationBuilder.CreateIndex(
			name: "IX_ModelingAuditRecords_TimestampUtcTicks",
			table: "ModelingAuditRecords",
			column: "TimestampUtcTicks");

		migrationBuilder.CreateIndex(
			name: "IX_ProcessModelDrafts_TenantId_State",
			table: "ProcessModelDrafts",
			columns: DraftStateColumns);
	}

	private void CreateDraftTables(MigrationBuilder migrationBuilder)
	{
		var postgres = ActiveProvider == "Npgsql.EntityFrameworkCore.PostgreSQL";
		var tenantCollation = ActiveProvider == "Microsoft.EntityFrameworkCore.SqlServer" ? "Latin1_General_100_BIN2" : null;
		var identifier = postgres ? "uuid" : "TEXT";
		var bigInteger = postgres ? "bigint" : "INTEGER";
		migrationBuilder.CreateTable(
			name: "ModelingAuditRecords",
			columns: table => new
			{
				Id = table.Column<Guid>(type: identifier, nullable: false),
				DraftId = table.Column<Guid>(type: identifier, nullable: false),
				Revision = table.Column<int>(type: "INTEGER", nullable: false),
				TimestampUtcTicks = table.Column<long>(type: bigInteger, nullable: false),
				UserId = table.Column<string>(type: postgres ? "character varying(512)" : "TEXT", maxLength: 512, nullable: false),
				TenantId = table.Column<string>(type: postgres ? "character varying(64)" : "TEXT", maxLength: 64, nullable: false),
				Action = table.Column<string>(type: postgres ? "character varying(64)" : "TEXT", maxLength: 64, nullable: false),
				DetailsJson = table.Column<string>(type: "TEXT", nullable: false)
			},
			constraints: table =>
			{
				table.PrimaryKey("PK_ModelingAuditRecords", x => x.Id);
			});

		migrationBuilder.CreateTable(
			name: "ModelingGenerationQuotas",
			columns: table => new
			{
				TenantId = table.Column<string>(type: postgres ? "character varying(64)" : "TEXT", maxLength: 64, nullable: false, collation: tenantCollation),
				Revision = table.Column<long>(type: bigInteger, nullable: false),
				RequestTicksJson = table.Column<string>(type: "TEXT", nullable: false)
			},
			constraints: table =>
			{
				table.PrimaryKey("PK_ModelingGenerationQuotas", x => x.TenantId);
			});

		migrationBuilder.CreateTable(
			name: "ProcessModelDrafts",
			columns: table => new
			{
				Id = table.Column<Guid>(type: identifier, nullable: false),
				TenantId = table.Column<string>(type: postgres ? "character varying(64)" : "TEXT", maxLength: 64, nullable: false, collation: tenantCollation),
				CreatedBy = table.Column<string>(type: postgres ? "character varying(512)" : "TEXT", maxLength: 512, nullable: false),
				ApprovedBy = table.Column<string>(type: postgres ? "character varying(512)" : "TEXT", maxLength: 512, nullable: true),
				Xml = table.Column<string>(type: "TEXT", nullable: true),
				State = table.Column<string>(type: postgres ? "character varying(16)" : "TEXT", maxLength: 16, nullable: false),
				Revision = table.Column<int>(type: "INTEGER", nullable: false),
				DiagnosticsJson = table.Column<string>(type: "TEXT", nullable: false),
				PromptVersion = table.Column<string>(type: postgres ? "character varying(64)" : "TEXT", maxLength: 64, nullable: false),
				ModelVersion = table.Column<string>(type: postgres ? "character varying(256)" : "TEXT", maxLength: 256, nullable: false),
				PromptHash = table.Column<string>(type: postgres ? "character varying(64)" : "TEXT", maxLength: 64, nullable: false),
				PromptLength = table.Column<int>(type: "INTEGER", nullable: false),
				RepairAttempts = table.Column<int>(type: "INTEGER", nullable: false),
				DeployedDefinitionId = table.Column<Guid>(type: identifier, nullable: true)
			},
			constraints: table =>
			{
				table.PrimaryKey("PK_ProcessModelDrafts", x => x.Id);
			});
	}

	/// <inheritdoc />
	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropTable(
			name: "ModelingAuditRecords");

		migrationBuilder.DropTable(
			name: "ModelingGenerationQuotas");

		migrationBuilder.DropTable(
			name: "ProcessModelDrafts");

		migrationBuilder.DeleteData(
			table: "FeatureFlags",
			keyColumn: "Name",
			keyColumnType: ActiveProvider == "Microsoft.EntityFrameworkCore.SqlServer" ? "nvarchar(128)" : "TEXT",
			keyValue: "ai-modeling");
	}
}
