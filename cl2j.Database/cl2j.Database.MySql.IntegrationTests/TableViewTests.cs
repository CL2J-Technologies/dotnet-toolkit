using cl2j.Database.IntegrationTests;
using Xunit;

namespace cl2j.Database.MySql.IntegrationTests
{
    /// <summary>MySQL's run of the shared <see cref="TableViewTestsBase"/>, where another schema is another database.</summary>
    public abstract class MySqlTableViewTestsBase(MySqlFixture fixture, IDatabaseFixture configuration) : TableViewTestsBase(configuration)
    {
        protected override int MaxTableName => 64;

        protected override int MaxConstraintName => 64;

        protected override bool TransactionalDdl => false;

        //MySQL looks for an unqualified referenced table in the database of the table that refers to it.
        protected override bool UnqualifiedReferenceStaysInSchema => true;

        protected override Task CreateOtherSchema() => fixture.EnsureDatabase(OtherSchema);
    }

    /// <summary>Bulk insert by multi-row INSERT statements.</summary>
    [Collection(MySqlTestGroup.Name)]
    public class TableViewTests(MySqlFixture fixture) : MySqlTableViewTestsBase(fixture, fixture)
    {
    }

    /// <summary>Without the generated readers.</summary>
    [Collection(MySqlTestGroup.Name)]
    public class TableViewRuntimeReaderTests(MySqlFixture fixture) : MySqlTableViewTestsBase(fixture, fixture)
    {
        protected override bool DisableGeneratedReaders => true;
    }

    /// <summary>Bulk insert by MySqlBulkCopy.</summary>
    [Collection(MySqlTestGroup.Name)]
    public class TableViewBulkCopyTests(MySqlFixture fixture) : MySqlTableViewTestsBase(fixture, fixture.BulkCopy)
    {
    }
}
