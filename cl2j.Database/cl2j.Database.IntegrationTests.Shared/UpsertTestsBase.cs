using System.Data.Common;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Domain;
using cl2j.Database.Keys;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary><c>Upsert</c> and <c>InsertIfNotExists</c> against a real server.</summary>
    public abstract class UpsertTestsBase(IDatabaseFixture fixture) : IAsyncLifetime
    {
        private ServiceProvider provider = null!;

        protected IDatabaseFixture Fixture => fixture;

        protected IDatabase Database { get; private set; } = null!;

        /// <summary>False for a server that cannot choose the index, and so matches the primary key only.</summary>
        protected virtual bool OtherMatch => true;

        /// <summary>True when the collation of the server compares text without case.</summary>
        protected virtual bool IgnoresCase => true;

        /// <summary>False for a server that ends a transaction at its first error.</summary>
        protected virtual bool TransactionSurvivesAnError => true;

        /// <summary>What reaches the caller when an insert meets a value another unique index holds.</summary>
        protected virtual Type OtherIndexError => fixture.ServerExceptionType;

        protected static CancellationToken Cancel => TestContext.Current.CancellationToken;

        public async ValueTask InitializeAsync()
        {
            var services = new ServiceCollection();
            fixture.AddDatabase(services, null, o => o.ConnectionString = fixture.ConnectionString).AddTypeHandler(new EmailHandler());
            provider = services.BuildServiceProvider();
            Database = provider.GetRequiredService<IDatabase>();

            await DropTables(Cancel);

            await Database.Table<UpsRow>().CreateTable(Cancel);
            await Database.Table<UpsRow>(CopyName).CreateTable(Cancel);
            await Database.Table<UpsMember>().CreateTable(Cancel);
            await Database.Table<UpsLink>().CreateTable(Cancel);
            await Database.Table<UpsDevice>().CreateTable(Cancel);
            await Database.Table<UpsAccount>().CreateTable(Cancel);
            await Database.Table<UpsTicket>().CreateTable(Cancel);
            await Database.Table<UpsNote>().CreateTable(Cancel);
            await Database.Table<UpsValues>().CreateTable(Cancel);

            await UniqueIndex("UpsDevices", "DeviceId");
            await UniqueIndex("UpsDevices", "Owner", "Slot");
            await UniqueIndex("UpsAccounts", "Email");
            await UniqueIndex("UpsTickets", "Code");
            await UniqueIndex("UpsNotes", "Code");
            await UniqueIndex("UpsValues", "Tags");
        }

        public async ValueTask DisposeAsync()
        {
            await DropTables(CancellationToken.None);
            await provider.DisposeAsync();
            GC.SuppressFinalize(this);
        }

        private const string CopyName = "UpsRowsCopy";

        private async Task DropTables(CancellationToken cancellationToken)
        {
            await Database.Table<UpsRow>().DropTableIfExists(cancellationToken);
            await Database.Table<UpsRow>(CopyName).DropTableIfExists(cancellationToken);
            await Database.Table<UpsMember>().DropTableIfExists(cancellationToken);
            await Database.Table<UpsLink>().DropTableIfExists(cancellationToken);
            await Database.Table<UpsDevice>().DropTableIfExists(cancellationToken);
            await Database.Table<UpsAccount>().DropTableIfExists(cancellationToken);
            await Database.Table<UpsTicket>().DropTableIfExists(cancellationToken);
            await Database.Table<UpsNote>().DropTableIfExists(cancellationToken);
            await Database.Table<UpsValues>().DropTableIfExists(cancellationToken);
        }

        private async Task UniqueIndex(string table, params string[] columns)
        {
            var list = string.Join(", ", columns.Select(c => $"[{c}]"));
            await Execute(TestSql.Quote(fixture, $"CREATE UNIQUE INDEX [ux_{table}_{string.Join('_', columns)}] ON [{table}] ({list})"));
        }

        protected async Task Execute(string sql)
        {
            await using var connection = await fixture.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(Cancel);
        }

        private static UpsRow Row(string id, string? label = "first", string? createdBy = "ann") => new() { Id = id, Label = label, CreatedBy = createdBy, Rank = 1 };

        private static UpsDevice Device(string deviceId, int slot = 1, string? label = "first", string createdBy = "ann")
            => new() { DeviceId = deviceId, Owner = "owner", Slot = slot, Label = label, CreatedBy = createdBy };

        private async Task<List<T>> All<T>() => await Database.Table<T>().Query(Cancel);

        //Insert, then update

        [Fact]
        [Exercises("IDatabaseTable`1.Upsert(T, CancellationToken)")]
        public async Task Upsert_inserts_a_new_row_then_updates_it()
        {
            var table = Database.Table<UpsRow>();

            await table.Upsert(Row("a"), Cancel);
            var inserted = Assert.Single(await All<UpsRow>());
            await table.Upsert(Row("a", "second", "bob"), Cancel);

            Assert.Equal("first", inserted.Label);
            var updated = Assert.Single(await All<UpsRow>());
            Assert.Equal(("second", "bob"), (updated.Label, updated.CreatedBy));
        }

        [Fact]
        [Exercises("IDatabaseTable`1.InsertIfNotExists(T, CancellationToken)")]
        public async Task InsertIfNotExists_adds_once_and_changes_nothing_the_second_time()
        {
            var table = Database.Table<UpsRow>();

            Assert.True(await table.InsertIfNotExists(Row("a"), Cancel));
            Assert.False(await table.InsertIfNotExists(Row("a", "second", "bob"), Cancel));

            var row = Assert.Single(await All<UpsRow>());
            Assert.Equal(("first", "ann"), (row.Label, row.CreatedBy));
        }

        //Match

        [Fact]
        public async Task A_composite_key_matches_the_row_of_both_values()
        {
            var table = Database.Table<UpsMember>();
            await table.Upsert(new UpsMember { CallId = 1, UserId = 1, Note = "a" }, Cancel);
            await table.Upsert(new UpsMember { CallId = 1, UserId = 2, Note = "b" }, Cancel);

            await table.Upsert(new UpsMember { CallId = 1, UserId = 2, Note = "c" }, Cancel);
            Assert.False(await table.InsertIfNotExists(new UpsMember { CallId = 1, UserId = 1, Note = "d" }, Cancel));
            Assert.True(await table.InsertIfNotExists(new UpsMember { CallId = 2, UserId = 1, Note = "e" }, Cancel));

            var notes = (await All<UpsMember>()).OrderBy(m => m.CallId).ThenBy(m => m.UserId).Select(m => m.Note);
            Assert.Equal(["a", "c", "e"], notes);
        }

        [Fact]
        public async Task An_entity_whose_every_column_is_in_the_key_is_one_row_however_often_it_is_written()
        {
            var table = Database.Table<UpsLink>();

            await table.Upsert(new UpsLink { LeftId = 1, RightId = 2 }, Cancel);
            await table.Upsert(new UpsLink { LeftId = 1, RightId = 2 }, Cancel);

            Assert.False(await table.InsertIfNotExists(new UpsLink { LeftId = 1, RightId = 2 }, Cancel));
            Assert.Single(await All<UpsLink>());
        }

        [Fact]
        public async Task A_match_value_that_differs_by_case_is_the_row_the_collation_says()
        {
            var table = Database.Table<UpsRow>();
            await table.Upsert(Row("Key"), Cancel);

            var added = await table.InsertIfNotExists(Row("KEY", "never"), Cancel);
            await table.Upsert(Row("key", "second"), Cancel);

            var labels = (await All<UpsRow>()).Select(r => r.Label).Order(StringComparer.Ordinal);
            Assert.Equal(!IgnoresCase, added);
            Assert.Equal(IgnoresCase ? ["second"] : ["first", "never", "second"], labels);
        }

        [Fact]
        [Exercises("IDatabaseTable`1.Upsert(T, Expression`1, Expression`1, CancellationToken)")]
        public async Task Upsert_by_a_unique_column_reads_the_stored_key_back()
        {
            Assert.SkipUnless(OtherMatch, "The server matches the primary key only.");
            var table = Database.Table<UpsDevice>();
            var first = Device("phone");
            await table.Upsert(first, x => x.DeviceId, cancellationToken: Cancel);
            var second = Device("phone", label: "second");

            await table.Upsert(second, x => x.DeviceId, cancellationToken: Cancel);

            Assert.StartsWith("dev_", first.Id, StringComparison.Ordinal);
            Assert.Equal(first.Id, second.Id);
            var stored = Assert.Single(await All<UpsDevice>());
            Assert.Equal((first.Id, "second"), (stored.Id, stored.Label));
        }

        [Fact]
        public async Task Upsert_by_two_columns_matches_the_row_that_has_both()
        {
            Assert.SkipUnless(OtherMatch, "The server matches the primary key only.");
            var table = Database.Table<UpsDevice>();
            var first = Device("one", slot: 1);
            var other = Device("two", slot: 2);
            await table.Upsert(first, x => new { x.Owner, x.Slot }, cancellationToken: Cancel);
            await table.Upsert(other, x => new { x.Owner, x.Slot }, cancellationToken: Cancel);
            var again = Device("three", slot: 2, label: "second");

            await table.Upsert(again, x => new { x.Owner, x.Slot }, cancellationToken: Cancel);
            Assert.False(await table.InsertIfNotExists(Device("four", slot: 1), x => new { x.Owner, x.Slot }, Cancel));

            Assert.Equal(other.Id, again.Id);
            var stored = (await All<UpsDevice>()).OrderBy(d => d.Slot).Select(d => (d.DeviceId, d.Label));
            Assert.Equal([("one", "first"), ("three", "second")], stored);
        }

        //insertOnly

        [Fact]
        public async Task An_insert_only_column_is_written_by_the_insert_and_kept_by_the_update()
        {
            var table = Database.Table<UpsRow>();

            await table.Upsert(Row("a"), insertOnly: x => x.CreatedBy, cancellationToken: Cancel);
            var inserted = Assert.Single(await All<UpsRow>());
            await table.Upsert(Row("a", "second", "bob"), insertOnly: x => x.CreatedBy, cancellationToken: Cancel);

            Assert.Equal("ann", inserted.CreatedBy);
            var updated = Assert.Single(await All<UpsRow>());
            Assert.Equal(("second", "ann"), (updated.Label, updated.CreatedBy));
        }

        [Fact]
        public async Task With_nothing_left_to_update_the_row_found_is_left_as_it_is()
        {
            var table = Database.Table<UpsRow>();

            await table.Upsert(Row("a"), insertOnly: x => new { x.Label, x.CreatedBy, x.Rank }, cancellationToken: Cancel);
            await table.Upsert(Row("a", "second", "bob"), insertOnly: x => new { x.Label, x.CreatedBy, x.Rank }, cancellationToken: Cancel);

            var row = Assert.Single(await All<UpsRow>());
            Assert.Equal(("first", "ann"), (row.Label, row.CreatedBy));
        }

        //Keys

        [Fact]
        public async Task A_generated_key_is_made_when_unset_and_matched_when_set()
        {
            var table = Database.Table<UpsDevice>();
            var device = Device("phone");

            await table.Upsert(device, Cancel);
            var made = device.Id;
            device.Label = "second";
            await table.Upsert(device, Cancel);

            Assert.StartsWith("dev_", made, StringComparison.Ordinal);
            Assert.Equal(made, device.Id);
            var stored = Assert.Single(await All<UpsDevice>());
            Assert.Equal((made, "second"), (stored.Id, stored.Label));
        }

        [Fact]
        public async Task A_key_the_server_supplies_is_refused_as_the_match()
        {
            var account = new UpsAccount { Email = new Email("a@example.com") };
            var ticket = new UpsTicket { Code = "t" };

            var refusals = new[]
            {
                await Assert.ThrowsAsync<NotSupportedException>(() => Database.Table<UpsAccount>().Upsert(account, Cancel)),
                await Assert.ThrowsAsync<NotSupportedException>(() => Database.Table<UpsAccount>().InsertIfNotExists(account, x => x.Id, Cancel)),
                await Assert.ThrowsAsync<NotSupportedException>(() => Database.Table<UpsTicket>().Upsert(ticket, Cancel))
            };

            Assert.All(refusals, refusal =>
            {
                Assert.Contains("Insert", refusal.Message, StringComparison.Ordinal);
                Assert.Contains("Update", refusal.Message, StringComparison.Ordinal);
            });
            Assert.Empty(await All<UpsAccount>());
        }

        [Fact]
        public async Task Upsert_reads_a_server_identity_and_a_server_guid_back()
        {
            Assert.SkipUnless(OtherMatch, "The server matches the primary key only.");
            var account = new UpsAccount { Email = new Email("a@example.com"), Name = "a" };
            var ticket = new UpsTicket { Code = "t", Title = "a" };
            await Database.Table<UpsAccount>().Upsert(account, x => x.Email, cancellationToken: Cancel);
            await Database.Table<UpsTicket>().Upsert(ticket, x => x.Code, cancellationToken: Cancel);
            var sameAccount = new UpsAccount { Email = new Email("a@example.com"), Name = "b" };
            var sameTicket = new UpsTicket { Code = "t", Title = "b" };

            await Database.Table<UpsAccount>().Upsert(sameAccount, x => x.Email, cancellationToken: Cancel);
            await Database.Table<UpsTicket>().Upsert(sameTicket, x => x.Code, cancellationToken: Cancel);

            var storedAccount = Assert.Single(await All<UpsAccount>());
            var storedTicket = Assert.Single(await All<UpsTicket>());
            Assert.True(account.Id > 0);
            Assert.NotEqual(Guid.Empty, ticket.Id);
            Assert.Equal((storedAccount.Id, storedAccount.Id), (account.Id, sameAccount.Id));
            Assert.Equal((storedTicket.Id, storedTicket.Id), (ticket.Id, sameTicket.Id));
        }

        [Fact]
        [Exercises("IDatabaseTable`1.InsertIfNotExists(T, Expression`1, CancellationToken)")]
        public async Task InsertIfNotExists_returns_false_and_leaves_the_item_as_it_was()
        {
            Assert.SkipUnless(OtherMatch, "The server matches the primary key only.");
            var account = new UpsAccount { Email = new Email("a@example.com") };
            var device = Device("phone");
            Assert.True(await Database.Table<UpsAccount>().InsertIfNotExists(account, x => x.Email, Cancel));
            Assert.True(await Database.Table<UpsDevice>().InsertIfNotExists(device, x => x.DeviceId, Cancel));
            var sameAccount = new UpsAccount { Id = 42, Email = new Email("a@example.com") };
            var sameDevice = Device("phone", slot: 2);
            sameDevice.Id = "mine";

            Assert.False(await Database.Table<UpsAccount>().InsertIfNotExists(sameAccount, x => x.Email, Cancel));
            Assert.False(await Database.Table<UpsDevice>().InsertIfNotExists(sameDevice, x => x.DeviceId, Cancel));

            Assert.Equal(Assert.Single(await All<UpsAccount>()).Id, account.Id);
            Assert.Equal(Assert.Single(await All<UpsDevice>()).Id, device.Id);
            Assert.Equal((42, "mine"), (sameAccount.Id, sameDevice.Id));
        }

        //Refusals

        [Fact]
        public async Task A_null_match_value_is_refused_and_writes_nothing()
        {
            var item = Row(null!);

            await Assert.ThrowsAsync<ArgumentException>(() => Database.Table<UpsRow>().Upsert(item, Cancel));
            if (OtherMatch)
                await Assert.ThrowsAsync<ArgumentException>(() => Database.Table<UpsRow>().InsertIfNotExists(Row("a", label: null), x => x.Label, Cancel));

            Assert.Empty(await All<UpsRow>());
        }

        [Fact]
        public async Task An_entity_with_no_key_needs_a_match()
        {
            var note = new UpsNote { Code = "n", Text = "a" };

            await Assert.ThrowsAsync<InvalidOperationException>(() => Database.Table<UpsNote>().Upsert(note, Cancel));
            await Assert.ThrowsAsync<InvalidOperationException>(() => Database.Table<UpsNote>().InsertIfNotExists(note, Cancel));

            Assert.Empty(await All<UpsNote>());
        }

        [Fact]
        public async Task An_entity_with_no_key_is_matched_by_the_columns_named()
        {
            Assert.SkipUnless(OtherMatch, "The server matches the primary key only.");
            var table = Database.Table<UpsNote>();

            await table.Upsert(new UpsNote { Code = "n", Text = "a" }, x => x.Code, cancellationToken: Cancel);
            await table.Upsert(new UpsNote { Code = "n", Text = "b" }, x => x.Code, cancellationToken: Cancel);
            Assert.False(await table.InsertIfNotExists(new UpsNote { Code = "n", Text = "c" }, x => x.Code, Cancel));

            Assert.Equal("b", Assert.Single(await All<UpsNote>()).Text);
        }

        [Fact]
        public async Task An_expression_that_names_no_column_is_refused_and_writes_nothing()
        {
            var table = Database.Table<UpsRow>();

            await Assert.ThrowsAsync<ArgumentException>(() => table.Upsert(Row("a"), x => x.Label!.Length, cancellationToken: Cancel));
            await Assert.ThrowsAsync<ArgumentException>(() => table.Upsert(Row("a"), insertOnly: x => x.Shout, cancellationToken: Cancel));
            await Assert.ThrowsAsync<ArgumentException>(() => table.InsertIfNotExists(Row("a"), x => "Id", Cancel));

            Assert.Empty(await All<UpsRow>());
        }

        //Another unique index

        [Fact]
        public async Task Another_unique_index_never_changes_the_other_row()
        {
            var table = Database.Table<UpsDevice>();
            var first = Device("phone", slot: 1);
            await table.Insert(first, Cancel);
            var second = Device("phone", slot: 2, label: "second", createdBy: "bob");

            var upsert = await Record.ExceptionAsync(() => table.Upsert(second, Cancel));
            var insert = await Record.ExceptionAsync(() => table.InsertIfNotExists(Device("other", slot: 1), Cancel));

            Assert.IsType(OtherIndexError, upsert);
            Assert.IsType(OtherIndexError, insert);
            var stored = Assert.Single(await All<UpsDevice>());
            Assert.Equal((first.Id, "phone", 1, "first", "ann"), (stored.Id, stored.DeviceId, stored.Slot, stored.Label, stored.CreatedBy));
        }

        [Fact]
        public async Task Another_unique_index_met_by_the_insert_of_another_match_changes_nothing()
        {
            Assert.SkipUnless(OtherMatch, "The server matches the primary key only.");
            var table = Database.Table<UpsDevice>();
            await table.Insert(Device("phone", slot: 1), Cancel);

            var refused = await Record.ExceptionAsync(() => table.Upsert(Device("tablet", slot: 1, label: "second"), x => x.DeviceId, cancellationToken: Cancel));

            Assert.IsType(OtherIndexError, refused);
            var stored = Assert.Single(await All<UpsDevice>());
            Assert.Equal(("phone", "first"), (stored.DeviceId, stored.Label));
        }

        //Values

        [Theory]
        [InlineData("café Zoë")]
        [InlineData("café ł Ω Привет 😀")]
        public async Task Every_kind_of_value_is_stored_as_Insert_stores_it(string text)
        {
            var table = Database.Table<UpsValues>();
            await table.Insert(Values("inserted", ["a", "b"], text), Cancel);

            await table.Upsert(Values("upserted", ["c"], text), Cancel);
            var written = Assert.Single(await table.Query(new { Id = "upserted" }, Cancel));
            var inserted = Assert.Single(await table.Query(new { Id = "inserted" }, Cancel));

            var changed = new UpsValues { Id = "upserted", Tags = ["d"], Colour = UpsColour.Blue, Rank = null, Contact = null, Ansi = null };
            await table.Upsert(changed, Cancel);
            var updated = Assert.Single(await table.Query(new { Id = "upserted" }, Cancel));

            Assert.Equal((inserted.Ansi, inserted.Colour, inserted.Rank, inserted.Contact), (written.Ansi, written.Colour, written.Rank, written.Contact));
            Assert.Equal(["c"], written.Tags);
            Assert.Equal((null, UpsColour.Blue, null, null), (updated.Ansi, updated.Colour, updated.Rank, updated.Contact));
            Assert.Equal(["d"], updated.Tags);
        }

        [Fact]
        public async Task A_json_column_and_a_column_with_a_handler_can_be_the_match()
        {
            Assert.SkipUnless(OtherMatch, "The server matches the primary key only.");
            var values = Database.Table<UpsValues>();
            var accounts = Database.Table<UpsAccount>();
            await values.Upsert(Values("one", ["a"], "x"), x => x.Tags, cancellationToken: Cancel);
            await accounts.Upsert(new UpsAccount { Email = new Email("a@example.com"), Name = "a" }, x => x.Email, cancellationToken: Cancel);
            var same = Values("two", ["a"], "y");

            await values.Upsert(same, x => x.Tags, cancellationToken: Cancel);
            await accounts.Upsert(new UpsAccount { Email = new Email("a@example.com"), Name = "b" }, x => x.Email, cancellationToken: Cancel);

            Assert.Equal("one", same.Id);
            Assert.Equal("y", Assert.Single(await All<UpsValues>()).Ansi);
            Assert.Equal("b", Assert.Single(await All<UpsAccount>()).Name);
        }

        private static UpsValues Values(string id, List<string> tags, string text)
            => new() { Id = id, Tags = tags, Colour = UpsColour.Green, Rank = 3, Contact = new Email("a@example.com"), Ansi = text };

        //Transactions

        [Fact]
        public async Task Both_work_in_a_session_with_no_transaction()
        {
            await using var session = await Database.OpenSession(Cancel);
            var table = session.Table<UpsRow>();

            await table.Upsert(Row("a"), Cancel);
            await table.Upsert(Row("a", "second"), Cancel);
            Assert.True(await table.InsertIfNotExists(Row("b"), Cancel));
            Assert.False(await table.InsertIfNotExists(Row("b"), Cancel));

            Assert.Equal(["first", "second"], (await All<UpsRow>()).Select(r => r.Label).Order(StringComparer.Ordinal));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Both_follow_the_transaction_of_the_session(bool commit)
        {
            await Database.Table<UpsRow>().Insert(Row("a"), Cancel);
            await using (var session = await Database.BeginTransaction(cancellationToken: Cancel))
            {
                await session.Table<UpsRow>().Upsert(Row("a", "second"), Cancel);
                Assert.True(await session.Table<UpsRow>().InsertIfNotExists(Row("b", "added"), Cancel));

                if (commit)
                    await session.Commit(Cancel);
                else
                    await session.Rollback(Cancel);
            }

            var labels = (await All<UpsRow>()).Select(r => r.Label).Order(StringComparer.Ordinal);
            Assert.Equal(commit ? ["added", "second"] : ["first"], labels);
        }

        [Fact]
        public async Task A_transaction_and_its_session_are_usable_after_a_duplicate_key()
        {
            await Database.Table<UpsDevice>().Insert(Device("phone", slot: 1), Cancel);
            await using var session = await Database.BeginTransaction(cancellationToken: Cancel);
            var table = session.Table<UpsDevice>();

            Assert.IsType(OtherIndexError, await Record.ExceptionAsync(() => table.Upsert(Device("phone", slot: 2), Cancel)));
            if (TransactionSurvivesAnError)
            {
                await table.Upsert(Device("tablet", slot: 2), Cancel);
                await session.Commit(Cancel);
            }
            else
            {
                await session.Rollback(Cancel);
                table = Database.Table<UpsDevice>();
                await table.Upsert(Device("tablet", slot: 2), Cancel);
            }

            Assert.Equal(["phone", "tablet"], (await All<UpsDevice>()).Select(d => d.DeviceId).Order(StringComparer.Ordinal));
        }

        [Fact]
        public async Task A_session_is_usable_after_a_call_that_failed_with_no_transaction()
        {
            await Database.Table<UpsDevice>().Insert(Device("phone", slot: 1), Cancel);
            await using var session = await Database.OpenSession(Cancel);
            var table = session.Table<UpsDevice>();

            Assert.IsType(OtherIndexError, await Record.ExceptionAsync(() => table.Upsert(Device("phone", slot: 2), Cancel)));
            await table.Upsert(Device("tablet", slot: 2), Cancel);

            //Another connection sees the row: nothing was left open around it.
            Assert.Equal(2, (await All<UpsDevice>()).Count);
        }

        //A table named at run time

        [Fact]
        public async Task Both_work_on_a_table_named_at_run_time()
        {
            var table = Database.Table<UpsRow>(CopyName);

            await table.Upsert(Row("a"), Cancel);
            await table.Upsert(Row("a", "second"), Cancel);
            Assert.True(await table.InsertIfNotExists(Row("b"), Cancel));
            Assert.False(await table.InsertIfNotExists(Row("b"), Cancel));

            Assert.Equal(["first", "second"], (await table.Query(Cancel)).Select(r => r.Label).Order(StringComparer.Ordinal));
            Assert.Empty(await All<UpsRow>());
        }
    }

    [Table("UpsRows")]
    public sealed class UpsRow
    {
        [Column(IsKey = true, KeySource = KeySource.Caller, Length = 40)]
        public string Id { get; set; } = string.Empty;

        [Column(Length = 60)]
        public string? Label { get; set; }

        [Column(Length = 40)]
        public string? CreatedBy { get; set; }

        public int? Rank { get; set; }

        [Ignore]
        public string? Shout => Label?.ToUpperInvariant();
    }

    [Table("UpsMembers")]
    public sealed class UpsMember
    {
        [Column(IsKey = true, KeySource = KeySource.Caller)]
        public int CallId { get; set; }

        [Column(IsKey = true, KeySource = KeySource.Caller)]
        public int UserId { get; set; }

        [Column(Length = 60)]
        public string? Note { get; set; }
    }

    [Table("UpsLinks")]
    public sealed class UpsLink
    {
        [Column(IsKey = true, KeySource = KeySource.Caller)]
        public int LeftId { get; set; }

        [Column(IsKey = true, KeySource = KeySource.Caller)]
        public int RightId { get; set; }
    }

    [Table("UpsDevices")]
    public sealed class UpsDevice
    {
        [Column(IsKey = true, KeyPrefix = "dev_", Length = 40)]
        public string Id { get; set; } = string.Empty;

        [Column(Length = 60)]
        public string DeviceId { get; set; } = string.Empty;

        [Column(Length = 40)]
        public string Owner { get; set; } = string.Empty;

        public int Slot { get; set; }

        [Column(Length = 60)]
        public string? Label { get; set; }

        [Column(Length = 40)]
        public string CreatedBy { get; set; } = string.Empty;
    }

    [Table("UpsAccounts")]
    public sealed class UpsAccount
    {
        [Column(IsKey = true)]
        public int Id { get; set; }

        [Column(Length = 100)]
        public Email? Email { get; set; }

        [Column(Length = 60)]
        public string? Name { get; set; }
    }

    [Table("UpsTickets")]
    public sealed class UpsTicket
    {
        [Column(IsKey = true)]
        public Guid Id { get; set; }

        [Column(Length = 40)]
        public string Code { get; set; } = string.Empty;

        [Column(Length = 60)]
        public string? Title { get; set; }
    }

    [Table("UpsNotes")]
    public sealed class UpsNote
    {
        [Column(Length = 40)]
        public string Code { get; set; } = string.Empty;

        [Column(Length = 60)]
        public string? Text { get; set; }
    }

    public enum UpsColour
    {
        Red,
        Green,
        Blue
    }

    [Table("UpsValues")]
    public sealed class UpsValues
    {
        [Column(IsKey = true, KeySource = KeySource.Caller, Length = 40)]
        public string Id { get; set; } = string.Empty;

        [Column(Json = true, Length = 200)]
        public List<string> Tags { get; set; } = [];

        public UpsColour Colour { get; set; }

        public int? Rank { get; set; }

        [Column(Length = 100)]
        public Email? Contact { get; set; }

        [Column(TypeName = "varchar(60)")]
        public string? Ansi { get; set; }
    }
}
