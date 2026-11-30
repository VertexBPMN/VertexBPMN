using System.Globalization;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace VertexBPMN.Infrastructure.Persistence.Migrations.Bpmn;

/// <summary>
/// Translates the historical SQLite column declarations and snapshots for SQL Server.
/// Uses the migration's own CLR types, lengths and constraints so upgrades are independent
/// of subsequent changes to the application's EF model.
/// </summary>
public abstract class SharedBpmnMigration : Migration
{
    public override IReadOnlyList<MigrationOperation> UpOperations => MapColumnTypes(base.UpOperations);
    public override IReadOnlyList<MigrationOperation> DownOperations => MapColumnTypes(base.DownOperations);

    private IReadOnlyList<MigrationOperation> MapColumnTypes(IReadOnlyList<MigrationOperation> operations)
    {
        if (ActiveProvider != "Microsoft.EntityFrameworkCore.SqlServer")
        {
            return operations;
        }

        var indexed = new HashSet<(string Table, string Column)>();
        foreach (var index in operations.OfType<CreateIndexOperation>())
        {
            foreach (var column in index.Columns)
            {
                indexed.Add((index.Table, column));
            }
        }

        foreach (var table in operations.OfType<CreateTableOperation>())
        {
            var keyColumns = (table.PrimaryKey?.Columns ?? [])
                .Concat(table.UniqueConstraints.SelectMany(key => key.Columns))
                .Concat(table.ForeignKeys.SelectMany(key => key.Columns));
            foreach (var column in keyColumns)
            {
                indexed.Add((table.Name, column));
            }
            foreach (var column in table.Columns)
            {
                SetStoreType(column, indexed.Contains((table.Name, column.Name)));
            }
        }

        foreach (var column in operations.OfType<ColumnOperation>())
        {
            SetStoreType(column, indexed.Contains((column.Table, column.Name)));
        }
        return operations;
    }

    private static void SetStoreType(ColumnOperation column, bool indexed)
    {
        column.ColumnType = Type.GetTypeCode(column.ClrType) switch
        {
            TypeCode.String when column.MaxLength is > 0 and <= 4000 => string.Create(CultureInfo.InvariantCulture, $"nvarchar({column.MaxLength})"),
            TypeCode.String => indexed ? "nvarchar(450)" : "nvarchar(max)",
            TypeCode.Boolean => "bit",
            TypeCode.Int32 => "int",
            TypeCode.Int64 => "bigint",
            TypeCode.DateTime => "datetime2",
            _ when column.ClrType == typeof(Guid) => "uniqueidentifier",
            _ => throw new InvalidOperationException($"Unsupported historical column type {column.ClrType} for {column.Table}.{column.Name}.")
        };
    }
}
