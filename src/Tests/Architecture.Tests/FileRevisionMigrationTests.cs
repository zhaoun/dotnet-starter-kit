using System.Reflection;
using FSH.Starter.Migrations.PostgreSQL.Files;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Shouldly;
using Xunit;

namespace Architecture.Tests;

public sealed class FileRevisionMigrationTests
{
    [Fact]
    public void AddFileRevisions_Should_CreateVersionTable_And_BackfillExistingAssets()
    {
        var migration = new AddFileRevisions();
        var builder = new MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL");
        typeof(Migration).GetMethod("Up", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(migration, [builder]);

        builder.Operations.Any(operation =>
            operation is CreateTableOperation table && table.Name == "FileRevisions").ShouldBeTrue();
        builder.Operations.Any(operation =>
            operation is SqlOperation sql && sql.Sql.Contains("INSERT INTO \"files\".\"FileRevisions\"", StringComparison.Ordinal)).ShouldBeTrue();
        builder.Operations.Any(operation =>
            operation is AddColumnOperation column
            && column.Table == "FileAssets"
            && column.Name == "CurrentRevisionId").ShouldBeTrue();

        typeof(AddFileRevisions).Assembly.GetTypes()
            .Select(type => type.GetCustomAttribute<MigrationAttribute>()?.Id)
            .Where(id => id is not null)
            .Select(id => id!)
            .ShouldContain("20261127140125_AddFileRevisions");
    }
}
