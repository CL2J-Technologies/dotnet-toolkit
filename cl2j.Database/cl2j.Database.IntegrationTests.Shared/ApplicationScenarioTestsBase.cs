using cl2j.Database.Databases;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     What applications built on cl2j.Database 6.7 rely on, pinned against a real server.
    ///
    ///     <para>
    ///     These tests characterise 6.7 behaviour that applications use today: raw SQL with
    ///     anonymous-object parameters, <c>BuildSelectStatement</c> with a <c>WHERE</c> fragment,
    ///     prefixed generated string keys, natural and composite keys supplied by the caller,
    ///     <c>Json</c>, <c>Ignore</c> and <c>ForeignKey</c> columns, keyed named databases, and a
    ///     transaction on a connection. The 7.0 redesign must keep each one green, or port it to
    ///     the new surface with the same assertions before the old member is removed.
    ///     </para>
    ///
    ///     <para>
    ///     They go through <see cref="IDatabase"/>, as applications do, except the transaction
    ///     tests, which need a connection of their own. Each test creates and drops its own tables,
    ///     and every test asserts values read back from the database.
    ///     </para>
    /// </summary>
    public abstract class ApplicationScenarioTestsBase(IDatabaseFixture fixture) : IAsyncLifetime
    {
        private static readonly DateTime Opened = new(2026, 3, 4, 5, 6, 7, DateTimeKind.Unspecified);

        //Children before parents, so the foreign key never blocks a drop.
        private static readonly TestTable[] Tables =
        [
            TestTable.Of<ScenarioTicketRow>(),
            TestTable.Of<ScenarioOrderRow>(),
            TestTable.Of<ScenarioCountryRow>(),
            TestTable.Of<ScenarioOrderLineRow>(),
            TestTable.Of<ScenarioProfileRow>(),
            TestTable.Of<ScenarioInvoiceRow>(),
            TestTable.Of<ScenarioChildRow>(),
            TestTable.Of<ScenarioParentRow>(),
            TestTable.Of<ScenarioLedgerRow>(),
        ];

        //Typed as the interface on purpose: applications hold an IDatabase.
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1859:Use concrete types when possible for improved performance", Justification = "These tests exist to go through IDatabase.")]
        private IDatabase CreateDatabase() => fixture.CreateDatabase(new DatabaseOptions(), NullLogger.Instance);

        private Task<string> Quote(string sql) => TestSql.QuoteAsync(fixture, sql);

        //Inserts through the table view, and hands the item back with what the insert wrote on it.
        private static async Task<T> Insert<T>(IDatabase database, T item)
        {
            await database.Table<T>().Insert(item);
            return item;
        }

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

        private async Task Create<T>()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<T>().CreateTable();
        }

        private static ScenarioTicketRow Ticket(string title, string status, int quantity) => new()
        {
            Title = title,
            Status = status,
            Quantity = quantity,
            Amount = 12.34m,
            Active = true,
            OpenedAt = Opened,
        };

        [Fact]
        public async Task Raw_sql_with_an_anonymous_object_binds_each_property_as_a_parameter()
        {
            await Create<ScenarioTicketRow>();
            var database = CreateDatabase();
            var first = await Insert(database, Ticket("first", "Open", 1));
            await Insert(database, Ticket("second", "Open", 2));
            await Insert(database, Ticket("third", "Closed", 3));

            var open = await database.Query<ScenarioTicketRow>(
                await Quote("SELECT [Id],[Title],[Status],[Quantity],[Amount],[Active],[OpenedAt] FROM [ScenarioTicket] WHERE [Status] = @Status"),
                new { Status = "Open" });

            Assert.Equal(["first", "second"], open.Select(t => t.Title).Order());

            var single = await database.QuerySingle<ScenarioTicketRow>(
                await Quote("SELECT [Id],[Title],[Status],[Quantity],[Amount],[Active],[OpenedAt] FROM [ScenarioTicket] WHERE [Id] = @Id"),
                new { first.Id });

            Assert.NotNull(single);
            Assert.Equal(first.Id, single.Id);
            Assert.Equal("first", single.Title);

            var touched = await database.Execute(
                await Quote("UPDATE [ScenarioTicket] SET [Status] = @Status, [Quantity] = @Quantity WHERE [Id] = @Id"),
                new { Status = "Closed", Quantity = 10, first.Id });

            Assert.Equal(1, touched);
            var changed = await database.Table<ScenarioTicketRow>().QuerySingle(new { first.Id });
            Assert.NotNull(changed);
            Assert.Equal("Closed", changed.Status);
            Assert.Equal(10, changed.Quantity);
        }

        [Fact]
        public async Task BuildSelectStatement_with_a_where_fragment_reads_every_mapped_column()
        {
            await Create<ScenarioTicketRow>();
            var database = CreateDatabase();
            var inserted = await Insert(database, Ticket("wanted", "Open", 7));
            await Insert(database, Ticket("other", "Open", 8));

            var sql = await database.Table<ScenarioTicketRow>().BuildSelectStatement(await Quote("WHERE [Id] = @Id"));
            var rows = await database.Query<ScenarioTicketRow>(sql, new { inserted.Id });

            var read = Assert.Single(rows);
            Assert.Equal(inserted.Id, read.Id);
            Assert.Equal("wanted", read.Title);
            Assert.Equal("Open", read.Status);
            Assert.Equal(7, read.Quantity);
            Assert.Equal(12.34m, read.Amount);
            Assert.True(read.Active);
            Assert.Equal(Opened, read.OpenedAt);
        }

        [Fact]
        public async Task A_prefixed_generated_string_key_is_assigned_on_insert()
        {
            await Create<ScenarioOrderRow>();
            var database = CreateDatabase();
            var order = new ScenarioOrderRow { Id = "set-by-the-caller", Reference = "R-1" };

            await Insert(database, order);

            Assert.StartsWith("ord_", order.Id, StringComparison.Ordinal);
            Assert.True(order.Id.Length > "ord_".Length);
            Assert.True(order.Id.Length <= 36, $"The key '{order.Id}' is longer than its 36-character column.");
            Assert.NotEqual("set-by-the-caller", order.Id);

            var read = await database.Table<ScenarioOrderRow>().QuerySingle(new { order.Id });
            Assert.NotNull(read);
            Assert.Equal(order.Id, read.Id);
            Assert.Equal("R-1", read.Reference);
            Assert.Null(await database.Table<ScenarioOrderRow>().QuerySingle(new { Id = "set-by-the-caller" }));
        }

        [Fact]
        public async Task A_natural_string_key_supplied_by_the_caller_is_inserted_as_set()
        {
            await Create<ScenarioCountryRow>();
            var database = CreateDatabase();
            var country = new ScenarioCountryRow { Code = "CA", Name = "Canada" };

            await Insert(database, country);

            Assert.Equal("CA", country.Code);
            var rows = await database.Table<ScenarioCountryRow>().Query();
            var read = Assert.Single(rows);
            Assert.Equal("CA", read.Code);
            Assert.Equal("Canada", read.Name);
        }

        [Fact]
        public async Task A_composite_key_of_string_and_int_is_inserted_and_found_by_example()
        {
            await Create<ScenarioOrderLineRow>();
            var database = CreateDatabase();
            await Insert(database, new ScenarioOrderLineRow { OrderCode = "A-100", LineNumber = 1, Product = "first" });
            await Insert(database, new ScenarioOrderLineRow { OrderCode = "A-100", LineNumber = 2, Product = "second" });
            await Insert(database, new ScenarioOrderLineRow { OrderCode = "B-200", LineNumber = 1, Product = "third" });

            var read = await database.Table<ScenarioOrderLineRow>().QuerySingle(new { OrderCode = "A-100", LineNumber = 2 });

            Assert.NotNull(read);
            Assert.Equal("A-100", read.OrderCode);
            Assert.Equal(2, read.LineNumber);
            Assert.Equal("second", read.Product);

            var lines = await database.Table<ScenarioOrderLineRow>().Query(new { OrderCode = "A-100" });
            Assert.Equal([1, 2], lines.Select(l => l.LineNumber).Order());
        }

        [Fact]
        public async Task A_Json_column_round_trips_an_object_and_a_list()
        {
            await Create<ScenarioProfileRow>();
            var database = CreateDatabase();
            var profile = await Insert(database, new ScenarioProfileRow
            {
                Address = new ScenarioAddress { Street = "1 Main Street", City = "Montréal", Floor = 3 },
                Tags = ["alpha", "beta", "gamma"],
            });

            var read = await database.Table<ScenarioProfileRow>().QuerySingle(new { profile.Id });

            Assert.NotNull(read);
            Assert.NotNull(read.Address);
            Assert.Equal("1 Main Street", read.Address.Street);
            Assert.Equal("Montréal", read.Address.City);
            Assert.Equal(3, read.Address.Floor);
            Assert.Equal(["alpha", "beta", "gamma"], read.Tags);
        }

        [Fact]
        public async Task An_Ignore_property_is_neither_written_nor_read()
        {
            await Create<ScenarioInvoiceRow>();
            var database = CreateDatabase();
            var invoice = await Insert(database, new ScenarioInvoiceRow { Total = 42, Display = "computed by the application" });

            var read = await database.Table<ScenarioInvoiceRow>().QuerySingle(new { invoice.Id });

            Assert.NotNull(read);
            Assert.Equal(42, read.Total);
            Assert.Equal(string.Empty, read.Display);

            var columns = await ColumnNames("ScenarioInvoice");
            Assert.Contains("Total", columns, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain("Display", columns, StringComparer.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task A_ForeignKey_column_round_trips()
        {
            await Create<ScenarioParentRow>();
            await Create<ScenarioChildRow>();
            var database = CreateDatabase();
            var parent = await Insert(database, new ScenarioParentRow { Name = "parent" });
            var child = await Insert(database, new ScenarioChildRow { ParentId = parent.Id, Label = "child" });

            var read = await database.Table<ScenarioChildRow>().QuerySingle(new { child.Id });

            Assert.NotNull(read);
            Assert.Equal(parent.Id, read.ParentId);
            Assert.Equal("child", read.Label);
            var children = await database.Table<ScenarioChildRow>().Query(new { ParentId = parent.Id });
            Assert.Equal(child.Id, Assert.Single(children).Id);

            //CreateTable declared the constraint, so the server refuses a child whose parent does
            //not exist, and nothing is written.
            var ex = await Assert.ThrowsAnyAsync<Exception>(() => Insert(database, new ScenarioChildRow { ParentId = "par_missing", Label = "orphan" }));
            Assert.IsType(fixture.ServerExceptionType, ex);
            Assert.Empty(await database.Table<ScenarioChildRow>().Query(new { Label = "orphan" }));
        }

        [Fact]
        public async Task Update_and_DeleteKey_change_only_their_row()
        {
            await Create<ScenarioTicketRow>();
            var database = CreateDatabase();
            var updated = await Insert(database, Ticket("to update", "Open", 1));
            var deleted = await Insert(database, Ticket("to delete", "Open", 2));
            var untouched = await Insert(database, Ticket("untouched", "Open", 3));

            updated.Title = "updated";
            updated.Quantity = 100;
            await database.Table<ScenarioTicketRow>().Update(updated);
            await database.Table<ScenarioTicketRow>().DeleteKey(deleted.Id);

            var rows = (await database.Table<ScenarioTicketRow>().Query()).ToDictionary(r => r.Id);

            Assert.Equal(2, rows.Count);
            Assert.False(rows.ContainsKey(deleted.Id));
            Assert.Equal("updated", rows[updated.Id].Title);
            Assert.Equal(100, rows[updated.Id].Quantity);
            Assert.Equal("untouched", rows[untouched.Id].Title);
            Assert.Equal(3, rows[untouched.Id].Quantity);
        }

        [Fact]
        public async Task Two_keyed_databases_on_one_server_resolve_separately_and_share_data()
        {
            await Create<ScenarioCountryRow>();
            using var host = new HostBuilder().ConfigureServices(services =>
            {
                fixture.AddDatabase(services, "Write", o => o.ConnectionString = fixture.ConnectionString);
                fixture.AddDatabase(services, "Read", o => o.ConnectionString = fixture.ConnectionString);
            }).Build();
            await host.StartAsync(TestContext.Current.CancellationToken);
            var write = host.Services.GetRequiredKeyedService<IDatabase>("Write");
            var read = host.Services.GetRequiredKeyedService<IDatabase>("Read");

            await Insert(write, new ScenarioCountryRow { Code = "FR", Name = "France" });

            Assert.NotSame(write, read);
            var found = await read.Table<ScenarioCountryRow>().QuerySingle(new { Code = "FR" });
            Assert.NotNull(found);
            Assert.Equal("France", found.Name);
        }

        [Fact]
        public async Task A_transaction_on_a_connection_rolls_back_execute_and_bulk_insert()
        {
            await Create<ScenarioLedgerRow>();
            var database = CreateDatabase();

            await WriteInATransaction(database, commit: false);

            Assert.Empty(await database.Table<ScenarioLedgerRow>().Query());
        }

        [Fact]
        public async Task A_transaction_on_a_connection_commits_execute_and_bulk_insert()
        {
            await Create<ScenarioLedgerRow>();
            var database = CreateDatabase();

            await WriteInATransaction(database, commit: true);

            var rows = await database.Table<ScenarioLedgerRow>().Query();
            Assert.Equal(["bulk-1", "bulk-2", "executed"], rows.Select(r => r.Id).Order(StringComparer.Ordinal));
            Assert.Equal("by Execute", rows.Single(r => r.Id == "executed").Label);
            Assert.Equal("by BulkInsert 2", rows.Single(r => r.Id == "bulk-2").Label);
        }

        private async Task WriteInATransaction(IDatabase database, bool commit)
        {
            var insert = await Quote("INSERT INTO [ScenarioLedger] ([Id],[Label]) VALUES (@Id, @Label)");
            await using var owner = await database.OpenSession();
            var connection = owner.Connection;
            await using var transaction = await connection.BeginTransactionAsync();

            await database.Use(connection, transaction).Execute(insert, new { Id = "executed", Label = "by Execute" }, CancellationToken.None);
            await database.Use(connection, transaction).Table<ScenarioLedgerRow>().BulkInsert([
                    new ScenarioLedgerRow { Id = "bulk-1", Label = "by BulkInsert 1" },
                    new ScenarioLedgerRow { Id = "bulk-2", Label = "by BulkInsert 2" },
                ], CancellationToken.None);

            if (commit)
                await transaction.CommitAsync();
            else
                await transaction.RollbackAsync();
        }

        private async Task<List<string>> ColumnNames(string table)
        {
            await using var connection = await fixture.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = '{table}'{fixture.CatalogScopeFilter}";

            var names = new List<string>();
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                names.Add(reader.GetString(0));
            return names;
        }
    }
}
