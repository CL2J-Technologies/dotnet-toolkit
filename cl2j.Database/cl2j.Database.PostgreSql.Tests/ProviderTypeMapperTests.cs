using System.Data;
using System.Data.Common;
using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.Exceptions;
using cl2j.Database.Tests;
using cl2j.Database.TypeHandlers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace cl2j.Database.PostgreSql.Tests
{
    /// <summary>
    ///     A provider written outside the library, with a type mapper of its own: its driver hands
    ///     booleans over as numbers. This assembly sees only what the packages make public.
    /// </summary>
    public class ProviderTypeMapperTests
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        private static ServiceProvider Build(RecordingDbConnection connection, Action<IDatabaseBuilder>? configure = null, Func<ICommandBuilder>? commandBuilder = null)
        {
            var services = new ServiceCollection();
            var builder = services.AddDatabaseProvider(
                null,
                o => o.ConnectionString = "x",
                commandBuilder ?? (() => new NumericFlagsCommandBuilder()),
                (options, built, logger) => new FlagsDatabase(built, options, logger, connection));
            configure?.Invoke(builder);
            return services.BuildServiceProvider();
        }

        private static DataTable Rows()
        {
            var table = new DataTable();
            table.Columns.Add("Id", typeof(int));
            table.Columns.Add("Active", typeof(int));
            table.Columns.Add("Archived", typeof(int));
            table.Columns.Add("Label", typeof(string));
            table.Rows.Add(1, 1, DBNull.Value, "first");
            table.Rows.Add(2, 0, 1, DBNull.Value);
            return table;
        }

        private static async Task<(bool, bool?)[]> Read(ServiceProvider provider)
        {
            await using var connection = await provider.GetRequiredService<IDatabase>().CreateConnection();
            return [.. (await connection.Query<Switch>()).Select(s => (s.Active, s.Archived))];
        }

        [Fact]
        public async Task The_mapper_of_the_provider_reads_what_its_driver_hands_over()
        {
            using var provider = Build(new RecordingDbConnection { ReaderShape = Rows() });

            var rows = await Read(provider);

            Assert.Equal([(true, null), (false, true)], rows);
        }

        [Fact]
        public void The_mapper_of_the_provider_declares_and_the_untouched_types_stay()
        {
            using var provider = Build(new RecordingDbConnection());

            var text = provider.GetRequiredService<ICommandBuilder>().GetCreateTableStatement(typeof(Switch)).Text;

            Assert.Contains("\"Active\" number(1)", text, StringComparison.Ordinal);
            Assert.Contains("\"Label\" text", text, StringComparison.Ordinal);
        }

        [Fact]
        public async Task A_consumer_mapper_is_given_the_mapper_of_the_provider()
        {
            var seen = new List<Type>();
            using var provider = Build(
                new RecordingDbConnection { ReaderShape = Rows() },
                b => b.UseTypeMapper(theirs => new Spy(theirs, seen)));

            var rows = await Read(provider);

            Assert.Equal([(true, null), (false, true)], rows);
            Assert.Equal([typeof(int), typeof(int)], seen);
        }

        [Fact]
        public void A_provider_mapper_that_is_null_is_refused()
        {
            using var provider = Build(new RecordingDbConnection(), commandBuilder: () => new NoMapperCommandBuilder());
            var commandBuilder = provider.GetRequiredService<ICommandBuilder>();

            var exception = Assert.Throws<DatabaseException>(() => TableDescriptorFactory.Create(typeof(Switch), commandBuilder.DatabaseFormatter));

            Assert.Contains(nameof(NoMapperCommandBuilder), exception.Message, StringComparison.Ordinal);
        }

        [Table("Switches")]
        private sealed class Switch
        {
            public int Id { get; set; }

            public bool Active { get; set; }

            public bool? Archived { get; set; }

            public string? Label { get; set; }
        }

        private sealed class Spy(TypeMapper inner, List<Type> seen) : DelegatingTypeMapper(inner)
        {
            public override TypeHandler? GetHandler(ColumnDescriptor column)
            {
                var handler = base.GetHandler(column);
                if (handler is not null)
                    seen.Add(handler.StoredType);
                return handler;
            }
        }

        private sealed class NumericFlagHandler : TypeHandler<bool, int>
        {
            public override int ToStored(bool value) => value ? 1 : 0;

            public override bool FromStored(int value) => value != 0;

            public override string? GetColumnType(ColumnDescriptor column) => "number(1)";
        }

        private sealed class NumericFlags(TypeMapper inner) : DelegatingTypeMapper(inner)
        {
            private static readonly NumericFlagHandler Flag = new();

            public override TypeHandler? GetHandler(ColumnDescriptor column)
                => base.GetHandler(column) ?? ((Nullable.GetUnderlyingType(column.Property.PropertyType) ?? column.Property.PropertyType) == typeof(bool) ? Flag : null);
        }

        private class NumericFlagsCommandBuilder : RelationalCommandBuilder
        {
            public NumericFlagsCommandBuilder() : base(null)
            {
            }

            protected override TypeMapper CreateTypeMapper(TypeMapper builtIn) => new NumericFlags(builtIn);

            public override bool Support(DbConnection connection) => connection is RecordingDbConnection;

            protected override string QuoteIdentifier(string name) => "\"" + name + "\"";

            protected override string? DefaultSchemaName => "main";

            protected override string? MapClrType(Type type, ColumnDescriptor column)
                => type == typeof(int) ? "int" : type == typeof(string) ? "text" : null;

            protected override string GetJsonColumnType(ColumnAttribute attribute) => "text";

            protected override string IdentityKeyDeclaration => " PRIMARY KEY";

            protected override string GuidKeyDeclaration => " PRIMARY KEY";

            protected override string GetIdentityRetrieval(TableDescriptor table, ColumnDescriptor identity) => string.Empty;

            protected override Task WriteBulkAsync(DbConnection connection, TableDescriptor table, IReadOnlyList<ColumnDescriptor> columns, DataTable rows, CancellationToken cancellationToken, DbTransaction? transaction)
                => throw new NotSupportedException();
        }

        private sealed class NoMapperCommandBuilder : NumericFlagsCommandBuilder
        {
            protected override TypeMapper CreateTypeMapper(TypeMapper builtIn) => null!;
        }

        private sealed class FlagsDatabase(ICommandBuilder commandBuilder, DatabaseOptions options, ILogger logger, DbConnection connection)
            : BaseDatabase(commandBuilder, options, logger)
        {
            public override Task<DbConnection> CreateConnection() => Task.FromResult(Attach(connection));
        }
    }
}
