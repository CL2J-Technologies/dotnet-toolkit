using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using cl2j.Database.Exceptions;
using cl2j.Database.IntegrationTests;
using MySqlConnector;
using Xunit;

namespace cl2j.Database.MySql.IntegrationTests
{
    /// <summary>MySQL's run of the shared <see cref="BulkInsertStreamingTestsBase"/>, with multi-row INSERT statements.</summary>
    [Collection(MySqlTestGroup.Name)]
    public class BulkInsertStreamingTests(MySqlFixture fixture) : BulkInsertStreamingTestsBase(fixture)
    {
        private sealed class Line
        {
            public int Position { get; set; }
        }

        private sealed class OtherConnection : DbConnection
        {
            [AllowNull]
            public override string ConnectionString { get; set; } = string.Empty;

            public override string Database => string.Empty;
            public override string DataSource => string.Empty;
            public override string ServerVersion => string.Empty;
            public override ConnectionState State => ConnectionState.Open;

            public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();
            public override void Close() => throw new NotSupportedException();
            public override void Open() => throw new NotSupportedException();

            protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();
            protected override DbCommand CreateDbCommand() => throw new NotSupportedException();
        }

        //Between two statements the connection is free: the source is answered when it gives its
        //command the transaction of the connection.
        [Fact]
        public async Task A_source_can_query_the_connection_of_a_transaction_it_is_being_written_in()
        {
            var (failure, _, stored) = await BulkInsertFromASourceQueryingItsConnection(inACallersTransaction: true);

            Assert.Null(failure);
            Assert.Equal(RowsBeforeTheFailure, stored);
        }

        //Without one, the provider has begun a transaction of its own, which the source does not have.
        [Fact]
        public async Task A_source_cannot_query_the_connection_without_the_transaction_the_provider_began()
        {
            var (failure, state, _) = await BulkInsertFromASourceQueryingItsConnection(inACallersTransaction: false);

            Assert.IsType<InvalidOperationException>(failure);
            Assert.Contains("active transaction", failure.Message, StringComparison.Ordinal);
            Assert.Equal(ConnectionState.Open, state);
        }

        [Fact]
        public async Task A_bulk_insert_over_a_connection_of_another_driver_is_refused()
        {
            await using var connection = new OtherConnection();

            //The provider's builder, as an application reaches it: registered with the database, which the
            //set up of this class has done.
            await using var mySqlConnection = new MySqlConnection();
            var builder = fixture.CommandBuilder;

            var failure = await Assert.ThrowsAsync<DatabaseException>(
                () => builder.BulkInsert(connection, [new Line()], new DatabaseOptions(), TestContext.Current.CancellationToken));

            Assert.Equal("MySqlConnection required. 'OtherConnection' received.", failure.Message);
        }
    }
}
