using System.Data.Common;
using System.Globalization;
using cl2j.Database.IntegrationTests;
using MySqlConnector;
using Xunit;

namespace cl2j.Database.MySql.IntegrationTests
{
    /// <summary>
    ///     Where MySQL's behaviour differs from SQL Server's and the shared suite cannot say so:
    ///     each test pins what the server and the driver do, and docs/providers/mysql.md quotes
    ///     them. Not endorsements: a "characterisation" test is there so that a change of server or
    ///     driver that alters the behaviour is noticed.
    /// </summary>
    [Collection(MySqlTestGroup.Name)]
    public class MySqlBehaviourTests(MySqlFixture fixture) : IAsyncLifetime
    {
        private static readonly TestTable[] Tables =
        [
            TestTable.Of<MyKeyedRow>(), TestTable.Of<MyTooWideRow>(), TestTable.Of<MyTooLongColumnRow>(), TestTable.Of<MyUnboundedRow>(),
            TestTable.Of<MyShortRow>(), TestTable.Of<MyBatchRow>(), TestTable.Of<MyTemporalRow>(),
        ];

        public async ValueTask InitializeAsync() => await DropAll();

        public async ValueTask DisposeAsync()
        {
            await DropAll();
            GC.SuppressFinalize(this);
        }

        private async Task DropAll()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            foreach (var table in Tables)
                await table.DropIfExists(session, CancellationToken.None);
        }

        private static async Task<string> Raw(DbConnection connection, string sql)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            return Convert.ToString(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture) ?? "<null>";
        }

        //The three ways a row gets in: a parameterised INSERT, the batched multi-row INSERT and
        //MySqlBulkCopy (the connection string allows LOAD DATA LOCAL INFILE).
        public static TheoryData<string> Writes => new() { "insert", "batched", "bulkcopy" };

        private async Task Write<T>(string how, T row) where T : class
        {
            await using var connection = how == "bulkcopy" ? await fixture.BulkCopy.OpenAsync() : await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            if (how == "insert")
                await session.Table<T>().Insert(row);
            else
                await session.Table<T>().BulkInsert([row]);
        }

        #region Offset and precision

        [Theory]
        [MemberData(nameof(Writes))]
        public async Task A_DateTimeOffset_is_stored_as_the_utc_instant_and_comes_back_with_offset_zero(string how)
        {
            //MySqlConnector converts a DateTimeOffset parameter to UTC, and MySqlBulkCopy and the
            //batched INSERT (a parameter too) do the same: the three paths agree with the reader,
            //which takes a datetime as UTC. The instant is right; the -05:00 is gone.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<MyTemporalRow>().CreateTable(TestContext.Current.CancellationToken);
            var moment = new DateTimeOffset(2026, 11, 24, 8, 0, 0, TimeSpan.FromHours(-5));

            await Write(how, new MyTemporalRow { Id = "r", Moment = moment, At = new DateTime(2026, 11, 24, 8, 0, 0) });

            Assert.Equal("2026-11-24 13:00:00.000000", await Raw(connection, "SELECT CAST(`Moment` AS CHAR) FROM `My_Temporal`"));
            var read = await session.Table<MyTemporalRow>().QueryKey("r", TestContext.Current.CancellationToken);
            Assert.Equal(TimeSpan.Zero, read!.Moment.Offset);
            Assert.Equal(moment, read.Moment);
        }

        [Fact]
        public async Task An_update_converts_the_offset_the_same_way()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<MyTemporalRow>().CreateTable(TestContext.Current.CancellationToken);
            await session.Table<MyTemporalRow>().Insert(new MyTemporalRow { Id = "r", Moment = DateTimeOffset.UnixEpoch, At = new DateTime(2026, 1, 1) }, TestContext.Current.CancellationToken);

            await session.Table<MyTemporalRow>().Update(new MyTemporalRow { Id = "r", Moment = new DateTimeOffset(2026, 11, 24, 8, 0, 0, TimeSpan.FromHours(3)), At = new DateTime(2026, 1, 1) }, TestContext.Current.CancellationToken);

            Assert.Equal("2026-11-24 05:00:00.000000", await Raw(connection, "SELECT CAST(`Moment` AS CHAR) FROM `My_Temporal`"));
        }

        [Theory]
        [MemberData(nameof(Writes))]
        public async Task The_seventh_fractional_digit_is_truncated_not_rounded(string how)
        {
            //datetime(6) stops at the microsecond. The driver cuts the tick count, it does not round:
            //.9999999 stays .999999 instead of carrying into the next second. The same for the
            //parameter (DbType.DateTime2, which the core binds every DateTime with) and both bulk
            //paths.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<MyTemporalRow>().CreateTable(TestContext.Current.CancellationToken);
            var at = new DateTime(2026, 11, 24, 13, 14, 15).AddTicks(9_999_999);

            await Write(how, new MyTemporalRow { Id = "r", At = at, Moment = DateTimeOffset.UnixEpoch });

            Assert.Equal("2026-11-24 13:14:15.999999", await Raw(connection, "SELECT CAST(`At` AS CHAR) FROM `My_Temporal`"));
            var read = await session.Table<MyTemporalRow>().QueryKey("r", TestContext.Current.CancellationToken);
            Assert.Equal(at.AddTicks(-9), read!.At);
        }

        [Theory]
        [InlineData(DateTimeKind.Utc)]
        [InlineData(DateTimeKind.Local)]
        [InlineData(DateTimeKind.Unspecified)]
        public async Task The_kind_of_a_DateTime_is_ignored_not_converted(DateTimeKind kind)
        {
            //The value is written as the wall clock it carries, whatever its Kind says, and comes
            //back Unspecified. A Local value is not moved to UTC: convert it before writing.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<MyTemporalRow>().CreateTable(TestContext.Current.CancellationToken);

            await session.Table<MyTemporalRow>().Insert(new MyTemporalRow { Id = "r", At = new DateTime(2026, 11, 24, 8, 0, 0, kind), Moment = DateTimeOffset.UnixEpoch }, TestContext.Current.CancellationToken);

            Assert.Equal("2026-11-24 08:00:00.000000", await Raw(connection, "SELECT CAST(`At` AS CHAR) FROM `My_Temporal`"));
            Assert.Equal(DateTimeKind.Unspecified, (await session.Table<MyTemporalRow>().QueryKey("r", TestContext.Current.CancellationToken))!.At.Kind);
        }

        #endregion

        #region Collation

        [Fact]
        public async Task The_default_collation_is_accent_and_case_insensitive()
        {
            //MySQL 8's default is utf8mb4_0900_ai_ci. SQL Server's usual default is case-insensitive
            //but accent-sensitive.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<MyKeyedRow>().CreateTable(TestContext.Current.CancellationToken);

            Assert.Equal("utf8mb4_0900_ai_ci", await Raw(connection,
                "SELECT COLLATION_NAME FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'My_Keyed' AND COLUMN_NAME = 'Code'"));
        }

        [Fact]
        public async Task String_keys_that_differ_only_by_accent_or_case_collide()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<MyKeyedRow>().CreateTable(TestContext.Current.CancellationToken);
            await session.Table<MyKeyedRow>().Insert(new MyKeyedRow { Code = "Renée", Label = "accented" }, TestContext.Current.CancellationToken);

            var ex = await Assert.ThrowsAsync<MySqlException>(() => session.Table<MyKeyedRow>().Insert(new MyKeyedRow { Code = "RENEE", Label = "plain" }, TestContext.Current.CancellationToken));

            Assert.Equal(MySqlErrorCode.DuplicateKeyEntry, ex.ErrorCode);
        }

        [Theory]
        [InlineData("RENEE")]
        [InlineData("renee")]
        [InlineData("Renée")]
        public async Task A_lookup_by_key_matches_whatever_the_case_or_accent(string lookup)
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<MyKeyedRow>().CreateTable(TestContext.Current.CancellationToken);
            await session.Table<MyKeyedRow>().Insert(new MyKeyedRow { Code = "Renée", Label = "accented" }, TestContext.Current.CancellationToken);

            Assert.Equal("accented", (await session.Table<MyKeyedRow>().QueryKey(lookup, TestContext.Current.CancellationToken))!.Label);
            Assert.Equal("accented", Assert.Single(await session.Table<MyKeyedRow>().QueryKeys([lookup], TestContext.Current.CancellationToken)).Label);
        }

        [Fact]
        public async Task A_query_by_example_matches_whatever_the_case_or_accent()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<MyKeyedRow>().CreateTable(TestContext.Current.CancellationToken);
            await session.Table<MyKeyedRow>().Insert(new MyKeyedRow { Code = "a", Label = "Ça va" }, TestContext.Current.CancellationToken);

            var found = await session.Table<MyKeyedRow>().Query(new { Label = "CA VA" }, TestContext.Current.CancellationToken);

            Assert.Equal("a", Assert.Single(found).Code);
        }

        #endregion

        #region Size limits

        [Fact]
        public async Task Two_varchar_columns_over_the_65535_byte_row_limit_are_refused_when_the_table_is_created()
        {
            //varchar(n) counts n * 4 bytes in utf8mb4 against a row limit of 65,535 bytes. SQL Server
            //has no such limit on varchar(n), so a model that works there can fail here, at
            //CreateTable. Two varchar(10000) columns are 80,000 bytes.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            var ex = await Assert.ThrowsAsync<MySqlException>(() => session.Table<MyTooWideRow>().CreateTable(TestContext.Current.CancellationToken));

            Assert.Equal(MySqlErrorCode.TooBigRowSize, ex.ErrorCode);
            Assert.False(await session.Table<MyTooWideRow>().TableExists(TestContext.Current.CancellationToken));
        }

        [Fact]
        public async Task A_single_varchar_over_16383_characters_is_refused_when_the_table_is_created()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            var ex = await Assert.ThrowsAsync<MySqlException>(() => session.Table<MyTooLongColumnRow>().CreateTable(TestContext.Current.CancellationToken));

            Assert.Equal(MySqlErrorCode.TooBigFieldLength, ex.ErrorCode);
        }

        [Fact]
        public async Task Unbounded_strings_are_longtext_and_do_not_count_against_the_row_limit()
        {
            //A string with no Length is longtext, which the row stores out of line (about nine bytes
            //each). That is how a model avoids the limit above, and why the library does not map an
            //unbounded string to a large varchar.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<MyUnboundedRow>().CreateTable(TestContext.Current.CancellationToken);
            var big = new string('é', 1_000_000);

            await session.Table<MyUnboundedRow>().Insert(new MyUnboundedRow { Id = "r", First = big, Second = big, Third = big, Fourth = big }, TestContext.Current.CancellationToken);

            var read = await session.Table<MyUnboundedRow>().QueryKey("r", TestContext.Current.CancellationToken);
            Assert.Equal(big, read!.Fourth);
            Assert.Equal("longtext", await Raw(connection,
                "SELECT DATA_TYPE FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'My_Unbounded' AND COLUMN_NAME = 'First'"));
        }

        [Theory]
        [InlineData("insert")]
        [InlineData("batched")]
        public async Task A_value_too_long_for_its_varchar_is_refused_under_the_default_strict_mode(string how)
        {
            //STRICT_TRANS_TABLES is on by default (and in the test server): the server rejects the row,
            //it does not cut the value to fit.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<MyShortRow>().CreateTable(TestContext.Current.CancellationToken);

            var ex = await Assert.ThrowsAsync<MySqlException>(() => Write(how, new MyShortRow { Id = "r", Label = "toolong" }));

            Assert.Equal(MySqlErrorCode.DataTooLong, ex.ErrorCode);
            Assert.Empty(await session.Table<MyShortRow>().Query(TestContext.Current.CancellationToken));
        }

        [Fact]
        public async Task A_value_too_long_for_its_varchar_is_refused_by_the_bulk_copy_too_though_the_server_would_truncate_it()
        {
            //LOAD DATA LOCAL INFILE implies IGNORE: the server cuts the value to five characters and
            //raises a warning, where an INSERT fails. MySqlBulkCopy does not look at the warning;
            //the provider does, and refuses (and rolls back), so that all three paths agree.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<MyShortRow>().CreateTable(TestContext.Current.CancellationToken);

            var ex = await Assert.ThrowsAsync<Exceptions.DatabaseException>(() => Write("bulkcopy", new MyShortRow { Id = "r", Label = "toolong" }));

            Assert.Contains("Data truncated for column 'Label'", ex.Message, StringComparison.Ordinal);
            Assert.Empty(await session.Table<MyShortRow>().Query(TestContext.Current.CancellationToken));
        }

        #endregion

        #region Bulk insert

        private async Task<DbConnection> OpenFor(string how) => how == "bulkcopy" ? await fixture.BulkCopy.OpenAsync() : await fixture.OpenAsync();

        private static MyBatchRow[] Rows(int count, params (int position, string id)[] overrides)
        {
            var rows = Enumerable.Range(0, count).Select(i => new MyBatchRow { Id = $"id-{i}", Position = i }).ToArray();
            foreach (var (position, id) in overrides)
                rows[position].Id = id;
            return rows;
        }

        [Theory]
        [InlineData("batched")]
        [InlineData("bulkcopy")]
        public async Task A_duplicate_key_fails_the_whole_bulk_insert_and_nothing_is_stored(string how)
        {
            //Batched: the failing statement is refused whole and the provider's own transaction rolls
            //back the statements before it. Bulk copy: LOAD DATA LOCAL skips the duplicate (IGNORE),
            //MySqlBulkCopy notices the row count and throws, and the same rollback removes the rows the
            //load did keep. Both end where SqlBulkCopy does: nothing is stored.
            await using var connection = await OpenFor(how);
            var session = fixture.Database.Use(connection);
            await session.Table<MyBatchRow>().CreateTable(TestContext.Current.CancellationToken);

            await Assert.ThrowsAnyAsync<Exception>(() => session.Table<MyBatchRow>().BulkInsert(Rows(2500, (2100, "id-5")), TestContext.Current.CancellationToken));

            Assert.Empty(await session.Table<MyBatchRow>().Query(TestContext.Current.CancellationToken));
        }

        [Theory]
        [InlineData("batched")]
        [InlineData("bulkcopy")]
        public async Task With_a_caller_transaction_a_failed_bulk_insert_leaves_the_rollback_to_the_caller(string how)
        {
            await using var connection = await OpenFor(how);
            var session = fixture.Database.Use(connection);
            await session.Table<MyBatchRow>().CreateTable(TestContext.Current.CancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);

            await Assert.ThrowsAnyAsync<Exception>(() => fixture.Database.Use(connection, transaction).Table<MyBatchRow>().BulkInsert(Rows(2500, (2100, "id-5")), CancellationToken.None));

            var stored = (await fixture.Database.Use(connection, transaction).Table<MyBatchRow>().Query(null, CancellationToken.None)).Count;
            //Batched: the two full statements before the failing one stay (2 x 1000). Bulk copy: every
            //row but the duplicate was loaded.
            Assert.Equal(how == "batched" ? 2000 : 2499, stored);

            await transaction.RollbackAsync(TestContext.Current.CancellationToken);
            Assert.Empty(await session.Table<MyBatchRow>().Query(TestContext.Current.CancellationToken));
        }

        [Theory]
        [InlineData("batched", true)]
        [InlineData("batched", false)]
        [InlineData("bulkcopy", true)]
        [InlineData("bulkcopy", false)]
        public async Task With_a_caller_transaction_a_bulk_insert_stays_until_the_caller_decides(string how, bool commit)
        {
            await using var connection = await OpenFor(how);
            var session = fixture.Database.Use(connection);
            await session.Table<MyBatchRow>().CreateTable(TestContext.Current.CancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);

            await fixture.Database.Use(connection, transaction).Table<MyBatchRow>().BulkInsert(Rows(25), CancellationToken.None);

            //Inside the caller's transaction the rows are visible, and the provider has not committed them.
            Assert.Equal(25, (await fixture.Database.Use(connection, transaction).Table<MyBatchRow>().Query(null, CancellationToken.None)).Count);
            if (commit)
                await transaction.CommitAsync(TestContext.Current.CancellationToken);
            else
                await transaction.RollbackAsync(TestContext.Current.CancellationToken);
            Assert.Equal(commit ? 25 : 0, (await session.Table<MyBatchRow>().Query(TestContext.Current.CancellationToken)).Count);
        }

        [Fact]
        public async Task A_property_of_a_type_with_no_column_mapping_is_refused_when_the_table_is_created()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            var ex = await Assert.ThrowsAsync<Exceptions.DatabaseException>(() => session.Table<MyUnmappedRow>().CreateTable(TestContext.Current.CancellationToken));

            Assert.Contains("No column type for 'Int32[]' on 'Tags'", ex.Message, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("batched")]
        [InlineData("bulkcopy")]
        public async Task An_empty_bulk_insert_writes_nothing_and_does_not_fail(string how)
        {
            await using var connection = await OpenFor(how);
            var session = fixture.Database.Use(connection);
            await session.Table<MyBatchRow>().CreateTable(TestContext.Current.CancellationToken);

            await session.Table<MyBatchRow>().BulkInsert(Array.Empty<MyBatchRow>(), TestContext.Current.CancellationToken);

            Assert.Empty(await session.Table<MyBatchRow>().Query(TestContext.Current.CancellationToken));
        }

        #endregion


        #region Range

        [Theory]
        [MemberData(nameof(Writes))]
        public async Task Dates_below_the_documented_year_1000_minimum_are_stored_and_read_back_on_8_4(string how)
        {
            //MySQL documents 1000-01-01 as the first supported datetime and date, and warns that
            //earlier values may work but are not guaranteed. On the 8.4 server the suite runs
            //against, year 1 (DateTime.MinValue) and 999-12-31 round-trip through all three paths,
            //so the provider adds no clamp. Do not rely on it across servers: stay at 1000 or later.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<MyTemporalRow>().CreateTable(TestContext.Current.CancellationToken);
            var first = DateTime.MinValue;

            await Write(how, new MyTemporalRow { Id = "r", At = first, Moment = new DateTimeOffset(first, TimeSpan.Zero), Day = DateOnly.MinValue });

            var read = await session.Table<MyTemporalRow>().QueryKey("r", TestContext.Current.CancellationToken);
            Assert.Equal(first, read!.At);
            Assert.Equal(first, read.Moment.UtcDateTime);
            Assert.Equal(DateOnly.MinValue, read.Day);
            Assert.Equal("0001-01-01 00:00:00.000000", await Raw(connection, "SELECT CAST(`At` AS CHAR) FROM `My_Temporal`"));
        }

        [Theory]
        [MemberData(nameof(Writes))]
        public async Task The_last_representable_instant_keeps_six_digits_of_its_seventh_truncated(string how)
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<MyTemporalRow>().CreateTable(TestContext.Current.CancellationToken);

            await Write(how, new MyTemporalRow { Id = "r", At = DateTime.MaxValue, Moment = DateTimeOffset.MaxValue, Day = DateOnly.MaxValue });

            Assert.Equal("9999-12-31 23:59:59.999999", await Raw(connection, "SELECT CAST(`At` AS CHAR) FROM `My_Temporal`"));
            Assert.Equal(DateOnly.MaxValue, (await session.Table<MyTemporalRow>().QueryKey("r", TestContext.Current.CancellationToken))!.Day);
        }

        #endregion
    }
}
