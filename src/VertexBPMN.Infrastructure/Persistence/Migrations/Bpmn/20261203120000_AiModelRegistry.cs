using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VertexBPMN.Infrastructure.Persistence.Migrations.Bpmn;

/// <inheritdoc />
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0048", Justification = "EF migration filenames include their timestamps.")]
public partial class AiModelRegistry : SharedBpmnMigration
{
	private static readonly string[] ConnectionKey = ["TenantId", "Id"];
	private static readonly string[] BindingConnection = ["TenantId", "ConnectionId"];
	private static readonly string[] ConnectionName = ["TenantId", "Name"];
	private static readonly string[] FlagColumns = ["Name", "Enabled"];

	private bool IsPostgres => ActiveProvider == "Npgsql.EntityFrameworkCore.PostgreSQL";
	private string IdentifierType => IsPostgres ? "uuid" : "TEXT";
	private string TimestampType => IsPostgres ? "timestamp with time zone" : "TEXT";
	private string BooleanType => IsPostgres ? "boolean" : "INTEGER";
	private string VersionType => IsPostgres ? "bigint" : "INTEGER";
	private string TenantCollation => ActiveProvider == "Microsoft.EntityFrameworkCore.SqlServer" ? "Latin1_General_100_BIN2" : null;

	private string TextType(int maxLength) => IsPostgres
		? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"character varying({maxLength})")
		: "TEXT";

	/// <inheritdoc />
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		CreateConnections(migrationBuilder);
		CreateTenantSettings(migrationBuilder);
		CreateBindings(migrationBuilder);
		migrationBuilder.InsertData(
			table: "FeatureFlags",
			columns: FlagColumns,
			columnTypes: ActiveProvider switch
			{
				"Npgsql.EntityFrameworkCore.PostgreSQL" => ["text", "boolean"],
				"Microsoft.EntityFrameworkCore.SqlServer" => ["nvarchar(128)", "bit"],
				_ => ["TEXT", "INTEGER"]
			},
			values: new object[] { "ai-models", false });

		migrationBuilder.CreateIndex(
			name: "IX_AiFeatureBindings_TenantId_ConnectionId",
			table: "AiFeatureBindings",
			columns: BindingConnection);

		migrationBuilder.CreateIndex(
			name: "IX_AiModelConnections_TenantId_Name",
			table: "AiModelConnections",
			columns: ConnectionName,
			unique: true);
	}

	private void CreateConnections(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.CreateTable(
			name: "AiModelConnections",
			columns: table => new
			{
				Id = table.Column<Guid>(type: IdentifierType, nullable: false),
				TenantId = table.Column<string>(type: TextType(64), maxLength: 64, nullable: false, collation: TenantCollation),
				Name = table.Column<string>(type: TextType(128), maxLength: 128, nullable: false),
				Kind = table.Column<string>(type: TextType(32), maxLength: 32, nullable: false),
				Protocol = table.Column<string>(type: TextType(32), maxLength: 32, nullable: false),
				BaseUrl = table.Column<string>(type: TextType(2048), maxLength: 2048, nullable: false),
				Model = table.Column<string>(type: TextType(256), maxLength: 256, nullable: false),
				CredentialId = table.Column<string>(type: TextType(128), maxLength: 128, nullable: true),
				OwnsCredential = table.Column<bool>(type: BooleanType, nullable: false),
				CredentialChangedAt = table.Column<DateTime>(type: TimestampType, nullable: true),
				ReasoningEffort = table.Column<string>(type: TextType(32), maxLength: 32, nullable: true),
				TimeoutSeconds = table.Column<int>(type: "INTEGER", nullable: true),
				Enabled = table.Column<bool>(type: BooleanType, nullable: false),
				LastUsedAt = table.Column<DateTime>(type: TimestampType, nullable: true),
				LastTestAt = table.Column<DateTime>(type: TimestampType, nullable: true),
				LastTestStatus = table.Column<string>(type: TextType(64), maxLength: 64, nullable: true),
				LastTestLatencyMs = table.Column<int>(type: "INTEGER", nullable: true),
				CreatedAt = table.Column<DateTime>(type: TimestampType, nullable: false),
				UpdatedAt = table.Column<DateTime>(type: TimestampType, nullable: false),
				Version = table.Column<long>(type: VersionType, nullable: false)
			},
			constraints: table =>
			{
				table.PrimaryKey("PK_AiModelConnections", x => new { x.TenantId, x.Id });
			});
	}

	private void CreateTenantSettings(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.CreateTable(
			name: "AiTenantSettings",
			columns: table => new
			{
				TenantId = table.Column<string>(type: TextType(64), maxLength: 64, nullable: false, collation: TenantCollation),
				LocalOnly = table.Column<bool>(type: BooleanType, nullable: false),
				TestRequestTicksJson = table.Column<string>(type: "TEXT", nullable: false),
				Version = table.Column<long>(type: VersionType, nullable: false)
			},
			constraints: table =>
			{
				table.PrimaryKey("PK_AiTenantSettings", x => x.TenantId);
			});
	}

	private void CreateBindings(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.CreateTable(
			name: "AiFeatureBindings",
			columns: table => new
			{
				TenantId = table.Column<string>(type: TextType(64), maxLength: 64, nullable: false, collation: TenantCollation),
				FeatureKey = table.Column<string>(type: TextType(64), maxLength: 64, nullable: false),
				ConnectionId = table.Column<Guid>(type: IdentifierType, nullable: false),
				ConsentedAt = table.Column<DateTime>(type: TimestampType, nullable: true),
				ConsentedBy = table.Column<string>(type: TextType(512), maxLength: 512, nullable: true),
				ConsentedDataClasses = table.Column<string>(type: "TEXT", nullable: false),
				Version = table.Column<long>(type: VersionType, nullable: false)
			},
			constraints: table =>
			{
				table.PrimaryKey("PK_AiFeatureBindings", x => new { x.TenantId, x.FeatureKey });
				table.ForeignKey(
					name: "FK_AiFeatureBindings_AiModelConnections_TenantId_ConnectionId",
					columns: x => new { x.TenantId, x.ConnectionId },
					principalTable: "AiModelConnections",
					principalColumns: ConnectionKey,
					onDelete: ReferentialAction.Restrict);
			});
	}

	/// <inheritdoc />
	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropTable(
			name: "AiFeatureBindings");

		migrationBuilder.DropTable(
			name: "AiTenantSettings");

		migrationBuilder.DropTable(
			name: "AiModelConnections");

		migrationBuilder.DeleteData(
			table: "FeatureFlags",
			keyColumn: "Name",
			keyColumnType: ActiveProvider == "Microsoft.EntityFrameworkCore.SqlServer" ? "nvarchar(128)" : "TEXT",
			keyValue: "ai-models");
	}
}
