using System.Data;
using System.Data.Common;
using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.Domain;
using cl2j.Database.Exceptions;
using cl2j.Database.Helpers;
using cl2j.Database.PostgreSql;
using cl2j.Database.TypeHandlers;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     What a handler may decide beyond the conversion: the column type, the parameter and the
    ///     read.
    /// </summary>
    public class TypeHandlerOverrideTests
    {
        private static RecordingDbConnection Connect(ICommandBuilder builder, Func<DbParameter> parameters)
        {
            var connection = new RecordingDbConnection { ParameterFactory = parameters };
            DatabaseConnectionContext.Attach(connection, new DatabaseContext(builder, new DatabaseOptions(), NullLogger.Instance));
            return connection;
        }

        private static ICommandBuilder PostgreSql(Action<IDatabaseBuilder> register)
        {
            var services = new ServiceCollection();
            register(services.AddPostgreSqlDatabase(o => o.ConnectionString = "Host=localhost;Database=test"));

            using var provider = services.BuildServiceProvider();
            return provider.GetRequiredService<ICommandBuilder>();
        }

        private static ICommandBuilder Declaring()
            => TypeHandlerHarness.SqlServer(b => b.AddTypeHandler(new NationalDocumentIdHandler()).AddTypeHandler(new LegacyDateHandler()));

        private static string[] Lines(ICommandBuilder builder, Type type)
            => [.. builder.GetCreateTableStatement(type).Text.Split('\n').Select(line => line.Trim().TrimStart(','))];

        [Fact]
        public void A_handler_can_declare_the_column_type()
        {
            var lines = Lines(Declaring(), typeof(Note));

            //A string key with no Length: the handler has said what the column is.
            Assert.Contains("[Id] nvarchar(40) NOT NULL", lines);
            Assert.Contains("[Defaulted] nchar(4) DEFAULT 'x'", lines);
            Assert.Contains("[Pinned] char(10)", lines);
            //Nothing declared: the provider's type of the stored type.
            Assert.Contains("[Parent] varchar(12)", lines);
        }

        [Fact]
        public void A_column_tells_the_type_that_was_declared_for_it()
        {
            var columns = TableDescriptorFactory.Create(typeof(Note), Declaring().DatabaseFormatter).Columns
                .ToDictionary(c => c.Name, c => c.DeclaredType);

            Assert.Equal("nvarchar(40)", columns["Id"]);
            Assert.Equal("char(10)", columns["Pinned"]);
            Assert.Null(columns["Parent"]);
        }

        [Fact]
        public async Task The_declared_column_type_also_declares_the_parameter()
        {
            var connection = Connect(Declaring(), () => new SqlParameter());

            await connection.Execute("SELECT 1", new NoteKey { Id = new DocumentId("é"), At = new DateTime(2026, 1, 2) });

            var parameters = connection.Commands.Single().Parameters.Cast<DbParameter>().ToList();
            //Not AnsiString, which would drop what the nvarchar key holds; not datetime2 for a
            //column declared datetime.
            Assert.Equal(DbType.String, parameters[0].DbType);
            Assert.Equal(DbType.DateTime, parameters[1].DbType);
        }

        [Fact]
        public async Task A_handler_prepares_its_parameters_after_the_provider()
        {
            var handler = new StampHandler();
            var connection = Connect(PostgreSql(b => b.AddTypeHandler(handler)), () => new NpgsqlParameter());

            await connection.Execute("SELECT 1", new { At = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), Gone = (DateTime?)null, Other = 1 });

            Assert.Equal(["At", "Gone"], handler.Prepared.Select(p => p.Column));
            //The provider had already made the value Unspecified.
            Assert.Equal(DateTimeKind.Unspecified, Assert.IsType<DateTime>(handler.Prepared[0].Value).Kind);
            Assert.Equal(DBNull.Value, handler.Prepared[1].Value);
            var parameters = connection.Commands.Single().Parameters.Cast<DbParameter>().ToList();
            Assert.Equal([DbType.Date, DbType.Date], parameters.Take(2).Select(p => p.DbType));
            Assert.NotEqual(DbType.Date, parameters[2].DbType);
        }

        [Fact]
        public void A_handler_can_read_the_column_itself()
        {
            var builder = TypeHandlerHarness.SqlServer(b => b
                .AddTypeHandler(new ShoutingEmailHandler())
                .AddTypeHandler(new MoneyHandler())
                .AddTypeHandler(new OrderIdHandler()));
            var descriptor = TableDescriptorFactory.Create(typeof(Mailbox), builder.DatabaseFormatter);
            var table = new DataTable();
            table.Columns.Add("Id", typeof(int));
            table.Columns.Add("Email", typeof(string));
            table.Columns.Add("Backup", typeof(string));
            table.Columns.Add("Total", typeof(decimal));
            table.Columns.Add("Discount", typeof(decimal));
            table.Columns.Add("Parent", typeof(int));
            table.Columns.Add("Tags", typeof(string[]));
            table.Rows.Add(1, "a@b.c", DBNull.Value, 1m, DBNull.Value, DBNull.Value, DBNull.Value);

            var generated = DbReaderExtensions.GetRowReader<Mailbox>(descriptor);
            Assert.True(generated.IsGenerated);
            foreach (var reader in new[] { generated, RuntimeRowReader.Create<Mailbox>(descriptor) })
            {
                using var data = table.CreateDataReader();
                var ordinals = reader.GetOrdinals(data);
                Assert.True(data.Read());

                var row = reader.Read(data, ordinals);

                Assert.Equal(new Email("A@B.C"), row.Email);
                //An optional NULL never reaches the override.
                Assert.Null(row.Backup);
            }
        }

        [Fact]
        public void A_stored_type_the_provider_has_no_column_for_is_refused_at_create_table_only()
        {
            var builder = Places();

            var exception = Assert.Throws<DatabaseException>(() => builder.GetCreateTableStatement(typeof(Visit)));

            Assert.Contains(nameof(Coordinates), exception.Message, StringComparison.Ordinal);
            Assert.Contains("TypeName", exception.Message, StringComparison.Ordinal);
            Assert.Contains("GetColumnType", exception.Message, StringComparison.Ordinal);
            Assert.Contains("[Where]", builder.GetInsertStatement(typeof(Visit)).Text, StringComparison.Ordinal);
        }

        [Fact]
        public async Task A_stored_type_the_provider_has_no_column_for_is_still_bound()
        {
            var connection = Connect(Places(), () => new SqlParameter());

            await connection.Execute("SELECT 1", new Visit { Id = 1, Where = new Place(1, 2) });

            var parameters = connection.Commands.Single().Parameters.Cast<DbParameter>().ToList();
            Assert.Equal(new Coordinates(1, 2), parameters[1].Value);
            //A null of a type the provider cannot declare keeps the provider's default.
            Assert.Equal(DBNull.Value, parameters[2].Value);
            Assert.Equal(new SqlParameter().DbType, parameters[2].DbType);
        }

        [Fact]
        public void A_stored_type_the_provider_has_no_column_for_is_read_and_bulk_written()
        {
            var descriptor = TableDescriptorFactory.Create(typeof(Visit), Places().DatabaseFormatter);
            var rows = DataTableHelpers.CreateDataTable([new Visit { Id = 1, Where = new Place(1, 2) }], "Visits", descriptor.Columns);

            Assert.Equal(typeof(Coordinates), rows.Columns["Back"]!.DataType);
            var reader = DbReaderExtensions.GetRowReader<Visit>(descriptor);
            using var data = rows.CreateDataReader();
            var ordinals = reader.GetOrdinals(data);
            Assert.True(data.Read());
            var read = reader.Read(data, ordinals);

            Assert.Equal(new Place(1, 2), read.Where);
            Assert.Null(read.Back);
        }

        private static ICommandBuilder Places()
            => TypeHandlerHarness.SqlServer(b => b.AddTypeHandler<Place, Coordinates>(p => new Coordinates(p.X, p.Y), c => new Place(c.X, c.Y)));

        //A struct no provider knows, and the domain type stored as it.
        internal readonly record struct Coordinates(int X, int Y);

        internal readonly record struct Place(int X, int Y);

        private sealed class Visit
        {
            public int Id { get; set; }

            public Place Where { get; set; }

            public Place? Back { get; set; }
        }

        [Table("Notes")]
        private sealed class Note
        {
            [Column(Key = KeyType.Key)]
            public DocumentId Id { get; set; }

            [Column(Length = 12)]
            public DocumentId? Parent { get; set; }

            [Column(TypeName = "char(10)")]
            public DocumentId Pinned { get; set; }

            [Column(Default = "'x'")]
            public DocumentId Defaulted { get; set; }
        }

        private sealed class NoteKey
        {
            [Column(Key = KeyType.Key)]
            public DocumentId Id { get; set; }

            public DateTime At { get; set; }
        }

        private sealed class NationalDocumentIdHandler : TypeHandler<DocumentId, string>
        {
            public override string ToStored(DocumentId value) => value.Value;

            public override DocumentId FromStored(string value) => new(value);

            public override string? GetColumnType(ColumnDescriptor column)
                => column.ColumnAtribute.Key != KeyType.None ? "nvarchar(40)"
                    : string.IsNullOrEmpty(column.ColumnAtribute.Default) ? null : "nchar(4)";
        }

        private sealed class LegacyDateHandler : TypeHandler<DateTime, DateTime>
        {
            public override DateTime ToStored(DateTime value) => value;

            public override DateTime FromStored(DateTime value) => value;

            public override string? GetColumnType(ColumnDescriptor column) => "datetime";
        }

        private sealed class StampHandler : TypeHandler<DateTime, DateTime>
        {
            public List<(string Column, object? Value)> Prepared { get; } = [];

            public override DateTime ToStored(DateTime value) => value;

            public override DateTime FromStored(DateTime value) => value;

            public override void PrepareParameter(DbParameter parameter, ColumnDescriptor column)
            {
                Prepared.Add((column.Name, parameter.Value));
                parameter.DbType = DbType.Date;
            }
        }

        private sealed class ShoutingEmailHandler : TypeHandler<Email, string>
        {
            public override string ToStored(Email value) => value.Address;

            public override Email FromStored(string value) => new(value);

            public override Email Read(DbDataReader reader, int ordinal) => new(reader.GetString(ordinal).ToUpperInvariant());
        }
    }
}
