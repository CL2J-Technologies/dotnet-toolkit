using System.Data.Common;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Descriptors;
using cl2j.Database.MySql;
using cl2j.Database.PostgreSql;
using cl2j.Database.SqlServer;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     <c>Exists(filter)</c> and <c>QuerySingle(filter)</c> read one row, so they ask the server
    ///     for one (issue #251), on the engines where reading one row of many costs the others too.
    /// </summary>
    public class QuerySingleStatementTests
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        private static readonly object Filter = new { Label = "a" };

        private static TableDescriptor Parcels(ICommandBuilder builder)
            => TableDescriptorFactory.Create(typeof(Parcel), builder.DatabaseFormatter);

        private static string Single(ICommandBuilder builder) => builder.GetQuerySingleStatement(Parcels(builder), Filter.GetType()).Text;

        private static string Many(ICommandBuilder builder) => builder.GetQueryStatement(Parcels(builder), Filter.GetType()).Text;

        [Fact]
        public void SqlServer_asks_for_the_top_row()
        {
            var builder = new SqlServerCommandBuilder();

            Assert.Equal("SELECT TOP (1) " + Many(builder)["SELECT ".Length..], Single(builder));
        }

        [Fact]
        public void PostgreSql_limits_to_one_row()
        {
            var builder = new PostgreSqlCommandBuilder();

            Assert.Equal(Many(builder) + " LIMIT 1", Single(builder));
        }

        [Fact]
        public void MySql_keeps_the_text_of_the_query()
        {
            var builder = new MySqlCommandBuilder();

            Assert.Equal(Many(builder), Single(builder));
        }

        [Fact]
        public void A_builder_that_says_nothing_keeps_the_text_of_the_query()
        {
            var builder = new TestProviderCommandBuilder();

            Assert.Equal(Many(builder), Single(builder));
        }

        [Fact]
        public void A_command_builder_that_is_not_relational_keeps_the_text_of_the_query()
        {
            var relational = new SqlServerCommandBuilder();
            var foreign = ForeignCommandBuilder.Around(relational);

            //The proxy stands for an implementation written before the member existed: the default of
            //the interface is asked, which the proxy hands to the relational builder behind it.
            Assert.Equal(Single(relational), Single(foreign));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void An_overridden_query_keeps_the_text_it_writes(bool postgreSql)
        {
            ICommandBuilder builder = postgreSql ? new FilteringPostgreSql() : new FilteringSqlServer();

            Assert.EndsWith(" /*filtered*/", Single(builder), StringComparison.Ordinal);
            Assert.Equal(Many(builder), Single(builder));
        }

        [Fact]
        public void A_query_taken_over_through_the_interface_keeps_its_text()
        {
            ICommandBuilder builder = new ReimplementedSqlServer();

            Assert.Equal(Many(builder), Single(builder));
            Assert.EndsWith(" /*taken over*/", Single(builder), StringComparison.Ordinal);
        }

        [Fact]
        public void The_statement_of_the_query_is_not_changed()
        {
            var builder = new KeepingSqlServer();
            var table = Parcels(builder);

            var single = builder.GetQuerySingleStatement(table, Filter.GetType());

            Assert.StartsWith("SELECT TOP (1) ", single.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("TOP", builder.GetQueryStatement(table, Filter.GetType()).Text, StringComparison.Ordinal);
            Assert.Same(table, single.TableDescriptor);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void The_values_that_travel_with_the_text_travel_with_the_limited_one(bool postgreSql)
        {
            ICommandBuilder builder = postgreSql ? new ValuedPostgreSql() : new ValuedSqlServer();

            var single = builder.GetQuerySingleStatement(Parcels(builder), Filter.GetType());

            Assert.Equal("tenant", Assert.Single(single.Parameters).Name);
        }

        [Fact]
        public async Task Exists_and_QuerySingle_send_the_single_row_statement()
        {
            var builder = new LimitingBuilder();
            var database = new RecordingDatabase(builder);
            var view = database.Table<Parcel>();

            await view.Exists(Filter, Token);
            await view.QuerySingle(Filter, Token);
            await database.Table<Parcel>("Parcels_2").Exists(Filter, Token);

            var sent = database.Connections.SelectMany(c => c.Commands).Select(c => c.CommandText).ToList();
            Assert.Equal(3, sent.Count);
            Assert.All(sent, text => Assert.EndsWith(" /*one*/", text, StringComparison.Ordinal));
        }

        [Fact]
        public async Task Query_and_QueryStream_keep_their_text()
        {
            var builder = new LimitingBuilder();
            var database = new RecordingDatabase(builder);
            var view = database.Table<Parcel>();

            await view.Query(Filter, Token);
            await foreach (var _ in view.QueryStream(Filter, Token))
            {
            }

            var sent = database.Connections.SelectMany(c => c.Commands).Select(c => c.CommandText).ToList();
            Assert.Equal(2, sent.Count);
            Assert.All(sent, text => Assert.Equal(Many(builder), text));
        }

        private sealed class ValuedSqlServer : SqlServerCommandBuilder
        {
            public override TextStatement GetQueryStatement(TableDescriptor table, Type paramType)
            {
                var statement = base.GetQueryStatement(table, paramType);
                statement.Parameters.Add(new StatementParameter("tenant", 1));
                return statement;
            }
        }

        private sealed class ValuedPostgreSql : PostgreSqlCommandBuilder
        {
            public override TextStatement GetQueryStatement(TableDescriptor table, Type paramType)
            {
                var statement = base.GetQueryStatement(table, paramType);
                statement.Parameters.Add(new StatementParameter("tenant", 1));
                return statement;
            }
        }

        private sealed class LimitingBuilder : TestProviderCommandBuilder
        {
            public override TextStatement GetQuerySingleStatement(TableDescriptor table, Type paramType)
            {
                var statement = base.GetQuerySingleStatement(table, paramType);
                statement.Text += " /*one*/";
                return statement;
            }
        }

        private sealed class FilteringSqlServer : SqlServerCommandBuilder
        {
            public override TextStatement GetQueryStatement(TableDescriptor table, Type paramType)
            {
                var statement = base.GetQueryStatement(table, paramType);
                statement.Text += " /*filtered*/";
                return statement;
            }
        }

        private sealed class FilteringPostgreSql : PostgreSqlCommandBuilder
        {
            public override TextStatement GetQueryStatement(TableDescriptor table, Type paramType)
            {
                var statement = base.GetQueryStatement(table, paramType);
                statement.Text += " /*filtered*/";
                return statement;
            }
        }

        private sealed class ReimplementedSqlServer : SqlServerCommandBuilder, ICommandBuilder
        {
            public new TextStatement GetQueryStatement(TableDescriptor table, Type paramType)
            {
                var statement = base.GetQueryStatement(table, paramType);
                statement.Text += " /*taken over*/";
                return statement;
            }
        }

        //An override may hand out the same statement each time: the limit must not be written on it.
        private sealed class KeepingSqlServer : SqlServerCommandBuilder
        {
            private TextStatement? kept;

            public override TextStatement GetQueryStatement(TableDescriptor table, Type paramType)
                => kept ??= base.GetQueryStatement(table, paramType);
        }
    }
}
