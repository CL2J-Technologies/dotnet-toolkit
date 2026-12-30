using System.Data.Common;
using System.Linq.Expressions;
using System.Text.RegularExpressions;
using cl2j.Database.DataAnnotations;
using cl2j.Database.IntegrationTests.DocumentationSamples.Pages.InsertUpdateDelete;
using cl2j.Database.Keys;
using Microsoft.Data.SqlClient;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>What only SQL Server does with <c>Upsert</c> and <c>InsertIfNotExists</c>.</summary>
    [Collection(SqlServerCollection.Name)]
    public class SqlServerUpsertTests(SqlServerFixture fixture) : IAsyncLifetime
    {
        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        private Databases.IDatabase Database => fixture.Database;

        public async ValueTask InitializeAsync()
        {
            await Drop();
            await Database.Table<UpsCoded>().CreateTable(Cancel);
            await Database.Table<UpsTwin>().CreateTable(Cancel);
            await Database.Table<UpsWatched>().CreateTable(Cancel);
            await Database.Table<UpsNamed>().CreateTable(Cancel);
            await Execute("CREATE UNIQUE INDEX [ux_UpsCoded_Code] ON [UpsCoded] ([Code])");
            await Execute("CREATE TABLE [UpsAudit] ([Id] int IDENTITY(1000,1) PRIMARY KEY, [Code] nvarchar(40) NULL)");
            await Execute("CREATE TRIGGER [tr_UpsWatched] ON [UpsWatched] AFTER INSERT, UPDATE AS INSERT INTO [UpsAudit] ([Code]) SELECT [Code] FROM inserted");
            await Execute("CREATE UNIQUE INDEX [ux_UpsWatched_Code] ON [UpsWatched] ([Code])");
        }

        public async ValueTask DisposeAsync()
        {
            await Drop();
            GC.SuppressFinalize(this);
        }

        private async Task Drop()
        {
            await Database.Table<UpsCoded>().DropTableIfExists(CancellationToken.None);
            await Database.Table<UpsTwin>().DropTableIfExists(CancellationToken.None);
            await Database.Table<UpsWatched>().DropTableIfExists(CancellationToken.None);
            await Database.Table<UpsNamed>().DropTableIfExists(CancellationToken.None);
            await Execute("DROP TABLE IF EXISTS [UpsAudit]");
        }

        private async Task Execute(string sql)
        {
            await using var connection = await fixture.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(CancellationToken.None);
        }

        [Fact]
        public async Task A_match_on_a_varchar_column_seeks_its_index()
        {
            var table = Database.Table<UpsCoded>();
            for (var i = 0; i < 200; i++)
                await table.Insert(new UpsCoded { Code = $"code-{i:D3}", Label = $"label {i}" }, Cancel);

            await using var connection = await fixture.OpenAsync();
            var session = Database.Use(connection);
            await ClearPlans(connection);

            await session.Table<UpsCoded>().Upsert(new UpsCoded { Code = "code-007", Label = "new" }, x => x.Code, cancellationToken: Cancel);
            await session.Table<UpsCoded>().InsertIfNotExists(new UpsCoded { Code = "code-008", Label = "new" }, x => x.Code, Cancel);

            await AssertSought(connection, "UpsCoded");
        }

        //A string key is compared twice, so that it is compared whole: it is still sought.
        [Fact]
        public async Task A_match_on_a_string_key_seeks_its_index()
        {
            var table = Database.Table<UpsNamed>();
            for (var i = 0; i < 200; i++)
                await table.Insert(new UpsNamed { Id = $"name-{i:D3}", Label = $"label {i}" }, Cancel);

            await using var connection = await fixture.OpenAsync();
            var session = Database.Use(connection);
            await ClearPlans(connection);

            await session.Table<UpsNamed>().Upsert(new UpsNamed { Id = "name-007", Label = "new" }, Cancel);
            await session.Table<UpsNamed>().InsertIfNotExists(new UpsNamed { Id = "name-008", Label = "new" }, Cancel);

            await AssertSought(connection, "UpsNamed");
        }

        //The sample of the documentation, run: its match seeks the index it creates.
        [Fact]
        public async Task The_sample_that_matches_a_unique_column_seeks_its_index()
        {
            await Database.Table<Subscriber>().DropTableIfExists(Cancel);
            try
            {
                await Samples.InsertUpdateDelete7(Database);
                await using var connection = await fixture.OpenAsync();
                var table = Database.Use(connection).Table<Subscriber>();
                await ClearPlans(connection);

                await table.Upsert(new Subscriber { Email = "grace@example.com", Name = "Grace" }, x => x.Email, cancellationToken: Cancel);
                await table.InsertIfNotExists(new Subscriber { Email = "alan@example.com", Name = "Alan" }, x => x.Email, Cancel);

                await AssertSought(connection, "Subscriber");
            }
            finally
            {
                await Database.Table<Subscriber>().DropTableIfExists(CancellationToken.None);
            }
        }

        internal static async Task ClearPlans(DbConnection connection)
        {
            await using var clear = connection.CreateCommand();
            clear.CommandText = "DBCC FREEPROCCACHE WITH NO_INFOMSGS";
            await clear.ExecuteNonQueryAsync(Cancel);
        }

        //The plans of the two statements sent for the table seek an index, and scan nothing.
        internal static async Task AssertSought(DbConnection connection, string table)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT CAST(qp.query_plan AS nvarchar(max))
                FROM sys.dm_exec_cached_plans cp
                CROSS APPLY sys.dm_exec_query_plan(cp.plan_handle) qp
                CROSS APPLY sys.dm_exec_sql_text(cp.plan_handle) st
                WHERE st.text LIKE '%{table}%'
                  AND st.text NOT LIKE '%dm_exec_cached_plans%'
                  AND qp.query_plan IS NOT NULL
                """;
            var operators = new List<string>();
            var plans = 0;
            await using (var reader = await command.ExecuteReaderAsync(Cancel))
            {
                while (await reader.ReadAsync(Cancel))
                {
                    plans++;
                    operators.AddRange(Regex.Matches(reader.GetString(0), "PhysicalOp=\"([^\"]+)\"").Select(m => m.Groups[1].Value));
                }
            }

            Assert.True(plans >= 2);
            Assert.Contains("Index Seek", operators.Select(o => o.Replace("Clustered ", string.Empty, StringComparison.Ordinal)));
            Assert.DoesNotContain(operators, o => o.EndsWith("Scan", StringComparison.Ordinal) && o != "Constant Scan");
        }

        //The key is compared whole: a value outside ASCII is sent as nvarchar, never cut to the code page.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task A_character_outside_the_code_page_never_matches_the_key_that_holds_a_question_mark(bool besideAnotherColumn)
        {
            var table = Database.Table<UpsNamed>();
            await table.Insert(new UpsNamed { Id = "a?", Label = "kept" }, Cancel);
            Expression<Func<UpsNamed, object?>>? match = besideAnotherColumn ? x => new { x.Id, x.Label } : null;
            var other = new UpsNamed { Id = "a中", Label = besideAnotherColumn ? "kept" : "new" };

            //The column cannot hold the character: the row it would add collides with the other one.
            await Assert.ThrowsAsync<SqlException>(() => table.Upsert(other, match, cancellationToken: Cancel));
            await Assert.ThrowsAsync<SqlException>(() => table.InsertIfNotExists(other, match, Cancel));

            var row = Assert.Single(await table.Query(Cancel));
            Assert.Equal(("a?", "kept"), (row.Id, row.Label));
        }

        [Fact]
        public async Task A_character_outside_the_code_page_never_matches_the_row_that_holds_a_question_mark()
        {
            var table = Database.Table<UpsCoded>();
            await table.Insert(new UpsCoded { Code = "a?", Label = "kept" }, Cancel);

            //The column cannot hold the character: the row it would add collides with the other one.
            await Assert.ThrowsAsync<SqlException>(() => table.Upsert(new UpsCoded { Code = "a中", Label = "new" }, x => x.Code, cancellationToken: Cancel));
            await Assert.ThrowsAsync<SqlException>(() => table.InsertIfNotExists(new UpsCoded { Code = "a中", Label = "new" }, x => x.Code, Cancel));

            var row = Assert.Single(await table.Query(Cancel));
            Assert.Equal(("a?", "kept"), (row.Code, row.Label));
        }

        [Fact]
        public async Task Two_rows_matching_fail_the_upsert_which_writes_nothing()
        {
            var table = Database.Table<UpsTwin>();
            await table.Insert(new UpsTwin { Code = "x", Label = "one" }, Cancel);
            await table.Insert(new UpsTwin { Code = "x", Label = "two" }, Cancel);

            var error = await Assert.ThrowsAsync<SqlException>(() => table.Upsert(new UpsTwin { Code = "x", Label = "new" }, x => x.Code, cancellationToken: Cancel));

            Assert.Contains("More than one row", error.Message, StringComparison.Ordinal);
            Assert.Equal(["one", "two"], (await table.Query(Cancel)).Select(r => r.Label).Order(StringComparer.Ordinal));
        }

        [Fact]
        public async Task Two_rows_matching_leave_the_transaction_of_the_caller_usable()
        {
            var table = Database.Table<UpsTwin>();
            await table.Insert(new UpsTwin { Code = "x", Label = "one" }, Cancel);
            await table.Insert(new UpsTwin { Code = "x", Label = "two" }, Cancel);

            await using (var session = await Database.BeginTransaction(cancellationToken: Cancel))
            {
                await Assert.ThrowsAsync<SqlException>(() => session.Table<UpsTwin>().Upsert(new UpsTwin { Code = "x", Label = "new" }, x => x.Code, cancellationToken: Cancel));
                await session.Table<UpsTwin>().Insert(new UpsTwin { Code = "y", Label = "after" }, Cancel);
                await session.Commit(Cancel);
            }

            Assert.Equal(["after", "one", "two"], (await table.Query(Cancel)).Select(r => r.Label).Order(StringComparer.Ordinal));
        }

        [Fact]
        public async Task A_trigger_that_writes_elsewhere_does_not_change_the_key_read_back()
        {
            var table = Database.Table<UpsWatched>();
            var added = new UpsWatched { Code = "a" };
            var upserted = new UpsWatched { Code = "a" };
            var inserted = new UpsWatched { Code = "b" };

            Assert.True(await table.InsertIfNotExists(added, x => x.Code, Cancel));
            await table.Upsert(upserted, x => x.Code, cancellationToken: Cancel);
            await table.Upsert(inserted, x => x.Code, cancellationToken: Cancel);

            var rows = (await table.Query(Cancel)).ToDictionary(r => r.Code, r => r.Id);
            Assert.Equal((rows["a"], rows["a"], rows["b"]), (added.Id, upserted.Id, inserted.Id));
            Assert.True(added.Id < 1000);
        }

        [Fact]
        public async Task XACT_ABORT_does_not_outlive_the_call()
        {
            await using var connection = await fixture.OpenAsync();
            var table = Database.Use(connection).Table<UpsTwin>();

            await table.Upsert(new UpsTwin { Code = "x" }, x => x.Code, cancellationToken: Cancel);
            Assert.Equal(0, await XactAbort(connection));

            await table.Insert(new UpsTwin { Code = "x" }, Cancel);
            await Assert.ThrowsAsync<SqlException>(() => table.Upsert(new UpsTwin { Code = "x" }, x => x.Code, cancellationToken: Cancel));

            Assert.Equal(0, await XactAbort(connection));
        }

        private static async Task<int> XactAbort(System.Data.Common.DbConnection connection)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT CASE WHEN @@OPTIONS & 16384 = 0 THEN 0 ELSE 1 END + @@TRANCOUNT * 10";
            return (int)(await command.ExecuteScalarAsync(Cancel))!;
        }
    }

    [Table("UpsCoded")]
    public sealed class UpsCoded
    {
        [Column(IsKey = true)]
        public int Id { get; set; }

        [Column(TypeName = "varchar(40)")]
        public string Code { get; set; } = string.Empty;

        [Column(Length = 60)]
        public string? Label { get; set; }
    }

    [Table("UpsNamed")]
    public sealed class UpsNamed
    {
        [Column(IsKey = true, KeySource = KeySource.Caller, Length = 40)]
        public string Id { get; set; } = string.Empty;

        [Column(Length = 60)]
        public string? Label { get; set; }
    }

    [Table("UpsTwins")]
    public sealed class UpsTwin
    {
        [Column(IsKey = true)]
        public int Id { get; set; }

        [Column(Length = 40)]
        public string Code { get; set; } = string.Empty;

        [Column(Length = 60)]
        public string? Label { get; set; }
    }

    [Table("UpsWatched")]
    public sealed class UpsWatched
    {
        [Column(IsKey = true)]
        public int Id { get; set; }

        [Column(Length = 40)]
        public string Code { get; set; } = string.Empty;
    }
}
