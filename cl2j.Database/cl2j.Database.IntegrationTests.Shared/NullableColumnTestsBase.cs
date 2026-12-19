using cl2j.Database.DataAnnotations;
using cl2j.Database.Keys;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     Nullable value types. Every one of them used to be created as varchar(MAX), because
    ///     Nullable&lt;int&gt; is not int and missed every branch of the type mapping. A nullable
    ///     column is entirely ordinary, so this was the widest of the three mapping defects.
    /// </summary>
    public abstract class NullableColumnTestsBase(IDatabaseFixture fixture) : IAsyncLifetime
    {
        //The DATA_TYPE that INFORMATION_SCHEMA.COLUMNS reports for the column each CLR type maps
        //to. The names are the catalog's, which differ per provider; override what yours says.

        /// <summary>The catalog type of an <c>int?</c> column. SQL Server: <c>int</c>.</summary>
        protected virtual string IntTypeName => "int";

        /// <summary>The catalog type of a <c>DateTime?</c> column. SQL Server: <c>datetime2</c>.</summary>
        protected virtual string DateTimeTypeName => "datetime2";

        /// <summary>The catalog type of a <c>Guid?</c> column. SQL Server: <c>uniqueidentifier</c>.</summary>
        protected virtual string GuidTypeName => "uniqueidentifier";

        public async ValueTask InitializeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<NullableRow>().DropTableIfExists(CancellationToken.None);
            await session.Table<NullableRow>().CreateTable();
            await session.Table<NullableMomentRow>().DropTableIfExists(CancellationToken.None);
            await session.Table<NullableMomentRow>().CreateTable();
        }

        public async ValueTask DisposeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<NullableRow>().DropTableIfExists(CancellationToken.None);
            await session.Table<NullableMomentRow>().DropTableIfExists(CancellationToken.None);
            GC.SuppressFinalize(this);
        }

        [Fact]
        public async Task A_value_survives_the_round_trip()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var id = await session.Table<NullableRow>().NewKey();
            var when = new DateTime(2026, 9, 6, 12, 0, 0, DateTimeKind.Unspecified);
            var reference = Guid.NewGuid();

            await session.Table<NullableRow>().Insert(new NullableRow { Id = id, MaybeCount = 42, MaybeWhen = when, MaybeRef = reference });

            var read = await session.Table<NullableRow>().QueryKey(id);

            Assert.Equal(42, read!.MaybeCount);
            Assert.Equal(when, read.MaybeWhen);
            Assert.Equal(reference, read.MaybeRef);
        }

        [Fact]
        public async Task An_absent_value_comes_back_null()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var id = await session.Table<NullableRow>().NewKey();

            await session.Table<NullableRow>().Insert(new NullableRow { Id = id });

            var read = await session.Table<NullableRow>().QueryKey(id);

            Assert.Null(read!.MaybeCount);
            Assert.Null(read.MaybeWhen);
            Assert.Null(read.MaybeRef);
        }

        [Fact]
        public async Task Insert_and_BulkInsert_store_the_same_value_for_a_null_DateTimeOffset()
        {
            //No current time is made up on either path: a null DateTimeOffset? with no column default
            //is stored as NULL, as the value says (issue #211).
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var inserted = await session.Table<NullableMomentRow>().NewKey();
            var bulk = await session.Table<NullableMomentRow>().NewKey();

            await session.Table<NullableMomentRow>().Insert(new NullableMomentRow { Id = inserted, Moment = null });
            await session.Table<NullableMomentRow>().BulkInsert([new NullableMomentRow { Id = bulk, Moment = null }]);

            var viaInsert = await session.Table<NullableMomentRow>().QueryKey(inserted);
            var viaBulk = await session.Table<NullableMomentRow>().QueryKey(bulk);
            Assert.Null(viaInsert!.Moment);
            Assert.Equal(viaInsert.Moment, viaBulk!.Moment);
        }

        [Fact]
        public async Task The_columns_are_declared_with_the_types_they_wrap()
        {
            await using var connection = await fixture.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT COLUMN_NAME, DATA_TYPE, IS_NULLABLE FROM INFORMATION_SCHEMA.COLUMNS
                WHERE TABLE_NAME = 'Nullable'{fixture.CatalogScopeFilter}
                """;

            var types = new Dictionary<string, string>(StringComparer.Ordinal);
            await using (var reader = await command.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                    types[reader.GetString(0)] = reader.GetString(1);
            }

            Assert.Equal(IntTypeName, types["MaybeCount"]);
            Assert.Equal(DateTimeTypeName, types["MaybeWhen"]);
            Assert.Equal(GuidTypeName, types["MaybeRef"]);
        }
    }

    /// <summary>A nullable <c>DateTimeOffset</c> with no column default: what Insert and BulkInsert store for a null (issue #211).</summary>
    [Table("NullableMoment")]
    public sealed class NullableMomentRow
    {
        [Column(Name = "Id", IsKey = true, KeySource = KeySource.Caller, Length = 50, KeyGenerator = typeof(StringKeys))]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "Moment")]
        public DateTimeOffset? Moment { get; set; }
    }
}
