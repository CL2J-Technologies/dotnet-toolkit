using System.Data.Common;
using cl2j.Database.Databases;
using cl2j.Database.Exceptions;
using cl2j.Database.IntegrationTests;
using Npgsql;
using Xunit;

namespace cl2j.Database.PostgreSql.IntegrationTests
{
    /// <summary>
    ///     Behaviour that belongs to PostgreSQL and Npgsql, or that the shared suite cannot reach:
    ///     jsonb, timestamp handling, identity retrieval, the COPY writer and identifier quoting.
    /// </summary>
    [Collection(PostgreSqlGroup.Name)]
    public class PostgreSqlSpecificTests(PostgreSqlFixture fixture) : IAsyncLifetime
    {
        private static readonly TestTable[] Tables =
        [
            TestTable.Of<PgJsonRow>(), TestTable.Of<PgMomentRow>(), TestTable.Of<PgShortRow>(), TestTable.Of<PgIntKeyRow>(),
            TestTable.Of<PgLongKeyRow>(), TestTable.Of<PgGuidKeyRow>(), TestTable.Of<PgCopyRow>(), TestTable.Of<PgOddRow>(), TestTable.Of<PgArrayRow>(), TestTable.Of<PgTextJsonRow>()
        ];

        public async ValueTask InitializeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await DropAll(connection);
            foreach (var table in Tables.Where(t => t.RowType != typeof(PgOddRow) && t.RowType != typeof(PgArrayRow)))
                await table.Create(session, CancellationToken.None);
        }

        public async ValueTask DisposeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            await DropAll(connection);
            GC.SuppressFinalize(this);
        }

        private async Task DropAll(DbConnection connection)
        {
            var session = fixture.Database.Use(connection);
            foreach (var table in Tables)
                await table.DropIfExists(session, CancellationToken.None);
            await session.Execute("DROP SCHEMA IF EXISTS pgother CASCADE");
        }

        private static async Task<object?> Scalar(DbConnection connection, string sql, DbTransaction? transaction = null)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Transaction = transaction;
            return await command.ExecuteScalarAsync();
        }

        private static async Task<long> Count(DbConnection connection, string table, DbTransaction? transaction = null)
            => (long)(await Scalar(connection, $"SELECT count(*) FROM \"{table}\"", transaction))!;

        private static async Task<string?> ColumnType(DbConnection connection, string table, string column)
            => (string?)await Scalar(connection, $"SELECT data_type FROM information_schema.columns WHERE table_name = '{table}' AND column_name = '{column}' AND table_schema = current_schema()");

        private static List<PgShortRow> ShortRows(int count, string prefix = "id")
            => Enumerable.Range(0, count).Select(i => new PgShortRow { Id = $"{prefix}{i}", Code = "abc" }).ToList();

        #region jsonb

        [Fact]
        public async Task Json_is_a_jsonb_column_unless_a_length_makes_it_a_varchar()
        {
            await using var connection = await fixture.OpenAsync();

            Assert.Equal("jsonb", await ColumnType(connection, "PgJson", "Details"));
            Assert.Equal("character varying", await ColumnType(connection, "PgJson", "Capped"));
        }

        [Fact]
        public async Task A_json_value_is_stored_as_a_jsonb_object_and_round_trips()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var id = await session.Table<PgJsonRow>().NewKey(TestContext.Current.CancellationToken);

            await session.Table<PgJsonRow>().Insert(new PgJsonRow
            {
                Id = id,
                Details = new PgDocument { Kind = "k", Values = [3, 1, 2] },
                Capped = new PgDocument { Kind = "c", Values = [7] }
            }, TestContext.Current.CancellationToken);

            Assert.Equal("object", await Scalar(connection, $"SELECT jsonb_typeof(\"Details\") FROM \"PgJson\" WHERE \"Id\" = '{id}'"));
            var read = await session.Table<PgJsonRow>().QueryKey(id, TestContext.Current.CancellationToken);
            Assert.Equal([3, 1, 2], read!.Details!.Values);
            Assert.Equal("c", read.Capped!.Kind);
        }

        [Fact]
        public async Task A_json_value_can_be_updated()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var row = new PgJsonRow { Id = await session.Table<PgJsonRow>().NewKey(TestContext.Current.CancellationToken), Details = new PgDocument { Kind = "a" } };
            await session.Table<PgJsonRow>().Insert(row, TestContext.Current.CancellationToken);

            row.Details = new PgDocument { Kind = "b", Values = [9] };
            await session.Table<PgJsonRow>().Update(row, TestContext.Current.CancellationToken);

            var read = await session.Table<PgJsonRow>().QueryKey(row.Id, TestContext.Current.CancellationToken);
            Assert.Equal("b", read!.Details!.Kind);
            Assert.Equal([9], read.Details.Values);
        }

        [Fact]
        public async Task A_null_json_value_reads_back_as_null_whichever_way_it_was_written()
        {
            //Pinned as the core behaves: Insert writes the text 'null' (a jsonb null), COPY writes a
            //SQL NULL. Both read back as null.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var inserted = await session.Table<PgJsonRow>().NewKey(TestContext.Current.CancellationToken);
            var copied = await session.Table<PgJsonRow>().NewKey(TestContext.Current.CancellationToken);

            await session.Table<PgJsonRow>().Insert(new PgJsonRow { Id = inserted, Details = null }, TestContext.Current.CancellationToken);
            await session.Table<PgJsonRow>().BulkInsert([new PgJsonRow { Id = copied, Details = null }], TestContext.Current.CancellationToken);

            Assert.Equal("null", await Scalar(connection, $"SELECT jsonb_typeof(\"Details\") FROM \"PgJson\" WHERE \"Id\" = '{inserted}'"));
            Assert.Equal(1L, await Scalar(connection, $"SELECT count(*) FROM \"PgJson\" WHERE \"Id\" = '{copied}' AND \"Details\" IS NULL"));
            Assert.Null((await session.Table<PgJsonRow>().QueryKey(inserted, TestContext.Current.CancellationToken))!.Details);
            Assert.Null((await session.Table<PgJsonRow>().QueryKey(copied, TestContext.Current.CancellationToken))!.Details);
        }

        [Fact]
        public async Task A_json_value_goes_through_copy()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var row = new PgJsonRow
            {
                Id = await session.Table<PgJsonRow>().NewKey(TestContext.Current.CancellationToken),
                Details = new PgDocument { Kind = "bulk", Values = [1, 2] },
                Capped = new PgDocument { Kind = "capped" }
            };

            await session.Table<PgJsonRow>().BulkInsert([row], TestContext.Current.CancellationToken);

            Assert.Equal("object", await Scalar(connection, $"SELECT jsonb_typeof(\"Details\") FROM \"PgJson\" WHERE \"Id\" = '{row.Id}'"));
            var read = await session.Table<PgJsonRow>().QueryKey(row.Id, TestContext.Current.CancellationToken);
            Assert.Equal([1, 2], read!.Details!.Values);
            Assert.Equal("capped", read.Capped!.Kind);
        }

        #endregion jsonb

        #region timestamps

        [Fact]
        public async Task A_DateTimeOffset_with_an_offset_is_stored_as_the_same_instant()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var moment = new DateTimeOffset(2026, 11, 24, 13, 0, 0, TimeSpan.FromHours(5));
            var row = new PgMomentRow { Id = await session.Table<PgMomentRow>().NewKey(TestContext.Current.CancellationToken), Moment = moment };

            await session.Table<PgMomentRow>().Insert(row, TestContext.Current.CancellationToken);
            Assert.Equal(moment, (await session.Table<PgMomentRow>().QueryKey(row.Id, TestContext.Current.CancellationToken))!.Moment);

            var later = moment.AddHours(2);
            row.Moment = later;
            await session.Table<PgMomentRow>().Update(row, TestContext.Current.CancellationToken);
            Assert.Equal(later, (await session.Table<PgMomentRow>().QueryKey(row.Id, TestContext.Current.CancellationToken))!.Moment);

            Assert.Equal(row.Id, Assert.Single(await session.Table<PgMomentRow>().Query(new { Moment = later }, TestContext.Current.CancellationToken)).Id);
        }

        [Fact]
        public async Task A_DateTimeOffset_with_an_offset_goes_through_copy()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var moment = new DateTimeOffset(2026, 11, 24, 13, 0, 0, TimeSpan.FromHours(-8));
            var row = new PgMomentRow { Id = await session.Table<PgMomentRow>().NewKey(TestContext.Current.CancellationToken), Moment = moment };

            await session.Table<PgMomentRow>().BulkInsert([row], TestContext.Current.CancellationToken);

            Assert.Equal(moment, (await session.Table<PgMomentRow>().QueryKey(row.Id, TestContext.Current.CancellationToken))!.Moment);
        }

        [Theory]
        [InlineData(DateTimeKind.Utc)]
        [InlineData(DateTimeKind.Local)]
        [InlineData(DateTimeKind.Unspecified)]
        public async Task A_DateTime_of_any_kind_is_stored_as_written_and_read_back_unspecified(DateTimeKind kind)
        {
            //timestamp holds no zone, and Npgsql refuses a Utc value for it: the provider strips the
            //kind and keeps the ticks, whichever of insert, update or COPY wrote them.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var at = new DateTime(2026, 11, 24, 13, 14, 15, 123, kind);
            var row = new PgMomentRow { Id = await session.Table<PgMomentRow>().NewKey(TestContext.Current.CancellationToken), Stamp = at };

            await session.Table<PgMomentRow>().Insert(row, TestContext.Current.CancellationToken);
            var read = await session.Table<PgMomentRow>().QueryKey(row.Id, TestContext.Current.CancellationToken);
            Assert.Equal(DateTimeKind.Unspecified, read!.Stamp.Kind);
            Assert.Equal(at.Ticks, read.Stamp.Ticks);

            var later = at.AddMinutes(5);
            row.Stamp = later;
            await session.Table<PgMomentRow>().Update(row, TestContext.Current.CancellationToken);
            Assert.Equal(later.Ticks, (await session.Table<PgMomentRow>().QueryKey(row.Id, TestContext.Current.CancellationToken))!.Stamp.Ticks);

            var bulk = new PgMomentRow { Id = await session.Table<PgMomentRow>().NewKey(TestContext.Current.CancellationToken), Stamp = at };
            await session.Table<PgMomentRow>().BulkInsert([bulk], TestContext.Current.CancellationToken);
            Assert.Equal(at.Ticks, (await session.Table<PgMomentRow>().QueryKey(bulk.Id, TestContext.Current.CancellationToken))!.Stamp.Ticks);
        }

        #endregion timestamps

        #region identity and keys

        [Fact]
        public async Task Insert_returns_an_int_for_an_int_identity()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            var first = await session.Table<PgIntKeyRow>().Insert(new PgIntKeyRow { Label = "a" }, CancellationToken.None);
            var second = await session.Table<PgIntKeyRow>().Insert(new PgIntKeyRow { Label = "b" }, CancellationToken.None);

            Assert.Equal(1, Assert.IsType<int>(first));
            Assert.Equal(2, Assert.IsType<int>(second));
        }

        [Fact]
        public async Task Insert_returns_a_long_for_a_bigint_identity_past_the_int_range()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Execute("ALTER TABLE \"PgLongKey\" ALTER COLUMN \"Id\" RESTART WITH 3000000000", null, TestContext.Current.CancellationToken);

            var id = await session.Table<PgLongKeyRow>().Insert(new PgLongKeyRow { Label = "big" }, CancellationToken.None);

            Assert.Equal(3_000_000_000L, Assert.IsType<long>(id));
            Assert.Equal("big", (await session.Table<PgLongKeyRow>().QueryKey(3_000_000_000L, TestContext.Current.CancellationToken))!.Label);
        }

        [Fact]
        public async Task An_identity_is_BY_DEFAULT_so_a_row_can_be_seeded_with_its_own_key()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            await session.Execute("INSERT INTO \"PgIntKey\" (\"Id\", \"Label\") VALUES (500, 'seeded')", null, TestContext.Current.CancellationToken);
            var generated = await session.Table<PgIntKeyRow>().Insert<int>(new PgIntKeyRow { Label = "next" }, TestContext.Current.CancellationToken);

            Assert.Equal("seeded", (await session.Table<PgIntKeyRow>().QueryKey(500, TestContext.Current.CancellationToken))!.Label);
            Assert.NotEqual(500, generated);
        }

        [Fact]
        public async Task A_Guid_key_is_a_uuid_the_server_generates()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            Assert.Equal("uuid", await ColumnType(connection, "PgGuidKey", "Id"));

            await session.Table<PgGuidKeyRow>().Insert(new PgGuidKeyRow { Label = "one" }, TestContext.Current.CancellationToken);
            await session.Table<PgGuidKeyRow>().Insert(new PgGuidKeyRow { Label = "two" }, TestContext.Current.CancellationToken);

            var rows = await session.Table<PgGuidKeyRow>().Query(TestContext.Current.CancellationToken);
            Assert.Equal(2, rows.Count);
            Assert.All(rows, r => Assert.NotEqual(Guid.Empty, r.Id));
            Assert.NotEqual(rows[0].Id, rows[1].Id);
        }

        [Fact]
        public async Task Four_and_a_half_thousand_int_keys_are_read_in_batches()
        {
            //Above the 2,000 a statement is allowed to carry, so the read splits into three.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Execute("INSERT INTO \"PgIntKey\" (\"Label\") SELECT 'x' FROM generate_series(1, 4500)", null, TestContext.Current.CancellationToken);
            var keys = (await session.Table<PgIntKeyRow>().Query(TestContext.Current.CancellationToken)).Select(r => (object)r.Id).ToList();

            var rows = await session.Table<PgIntKeyRow>().QueryKeys(keys, TestContext.Current.CancellationToken);

            Assert.Equal(4500, keys.Count);
            Assert.Equal(4500, rows.Count);
        }

        [Fact]
        public async Task Four_and_a_half_thousand_uuid_keys_are_read_in_batches()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Execute("INSERT INTO \"PgGuidKey\" (\"Label\") SELECT 'x' FROM generate_series(1, 4500)", null, TestContext.Current.CancellationToken);
            var keys = (await session.Table<PgGuidKeyRow>().Query(TestContext.Current.CancellationToken)).Select(r => (object)r.Id).ToList();

            var rows = await session.Table<PgGuidKeyRow>().QueryKeys(keys, TestContext.Current.CancellationToken);

            Assert.Equal(4500, keys.Count);
            Assert.Equal(4500, rows.Count);
        }

        #endregion identity and keys

        #region COPY

        [Fact]
        public async Task A_bulk_insert_of_ten_thousand_rows_arrives_complete()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            await session.Table<PgShortRow>().BulkInsert(ShortRows(10_000), TestContext.Current.CancellationToken);

            Assert.Equal(10_000L, await Count(connection, "PgShort"));
        }

        [Fact]
        public async Task A_duplicate_key_inside_the_batch_writes_nothing()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var rows = ShortRows(50);
            rows.Add(new PgShortRow { Id = "id3", Code = "dup" });

            var failure = await Assert.ThrowsAsync<PostgresException>(() => session.Table<PgShortRow>().BulkInsert(rows, TestContext.Current.CancellationToken));

            Assert.Equal("23505", failure.SqlState);
            Assert.Equal(0L, await Count(connection, "PgShort"));
        }

        [Fact]
        public async Task A_duplicate_of_an_existing_row_writes_nothing_of_the_batch()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<PgShortRow>().Insert(new PgShortRow { Id = "existing", Code = "old" }, TestContext.Current.CancellationToken);
            var rows = ShortRows(20);
            rows.Insert(10, new PgShortRow { Id = "existing", Code = "new" });

            await Assert.ThrowsAsync<PostgresException>(() => session.Table<PgShortRow>().BulkInsert(rows, TestContext.Current.CancellationToken));

            Assert.Equal(1L, await Count(connection, "PgShort"));
            Assert.Equal("old", (await session.Table<PgShortRow>().QueryKey("existing", TestContext.Current.CancellationToken))!.Code);
        }

        [Fact]
        public async Task A_value_too_long_in_the_last_row_writes_nothing_of_the_batch()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var rows = ShortRows(1000);
            rows.Add(new PgShortRow { Id = "last", Code = "123456" });

            var failure = await Assert.ThrowsAsync<PostgresException>(() => session.Table<PgShortRow>().BulkInsert(rows, TestContext.Current.CancellationToken));

            Assert.Equal("22001", failure.SqlState);
            Assert.Equal(0L, await Count(connection, "PgShort"));
        }

        [Fact]
        public async Task A_failed_copy_leaves_the_connection_usable()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var rows = ShortRows(5);
            rows.Add(new PgShortRow { Id = "id1", Code = "dup" });

            await Assert.ThrowsAsync<PostgresException>(() => session.Table<PgShortRow>().BulkInsert(rows, TestContext.Current.CancellationToken));
            await session.Table<PgShortRow>().BulkInsert(ShortRows(5, "again"), TestContext.Current.CancellationToken);

            Assert.Equal(5L, await Count(connection, "PgShort"));
        }

        [Fact]
        public async Task A_copy_in_a_transaction_is_rolled_back_with_it()
        {
            await using var connection = await fixture.OpenAsync();
            await using (var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken))
            {
                await fixture.Database.Use(connection, transaction).Table<PgShortRow>().BulkInsert(ShortRows(100), CancellationToken.None);
                Assert.Equal(100L, await Count(connection, "PgShort", transaction));

                await transaction.RollbackAsync(TestContext.Current.CancellationToken);
            }

            Assert.Equal(0L, await Count(connection, "PgShort"));
        }

        [Fact]
        public async Task A_copy_in_a_transaction_is_kept_when_it_commits()
        {
            await using var connection = await fixture.OpenAsync();
            await using (var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken))
            {
                await fixture.Database.Use(connection, transaction).Table<PgShortRow>().BulkInsert(ShortRows(100), CancellationToken.None);
                //Invisible to another connection until the commit.
                await using var other = await fixture.OpenAsync();
                Assert.Equal(0L, await Count(other, "PgShort"));

                await transaction.CommitAsync(TestContext.Current.CancellationToken);
            }

            Assert.Equal(100L, await Count(connection, "PgShort"));
        }

        [Fact]
        public async Task A_copy_that_fails_inside_a_transaction_leaves_the_earlier_work_of_the_transaction_alone()
        {
            await using var connection = await fixture.OpenAsync();
            await using var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
            await fixture.Database.Use(connection, transaction).Table<PgShortRow>().Insert(new PgShortRow { Id = "before", Code = "ok" }, CancellationToken.None);
            await fixture.Database.Use(connection, transaction).Execute("SAVEPOINT s", null, CancellationToken.None);

            var rows = ShortRows(5);
            rows.Add(new PgShortRow { Id = "id2", Code = "dup" });
            await Assert.ThrowsAsync<PostgresException>(() => fixture.Database.Use(connection, transaction).Table<PgShortRow>().BulkInsert(rows, CancellationToken.None));
            await fixture.Database.Use(connection, transaction).Execute("ROLLBACK TO SAVEPOINT s", null, CancellationToken.None);

            Assert.Equal(1L, await Count(connection, "PgShort", transaction));
            await transaction.CommitAsync(TestContext.Current.CancellationToken);
        }

        [Theory]
        [InlineData("insert")]
        [InlineData("copy")]
        public async Task A_json_document_in_a_text_column_is_written_as_text_not_typed_as_json(string how)
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var row = new PgTextJsonRow { Id = "t", Details = new PgDocument { Kind = "k", Values = [1, 2] } };

            if (how == "insert")
                await session.Table<PgTextJsonRow>().Insert(row, TestContext.Current.CancellationToken);
            else
                await session.Table<PgTextJsonRow>().BulkInsert([row], TestContext.Current.CancellationToken);

            Assert.Equal("text", await ColumnType(connection, "Pg_TextJson", "Details"));
            var stored = (string?)await Scalar(connection, "SELECT \"Details\" FROM \"Pg_TextJson\" WHERE \"Id\" = 't'");
            Assert.Contains("\"Kind\":\"k\"", stored, StringComparison.Ordinal);
            Assert.Equal("k", (await session.Table<PgTextJsonRow>().QueryKey("t", TestContext.Current.CancellationToken))!.Details!.Kind);
        }

        [Fact]
        public async Task A_column_type_nobody_mapped_is_left_to_Npgsql_by_the_copy_writer()
        {
            //The library will not create this column (see the next test), so the table is made by hand.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Execute("CREATE TABLE \"Pg_Array\" (\"Id\" varchar(50) PRIMARY KEY, \"Tags\" integer[] NOT NULL)", null, TestContext.Current.CancellationToken);

            await session.Table<PgArrayRow>().BulkInsert([new PgArrayRow { Id = "a", Tags = [3, 1, 2] }], TestContext.Current.CancellationToken);

            Assert.Equal("{3,1,2}", await Scalar(connection, "SELECT \"Tags\"::text FROM \"Pg_Array\" WHERE \"Id\" = 'a'"));
        }

        [Fact]
        public async Task A_property_of_a_type_with_no_column_mapping_is_refused_when_the_table_is_created()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            var ex = await Assert.ThrowsAsync<DatabaseException>(() => session.Table<PgArrayRow>().CreateTable(TestContext.Current.CancellationToken));

            Assert.Contains("No column type for 'Int32[]' on 'Tags'", ex.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task A_cancelled_token_writes_nothing_and_leaves_the_connection_usable()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            using var cancelled = new CancellationTokenSource();
            await cancelled.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.Table<PgShortRow>().BulkInsert(ShortRows(100), cancelled.Token));

            Assert.Equal(0L, await Count(connection, "PgShort"));
            await session.Table<PgShortRow>().BulkInsert(ShortRows(3), TestContext.Current.CancellationToken);
            Assert.Equal(3L, await Count(connection, "PgShort"));
        }

        [Fact]
        public async Task An_empty_bulk_insert_does_not_reach_the_server()
        {
            //PgOddRow has no table: any statement sent for it would fail.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            await session.Table<PgOddRow>().BulkInsert(new List<PgOddRow>(), TestContext.Current.CancellationToken);
        }

        [Fact]
        public async Task A_direct_bulk_insert_of_the_builder_refuses_a_transaction_of_another_connection()
        {
            //A session refuses such a transaction before this: the builder, called directly, has to
            //refuse it itself, as binary COPY runs in the transaction of its connection.
            await using var connection = await fixture.OpenAsync();
            await using var other = await fixture.OpenAsync();
            await using var foreign = await other.BeginTransactionAsync(TestContext.Current.CancellationToken);

            await Assert.ThrowsAsync<DatabaseException>(
                () => fixture.CommandBuilder.BulkInsert(connection, ShortRows(2), new DatabaseOptions(), CancellationToken.None, foreign));

            Assert.Equal(0L, await Count(connection, "PgShort"));
        }

        [Fact]
        public async Task Every_column_kind_survives_copy_with_and_without_a_declared_type()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var row = new PgCopyRow
            {
                Id = await session.Table<PgCopyRow>().NewKey(TestContext.Current.CancellationToken),
                Label = "all",
                Details = new PgDocument { Kind = "d", Values = [1] },
                Stamp = new DateTime(2026, 11, 24, 13, 14, 15, 123, DateTimeKind.Utc),
                Moment = new DateTimeOffset(2026, 11, 24, 13, 14, 15, TimeSpan.FromHours(5)),
                DeclaredStamp = new DateTime(2026, 11, 24, 1, 2, 3, DateTimeKind.Local),
                DeclaredMoment = new DateTimeOffset(2026, 11, 24, 1, 2, 3, TimeSpan.FromHours(-3)),
                DeclaredJson = new PgDocument { Kind = "j", Values = [2] },
                DeclaredPlainJson = new PgDocument { Kind = "p", Values = [3] },
                Capped = new PgDocument { Kind = "c" }
            };

            await session.Table<PgCopyRow>().BulkInsert([row], TestContext.Current.CancellationToken);

            var read = await session.Table<PgCopyRow>().QueryKey(row.Id, TestContext.Current.CancellationToken);
            Assert.Equal("all", read!.Label);
            Assert.Equal([1], read.Details!.Values);
            Assert.Equal(row.Stamp.Ticks, read.Stamp.Ticks);
            Assert.Equal(row.Moment, read.Moment);
            Assert.Equal(row.DeclaredStamp.Ticks, read.DeclaredStamp.Ticks);
            Assert.Equal(row.DeclaredMoment, read.DeclaredMoment);
            Assert.Equal([2], read.DeclaredJson!.Values);
            Assert.Equal([3], read.DeclaredPlainJson!.Values);
            Assert.Equal("c", read.Capped!.Kind);
        }

        [Fact]
        public async Task A_utc_DateTime_in_a_column_with_a_declared_type_goes_through_copy()
        {
            //Written without a type, a Utc DateTime would be taken for a timestamptz.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var row = new PgCopyRow
            {
                Id = await session.Table<PgCopyRow>().NewKey(TestContext.Current.CancellationToken),
                DeclaredStamp = new DateTime(2026, 11, 24, 1, 2, 3, DateTimeKind.Utc)
            };

            await session.Table<PgCopyRow>().BulkInsert([row], TestContext.Current.CancellationToken);

            Assert.Equal(row.DeclaredStamp.Ticks, (await session.Table<PgCopyRow>().QueryKey(row.Id, TestContext.Current.CancellationToken))!.DeclaredStamp.Ticks);
        }

        #endregion COPY

        #region identifiers, comparisons and errors

        [Fact]
        public async Task A_name_left_unquoted_in_raw_sql_is_folded_to_lower_case_and_not_found()
        {
            //The DDL quotes every identifier, so the catalog holds "PgShort"; raw SQL written for SQL
            //Server or MySQL has to be rewritten with double quotes.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            var failure = await Assert.ThrowsAsync<PostgresException>(() => session.Execute("SELECT * FROM PgShort", null, TestContext.Current.CancellationToken));

            Assert.Equal("42P01", failure.SqlState);
            await session.Execute("SELECT * FROM \"PgShort\"", null, TestContext.Current.CancellationToken);
        }

        [Fact]
        public async Task A_reserved_word_and_a_double_quote_in_a_name_are_quoted()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<PgOddRow>().CreateTable(TestContext.Current.CancellationToken);
            var row = new PgOddRow { Id = await session.Table<PgOddRow>().NewKey(TestContext.Current.CancellationToken), Select = 7, MixedCase = "x" };

            await session.Table<PgOddRow>().Insert(row, TestContext.Current.CancellationToken);
            await session.Table<PgOddRow>().BulkInsert([new PgOddRow { Id = await session.Table<PgOddRow>().NewKey(TestContext.Current.CancellationToken), Select = 8 }], TestContext.Current.CancellationToken);
            row.Select = 9;
            await session.Table<PgOddRow>().Update(row, TestContext.Current.CancellationToken);

            Assert.True(await session.Table<PgOddRow>().TableExists(TestContext.Current.CancellationToken));
            Assert.Equal(2, (await session.Table<PgOddRow>().Query(TestContext.Current.CancellationToken)).Count);
            Assert.Equal(9, (await session.Table<PgOddRow>().QueryKey(row.Id, TestContext.Current.CancellationToken))!.Select);
            Assert.Equal(row.Id, Assert.Single(await session.Table<PgOddRow>().Query(new { @select = 9 }, TestContext.Current.CancellationToken)).Id);
        }

        [Fact]
        public async Task A_table_in_another_schema_is_created_found_and_dropped()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Execute("CREATE SCHEMA pgother", null, TestContext.Current.CancellationToken);
            Assert.False(await session.Table<PgSchemedRow>().TableExists(TestContext.Current.CancellationToken));

            await session.Table<PgSchemedRow>().CreateTable(TestContext.Current.CancellationToken);
            Assert.True(await session.Table<PgSchemedRow>().TableExists(TestContext.Current.CancellationToken));
            await session.Table<PgSchemedRow>().Insert(new PgSchemedRow { Id = await session.Table<PgSchemedRow>().NewKey(TestContext.Current.CancellationToken) }, TestContext.Current.CancellationToken);
            Assert.Single(await session.Table<PgSchemedRow>().Query(TestContext.Current.CancellationToken));

            await session.Table<PgSchemedRow>().DropTable(TestContext.Current.CancellationToken);
            Assert.False(await session.Table<PgSchemedRow>().TableExists(TestContext.Current.CancellationToken));
        }

        [Fact]
        public async Task Text_comparisons_are_case_and_accent_sensitive()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<PgShortRow>().Insert(new PgShortRow { Id = "a", Code = "x", Free = "Éclair" }, TestContext.Current.CancellationToken);

            Assert.Single(await session.Table<PgShortRow>().Query(new { Free = "Éclair" }, TestContext.Current.CancellationToken));
            Assert.Empty(await session.Table<PgShortRow>().Query(new { Free = "éclair" }, TestContext.Current.CancellationToken));
            Assert.Empty(await session.Table<PgShortRow>().Query(new { Free = "Eclair" }, TestContext.Current.CancellationToken));
        }

        [Fact]
        public async Task A_string_without_a_length_is_text()
        {
            await using var connection = await fixture.OpenAsync();

            Assert.Equal("text", await ColumnType(connection, "PgShort", "Free"));
            Assert.Equal("character varying", await ColumnType(connection, "PgShort", "Code"));
        }

        [Fact]
        public async Task A_value_longer_than_the_varchar_is_an_error_and_not_a_truncation()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            var failure = await Assert.ThrowsAsync<PostgresException>(() => session.Table<PgShortRow>().Insert(new PgShortRow { Id = "a", Code = "123456" }, TestContext.Current.CancellationToken));

            Assert.Equal("22001", failure.SqlState);
            Assert.Equal(0L, await Count(connection, "PgShort"));
        }

        #endregion identifiers, comparisons and errors
    }
}
