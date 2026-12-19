using System.Data.Common;
using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Descriptors;
using cl2j.Database.Helpers;
using cl2j.Database.Databases;
using cl2j.Database.Keys;
using cl2j.Database.TypeHandlers;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     A <c>date</c> column read into a <see cref="DateTime"/> property, each way a column is
    ///     declared as one (<c>[Column(TypeName = "date")]</c> and a type mapper that names it), and
    ///     read as optional, nullable, required and required nullable, by the generated reader and by the
    ///     run-time one (issue #167). PostgreSQL hands a <see cref="DateOnly"/> back for such a column
    ///     where SQL Server and MySQL hand a <see cref="DateTime"/>: the read must give what
    ///     <c>GetDateTime</c> gives on every provider, kind included, and change nothing where the
    ///     driver already returned a <see cref="DateTime"/>.
    /// </summary>
    public abstract class DateColumnReadTestsBase(IDatabaseFixture fixture) : IAsyncLifetime
    {
        private static readonly DateTime Day = new(2026, 3, 4);
        private static readonly DateTime OtherDay = new(1999, 12, 31);

        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        public async ValueTask InitializeAsync() => await Drop(Cancel);

        public async ValueTask DisposeAsync()
        {
            await Drop(CancellationToken.None);
            GC.SuppressFinalize(this);
        }

        [Fact]
        public async Task A_date_column_named_by_TypeName_is_read_into_a_DateTime_by_both_readers()
        {
            await using var provider = Build(_ => { });
            var database = provider.GetRequiredService<IDatabase>();
            await database.Table<TypedDay>().CreateTable(Cancel);
            await database.Table<TypedDay>().Insert(new TypedDay { Id = 1, Optional = Day, Nullable = OtherDay, Required = Day, RequiredMaybe = OtherDay }, Cancel);
            await database.Table<TypedDay>().Insert(new TypedDay { Id = 2, Optional = Day, Required = Day, RequiredMaybe = OtherDay }, Cancel);
            await NullOptional("TypedDays");

            await AssertRead<TypedDay>(database, "TypedDays", row => (row.Id, row.Optional, row.Nullable, row.Required, row.RequiredMaybe));
        }

        [Fact]
        public async Task A_date_column_named_by_a_type_mapper_is_read_into_a_DateTime_by_both_readers()
        {
            await using var provider = Build(b => b.UseTypeMapper(ours => new Dates(ours)));
            var database = provider.GetRequiredService<IDatabase>();
            await database.Table<MappedDay>().CreateTable(Cancel);
            await database.Table<MappedDay>().Insert(new MappedDay { Id = 1, Optional = Day, Nullable = OtherDay, Required = Day, RequiredMaybe = OtherDay }, Cancel);
            await database.Table<MappedDay>().Insert(new MappedDay { Id = 2, Optional = Day, Required = Day, RequiredMaybe = OtherDay }, Cancel);
            await NullOptional("MappedDays");

            await AssertRead<MappedDay>(database, "MappedDays", row => (row.Id, row.Optional, row.Nullable, row.Required, row.RequiredMaybe));
        }

        //The two rows read by the generated reader, by the run-time one and by the table of the database,
        //against what GetDateTime gives for the same columns.
        private async Task AssertRead<T>(IDatabase database, string table, Func<T, (int Id, DateTime Optional, DateTime? Nullable, DateTime Required, DateTime? RequiredMaybe)> project)
            where T : new()
        {
            await using var connection = await fixture.OpenAsync();
            var descriptor = TableDescriptorFactory.Create(typeof(T), CommandBuilderFactory.GetCommandBuilder(connection).DatabaseFormatter);
            var generated = DbReaderExtensions.GetRowReader<T>(descriptor);
            Assert.True(generated.IsGenerated);

            var driver = await ReadWithGetDateTime(connection, table);
            var rows = new List<(string Reader, List<T> Rows)>
            {
                ("generated", await ReadAll(connection, generated, table)),
                ("run-time", await ReadAll(connection, RuntimeRowReader.Create<T>(descriptor), table)),
                ("table", (await database.Table<T>().Query(Cancel)).OrderBy(r => project(r).Id).ToList()),
            };

            foreach (var (reader, read) in rows)
            {
                Assert.Equal(2, read.Count);
                var first = project(read[0]);
                var second = project(read[1]);
                Assert.Equal(driver.Optional, first.Optional);
                Assert.Equal(driver.Optional.Kind, first.Optional.Kind);
                Assert.Equal(driver.Nullable, first.Nullable);
                Assert.Equal(driver.Nullable!.Value.Kind, first.Nullable!.Value.Kind);
                Assert.Equal(driver.Required, first.Required);
                Assert.Equal(driver.Required.Kind, first.Required.Kind);
                Assert.Equal(driver.RequiredMaybe, first.RequiredMaybe);
                Assert.Equal(driver.RequiredMaybe!.Value.Kind, first.RequiredMaybe!.Value.Kind);
                //NULL reads as the default for the two optional columns.
                Assert.Equal(default, second.Optional);
                Assert.Null(second.Nullable);
                Assert.Equal(driver.Required, second.Required);
                Assert.Equal(driver.RequiredMaybe, second.RequiredMaybe);
                Assert.True(first.Optional == Day && first.Nullable == OtherDay, $"{reader}: {first}");
            }
        }

        //The insert writes a value for a DateTime that is not nullable, never a NULL: the column is made one here.
        private async Task NullOptional(string table)
        {
            await using var connection = await fixture.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = TestSql.Quote(connection, $"UPDATE [{table}] SET [Optional] = NULL WHERE [Id] = 2");
            await command.ExecuteNonQueryAsync(Cancel);
        }

        private static async Task<(DateTime Optional, DateTime? Nullable, DateTime Required, DateTime? RequiredMaybe)> ReadWithGetDateTime(DbConnection connection, string table)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = TestSql.Quote(connection, $"SELECT [Optional], [Nullable], [Required], [RequiredMaybe] FROM [{table}] WHERE [Id] = 1");
            await using var data = await command.ExecuteReaderAsync(Cancel);
            Assert.True(await data.ReadAsync(Cancel));
            return (data.GetDateTime(0), data.GetDateTime(1), data.GetDateTime(2), data.GetDateTime(3));
        }

        private static async Task<List<T>> ReadAll<T>(DbConnection connection, DbRowReader<T> reader, string table)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = TestSql.Quote(connection, $"SELECT * FROM [{table}] ORDER BY [Id]");
            await using var data = await command.ExecuteReaderAsync(Cancel);
            var ordinals = reader.GetOrdinals(data);
            var rows = new List<T>();
            while (await data.ReadAsync(Cancel))
                rows.Add(reader.Read(data, ordinals));
            return rows;
        }

        private ServiceProvider Build(Action<IDatabaseBuilder> configure)
        {
            var services = new ServiceCollection();
            configure(fixture.AddDatabase(services, null, o => o.ConnectionString = fixture.ConnectionString));
            return services.BuildServiceProvider();
        }

        private async Task Drop(CancellationToken cancellationToken)
        {
            await using var provider = Build(_ => { });
            var database = provider.GetRequiredService<IDatabase>();
            await database.Table<TypedDay>().DropTableIfExists(cancellationToken);
            await database.Table<MappedDay>().DropTableIfExists(cancellationToken);
        }

        private sealed class Dates(TypeMapper inner) : DelegatingTypeMapper(inner)
        {
            public override string? GetColumnType(ColumnDescriptor column)
                => column.Property.DeclaringType == typeof(MappedDay) && column.Name != nameof(MappedDay.Id) ? "date" : base.GetColumnType(column);
        }
    }

    /// <summary>Four <c>date</c> columns declared on the properties.</summary>
    [Table("TypedDays")]
    public sealed class TypedDay
    {
        [Column(KeySource = KeySource.Caller)]
        public int Id { get; set; }

        [Column(TypeName = "date")]
        public DateTime Optional { get; set; }

        [Column(TypeName = "date")]
        public DateTime? Nullable { get; set; }

        [Column(TypeName = "date", Required = true)]
        public DateTime Required { get; set; }

        [Column(TypeName = "date", Required = true)]
        public DateTime? RequiredMaybe { get; set; }
    }

    /// <summary>The same four columns, declared <c>date</c> by a type mapper.</summary>
    [Table("MappedDays")]
    public sealed class MappedDay
    {
        [Column(KeySource = KeySource.Caller)]
        public int Id { get; set; }

        public DateTime Optional { get; set; }

        public DateTime? Nullable { get; set; }

        [Column(Required = true)]
        public DateTime Required { get; set; }

        [Column(Required = true)]
        public DateTime? RequiredMaybe { get; set; }
    }
}
