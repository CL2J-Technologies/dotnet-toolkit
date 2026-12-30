using System.Data;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.Keys;
using cl2j.Database.TypeHandlers;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     <c>Upsert</c> and <c>InsertIfNotExists</c> on a table view, without a server: the shapes a
    ///     caller writes, what is refused before a connection is opened, and what a view written for
    ///     7.0 does. What the statements do to rows is tested against the three servers.
    /// </summary>
    public class UpsertTableTests
    {
        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        private static RecordingDatabase Database(Action<DatabaseOptions>? configure = null)
        {
            var options = new DatabaseOptions();
            configure?.Invoke(options);

            var shape = new DataTable();
            shape.Columns.Add("Id", typeof(string));
            return new RecordingDatabase(TestProviders.SqlServerBuilder(), options) { Configure = c => c.ReaderShape = shape };
        }

        private static UpsertRow Row() => new() { Code = "a", Label = "b" };

        private static string Sent(RecordingDatabase database) => Assert.Single(Assert.Single(database.Connections).Commands).CommandText;

        [Fact]
        public async Task Upsert_takes_an_item_alone_or_with_a_token()
        {
            var database = Database();
            var table = database.Table<UpsertRow>();

#pragma warning disable xUnit1051 // the call under test is the one without a token
            await table.Upsert(Row());
#pragma warning restore xUnit1051
            await table.Upsert(Row(), Cancel);
            await table.Upsert(Row(), cancellationToken: Cancel);

            Assert.Equal(3, database.Connections.Count);
        }

        [Fact]
        public async Task Upsert_takes_a_match_and_columns_written_once_each_by_name_or_by_place()
        {
            var database = Database();
            var table = database.Table<UpsertRow>();

            await table.Upsert(Row(), x => x.Code, cancellationToken: Cancel);
            await table.Upsert(Row(), match: x => x.Code, insertOnly: x => x.Label, cancellationToken: Cancel);
            await table.Upsert(Row(), x => x.Code, x => x.Label, Cancel);
            await table.Upsert(Row(), insertOnly: x => x.Label, cancellationToken: Cancel);

            Assert.Equal(4, database.Connections.Count);
        }

        [Fact]
        public async Task InsertIfNotExists_takes_an_item_alone_with_a_match_or_with_a_token()
        {
            var database = Database();
            var table = database.Table<UpsertRow>();

            //A recording connection returns no row, which says the row was there.
#pragma warning disable xUnit1051 // the call under test is the one without a token
            Assert.False(await table.InsertIfNotExists(Row()));
#pragma warning restore xUnit1051
            Assert.False(await table.InsertIfNotExists(Row(), Cancel));
            Assert.False(await table.InsertIfNotExists(Row(), x => x.Code, Cancel));
            Assert.False(await table.InsertIfNotExists(Row(), match: x => x.Code, cancellationToken: Cancel));
        }

        [Fact]
        public async Task A_view_written_for_7_0_refuses_both_by_name()
        {
            var table = Assert.IsAssignableFrom<IDatabaseTable<UpsertRow>>(new ViewOfSevenZero<UpsertRow>());

            var refusals = new[]
            {
                await Assert.ThrowsAsync<NotSupportedException>(() => table.Upsert(Row(), Cancel)),
                await Assert.ThrowsAsync<NotSupportedException>(() => table.Upsert(Row(), x => x.Code, cancellationToken: Cancel)),
                await Assert.ThrowsAsync<NotSupportedException>(() => table.InsertIfNotExists(Row(), Cancel)),
                await Assert.ThrowsAsync<NotSupportedException>(() => table.InsertIfNotExists(Row(), x => x.Code, Cancel))
            };

            Assert.All(refusals, refusal => Assert.Contains("ViewOfSevenZero", refusal.Message, StringComparison.Ordinal));
        }

        [Fact]
        public async Task A_null_match_value_is_refused_before_a_connection_is_opened()
        {
            var database = Database();
            var table = database.Table<UpsertRow>();
            var item = new UpsertRow { Code = null };

            var upsert = await Assert.ThrowsAsync<ArgumentException>(() => table.Upsert(item, x => x.Code, cancellationToken: Cancel));
            var insert = await Assert.ThrowsAsync<ArgumentException>(() => table.InsertIfNotExists(item, x => new { x.Code, x.Label }, Cancel));

            Assert.Contains("UpsertRow.Code", upsert.Message, StringComparison.Ordinal);
            Assert.Contains("UpsertRow.Code", insert.Message, StringComparison.Ordinal);
            Assert.Empty(database.Connections);
        }

        [Fact]
        public async Task A_match_value_a_type_handler_stores_as_null_is_refused()
        {
            var shape = new DataTable();
            shape.Columns.Add("Id", typeof(string));
            var builder = new cl2j.Database.SqlServer.SqlServerCommandBuilder();
            builder.TypeHandlers = new TypeHandlerCollection([new OptionalCodeHandler()]);
            var database = new RecordingDatabase(builder) { Configure = c => c.ReaderShape = shape };

            var refusal = await Assert.ThrowsAsync<ArgumentException>(
                () => database.Table<HandledRow>().Upsert(new HandledRow { Code = new OptionalCode(null) }, x => x.Code, cancellationToken: Cancel));

            Assert.Contains("HandledRow.Code", refusal.Message, StringComparison.Ordinal);
            Assert.Empty(database.Connections);
        }

        [Fact]
        public async Task A_null_item_and_a_cancelled_token_open_no_connection()
        {
            var database = Database();
            var table = database.Table<UpsertRow>();

            await Assert.ThrowsAsync<ArgumentNullException>(() => table.Upsert(null!, Cancel));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => table.Upsert(Row(), new CancellationToken(canceled: true)));

            Assert.Empty(database.Connections);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public async Task A_generated_key_left_unset_is_made(string? unset)
        {
            var database = Database();
            var item = new UpsertRow { Id = unset!, Code = "a" };

            await database.Table<UpsertRow>().Upsert(item, Cancel);

            Assert.False(string.IsNullOrEmpty(item.Id));
        }

        [Fact]
        public async Task A_generated_key_that_is_set_is_the_one_matched()
        {
            var database = Database();
            var item = new UpsertRow { Id = "given", Code = "a" };

            await database.Table<UpsertRow>().Upsert(item, Cancel);

            Assert.Equal("given", item.Id);
        }

        [Theory]
        [InlineData(0, 41)]
        [InlineData(7, 7)]
        public async Task A_generated_number_of_the_match_is_made_only_when_unset(int given, int expected)
        {
            var database = Database();
            var item = new NumberedRow { Id = given };

            await database.Table<NumberedRow>().Upsert(item, Cancel);

            Assert.Equal(expected, item.Id);
        }

        [Fact]
        public async Task A_generated_key_of_a_class_of_its_own_is_kept_when_set()
        {
            var shape = new DataTable();
            shape.Columns.Add("Id", typeof(string));
            var builder = new cl2j.Database.SqlServer.SqlServerCommandBuilder();
            builder.TypeHandlers = new TypeHandlerCollection([new RowNameHandler()]);
            var database = new RecordingDatabase(builder) { Configure = c => c.ReaderShape = shape };
            var item = new NamedByClassRow { Id = new RowName("given") };

            await database.Table<NamedByClassRow>().Upsert(item, Cancel);

            Assert.Equal("given", item.Id!.Value);
        }

        [Fact]
        public async Task A_row_that_was_there_leaves_the_key_of_the_item_as_it_was()
        {
            var database = Database();
            var item = new UpsertRow { Id = "given", Code = "a" };

            Assert.False(await database.Table<UpsertRow>().InsertIfNotExists(item, x => x.Code, Cancel));

            Assert.Equal("given", item.Id);
            Assert.Contains("WHERE", Sent(database), StringComparison.Ordinal);
        }
    }

    [Table("UpsertRows")]
    internal sealed class UpsertRow
    {
        [Column(IsKey = true, KeyPrefix = "up_", Length = 40)]
        public string Id { get; set; } = string.Empty;

        [Column(Length = 40)]
        public string? Code { get; set; }

        [Column(Length = 40)]
        public string? Label { get; set; }
    }

    internal sealed class NumberKeys : IKeyGenerator<int>
    {
        public Type KeyType => typeof(int);

        public int NewKey(ColumnDescriptor column) => 41;

        object IKeyGenerator.NewKey(ColumnDescriptor column) => NewKey(column);
    }

    [Table("NumberedRows")]
    internal sealed class NumberedRow
    {
        [Column(IsKey = true, KeyGenerator = typeof(NumberKeys))]
        public int Id { get; set; }
    }

    internal sealed record RowName(string Value);

    internal sealed class RowNameHandler : TypeHandler<RowName, string>
    {
        public override string ToStored(RowName value) => value.Value;

        public override RowName FromStored(string value) => new(value);
    }

    internal sealed class RowNameKeys : IKeyGenerator<string>
    {
        public Type KeyType => typeof(string);

        public string NewKey(ColumnDescriptor column) => "made";

        object IKeyGenerator.NewKey(ColumnDescriptor column) => NewKey(column);
    }

    [Table("NamedByClassRows")]
    internal sealed class NamedByClassRow
    {
        [Column(IsKey = true, KeyGenerator = typeof(RowNameKeys), Length = 40)]
        public RowName? Id { get; set; }
    }

    internal readonly record struct OptionalCode(string? Value);

    internal sealed class OptionalCodeHandler : TypeHandler<OptionalCode, string>
    {
        public override string ToStored(OptionalCode value) => value.Value!;

        public override OptionalCode FromStored(string value) => new(value);
    }

    [Table("HandledRows")]
    internal sealed class HandledRow
    {
        [Column(IsKey = true)]
        public int Id { get; set; }

        [Column(Length = 40)]
        public OptionalCode Code { get; set; }
    }

    //A view as written before the two operations: it has none of them.
    internal sealed class ViewOfSevenZero<T> : IDatabaseTable<T>
    {
        public Task<bool> TableExists(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task CreateTable(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task CreateTableIfRequired(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task DropTable(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task DropTableIfExists(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<string> NewKey(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<TKey> NewKey<TKey>(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<object?> Insert(T item, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<TOut?> Insert<TOut>(T item, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task BulkInsert(IEnumerable<T> items, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<int> Update(T item, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task UpdateColumn<TValue>(T item, string columnName, TValue? value, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<int> Delete(T item, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<int> DeleteKey(object key, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<string> BuildSelectStatement(string? sqlStatement = null, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<List<T>> Query(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<List<T>> Query(object? filter, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public IAsyncEnumerable<T> QueryStream(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public IAsyncEnumerable<T> QueryStream(object? filter, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<T?> QuerySingle(object filter, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<T?> QueryKey(object key, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<List<T>> QueryKeys(IEnumerable<object> keys, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<bool> Exists(object filter, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }
}
