using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using YAF.Persistence.EfCore.PostgreSql.Tenancy;

namespace Persistence.EfCore.PostgreSql.Tests.Tenancy;

// No database: the tests read the SQL of the operations the extensions add to a migration (05 §4 item 2; plan 0018, research §5).
public sealed class RowLevelSecurityMigrationTests
{
    private const string Expression =
        "(tenant_id = ANY ((SELECT string_to_array(current_setting('yaf.tenant_ids', true), ',')::uuid[])::uuid[])"
        + " OR (SELECT current_setting('yaf.bypass_rls', true)) = 'on')";

    [Fact]
    public void Enable_EmitsEnableForceAndThePolicy()
    {
        var migrationBuilder = new MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL");

        migrationBuilder.EnableYafRowLevelSecurity("courses");

        Sql(migrationBuilder).Should().Equal(
            "ALTER TABLE \"courses\" ENABLE ROW LEVEL SECURITY;",
            "ALTER TABLE \"courses\" FORCE ROW LEVEL SECURITY;",
            "CREATE POLICY yaf_tenant ON \"courses\" USING " + Expression + " WITH CHECK " + Expression + ";");
    }

    [Fact]
    public void Enable_QuotesTableAndSchema()
    {
        var migrationBuilder = new MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL");

        migrationBuilder.EnableYafRowLevelSecurity("odd\"; DROP TABLE x; --", schema: "Sales");

        Sql(migrationBuilder).Should().AllSatisfy(sql => sql.Should().Contain("\"Sales\".\"odd\"\"; DROP TABLE x; --\""));
    }

    [Fact]
    public void Disable_DropsThePolicyAndSwitchesOff()
    {
        var migrationBuilder = new MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL");

        migrationBuilder.DisableYafRowLevelSecurity("courses", schema: "catalog");

        Sql(migrationBuilder).Should().Equal(
            "DROP POLICY yaf_tenant ON \"catalog\".\"courses\";",
            "ALTER TABLE \"catalog\".\"courses\" NO FORCE ROW LEVEL SECURITY;",
            "ALTER TABLE \"catalog\".\"courses\" DISABLE ROW LEVEL SECURITY;");
    }

    [Fact]
    public void Policy_UsesScalarSubSelectsAndTheCast()
    {
        var migrationBuilder = new MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL");

        migrationBuilder.EnableYafRowLevelSecurity("courses");

        Sql(migrationBuilder)[2].Should()
            .Contain("= ANY ((SELECT string_to_array(current_setting('yaf.tenant_ids', true), ',')::uuid[])::uuid[])")
            .And.Contain("(SELECT current_setting('yaf.bypass_rls', true)) = 'on'");
    }

    [Fact]
    public void Enable_WithoutTable_Throws()
    {
        var migrationBuilder = new MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL");

        var act = () => migrationBuilder.EnableYafRowLevelSecurity(" ");

        act.Should().Throw<ArgumentException>();
    }

    private static List<string> Sql(MigrationBuilder migrationBuilder)
        => [.. migrationBuilder.Operations.Cast<SqlOperation>().Select(operation => operation.Sql)];
}
