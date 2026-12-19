using System.Data;
using System.Data.Common;
using System.Globalization;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.Domain;
using cl2j.Database.Helpers;
using cl2j.Database.TypeHandlers;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     Table views and table mappings against a real server: every operation in another table and
    ///     in another schema, the default table left alone by each of them, the transaction of a view,
    ///     and names that must stay names. A derived class sets <see cref="DisableGeneratedReaders"/>
    ///     to run everything through the run-time reader.
    /// </summary>
    public abstract class TableViewTestsBase(IDatabaseFixture fixture) : IAsyncLifetime
    {
        protected const string OtherSchema = "tv_other";

        private const string ItemCopy = "ViewItemCopy";

        private ServiceProvider provider = null!;
        private IDatabase database = null!;

        protected virtual bool DisableGeneratedReaders => false;

        /// <summary>The longest table name the server takes.</summary>
        protected virtual int MaxTableName => 128;

        /// <summary>The longest constraint name the server takes.</summary>
        protected virtual int MaxConstraintName => 128;

        /// <summary>False where a DDL statement commits the transaction it runs in.</summary>
        protected virtual bool TransactionalDdl => true;

        /// <summary>
        ///     Where the server looks for a referenced table that a <c>[ForeignKey]</c> names without a
        ///     schema, from a table in another one: in that schema, or in the default one.
        /// </summary>
        protected virtual bool UnqualifiedReferenceStaysInSchema => false;

        /// <summary>Makes <see cref="OtherSchema"/> when it is not there.</summary>
        protected virtual async Task CreateOtherSchema()
        {
            await using var connection = await fixture.OpenAsync();
            await Execute(connection, $"IF SCHEMA_ID(N'{OtherSchema}') IS NULL EXEC(N'CREATE SCHEMA [{OtherSchema}]')");
        }

        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        public async ValueTask InitializeAsync()
        {
            AppContext.SetSwitch(DbReaderExtensions.DisableGeneratedReadersSwitch, DisableGeneratedReaders);
            await CreateOtherSchema();
            await DropAll();

            provider = Build(_ => { });
            database = provider.GetRequiredService<IDatabase>();

            //The default table, whose two rows no operation on another table may change.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<ViewItem>().CreateTable();
            await session.Table<ViewItem>().Insert(new ViewItem { Label = "keep", Quantity = 7 }, Cancel);
            await session.Table<ViewItem>().Insert(new ViewItem { Label = "also", Quantity = 8 }, Cancel);
        }

        public async ValueTask DisposeAsync()
        {
            await provider.DisposeAsync();
            await DropAll();
            AppContext.SetSwitch(DbReaderExtensions.DisableGeneratedReadersSwitch, false);
            GC.SuppressFinalize(this);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        [Exercises("IDatabaseTable`1.BuildSelectStatement(String, CancellationToken)")]
        [Exercises("IDatabaseTable`1.BulkInsert(IEnumerable`1, CancellationToken)")]
        [Exercises("IDatabaseTable`1.CreateTable(CancellationToken)")]
        [Exercises("IDatabaseTable`1.CreateTableIfRequired(CancellationToken)")]
        [Exercises("IDatabaseTable`1.Delete(T, CancellationToken)")]
        [Exercises("IDatabaseTable`1.DeleteKey(Object, CancellationToken)")]
        [Exercises("IDatabaseTable`1.DropTable(CancellationToken)")]
        [Exercises("IDatabaseTable`1.DropTableIfExists(CancellationToken)")]
        [Exercises("IDatabaseTable`1.Exists(Object, CancellationToken)")]
        [Exercises("IDatabaseTable`1.Insert(T, CancellationToken)")]
        [Exercises("IDatabaseTable`1.Insert<TOut>(T, CancellationToken)")]
        [Exercises("IDatabaseTable`1.Query(CancellationToken)")]
        [Exercises("IDatabaseTable`1.Query(Object, CancellationToken)")]
        [Exercises("IDatabaseTable`1.QueryKey(Object, CancellationToken)")]
        [Exercises("IDatabaseTable`1.QueryKeys(IEnumerable`1, CancellationToken)")]
        [Exercises("IDatabaseTable`1.QuerySingle(Object, CancellationToken)")]
        [Exercises("IDatabaseTable`1.QueryStream(CancellationToken)")]
        [Exercises("IDatabaseTable`1.QueryStream(Object, CancellationToken)")]
        [Exercises("IDatabaseTable`1.TableExists(CancellationToken)")]
        [Exercises("IDatabaseTable`1.Update(T, CancellationToken)")]
        [Exercises("IDatabaseTable`1.UpdateColumn<TValue>(T, String, TValue, CancellationToken)")]
        public async Task Every_operation_through_a_view_reaches_its_table_and_leaves_the_default_one(bool throughDatabase, bool otherSchema)
        {
            var schema = otherSchema ? OtherSchema : null;
            await using var connection = await Open(database);
            var session = database.Use(connection);
            var view = throughDatabase ? database.Table<ViewItem>(ItemCopy, schema) : session.Table<ViewItem>(ItemCopy, schema);

            Assert.False(await view.TableExists(Cancel));
            await view.CreateTable(Cancel);
            Assert.True(await view.TableExists(Cancel));
            await view.CreateTableIfRequired(Cancel);
            await Untouched();

            var first = new ViewItem { Label = "a", Quantity = 1 };
            await view.Insert(first, Cancel);
            Assert.True(first.Id > 0);
            await Untouched();

            var second = new ViewItem { Label = "b", Quantity = 2 };
            Assert.Equal(await view.Insert<int>(second, Cancel), second.Id);
            Assert.NotEqual(first.Id, second.Id);
            await Untouched();

            await view.BulkInsert([new ViewItem { Label = "c", Quantity = 3 }, new ViewItem { Label = "d", Quantity = 4 }], Cancel);
            await Untouched();
            var bulk = (await view.Query(Cancel)).OrderBy(i => i.Quantity).Skip(2).ToList();
            Assert.Equal(["c", "d"], bulk.Select(i => i.Label));

            first.Label = "a2";
            first.Quantity = 10;
            Assert.Equal(1, Convert.ToInt32(await view.Update(first, Cancel), CultureInfo.InvariantCulture));
            await Untouched();
            await view.UpdateColumn(second, nameof(ViewItem.Quantity), 20, Cancel);
            await Untouched();

            Assert.Equal(20, (await view.QueryKey(second.Id, Cancel))!.Quantity);
            Assert.Equal(first.Id, Assert.Single(await view.Query(new { Label = "a2" }, Cancel)).Id);
            Assert.Equal(4, (await view.Query((object?)null, Cancel)).Count);
            Assert.Equal(10, (await view.QuerySingle(new { first.Id }, Cancel))!.Quantity);
            Assert.True(await view.Exists(new { Label = "d" }, Cancel));
            Assert.False(await view.Exists(new { Label = "keep" }, Cancel));
            Assert.Equal(["a2", "b"], (await view.QueryKeys([first.Id, second.Id], Cancel)).Select(i => i.Label).Order());
            Assert.Equal(["a2", "b", "c", "d"], (await Read(view.QueryStream(Cancel))).Select(i => i.Label).Order());
            Assert.Equal("b", Assert.Single(await Read(view.QueryStream(new { Quantity = 20 }, Cancel))).Label);
            var select = await view.BuildSelectStatement(cancellationToken: Cancel);
            Assert.Equal(4, (await session.Query<ViewItem>(select, null, Cancel)).Count);

            Assert.Equal(1, Convert.ToInt32(await view.Delete(bulk[0], Cancel), CultureInfo.InvariantCulture));
            await Untouched();
            Assert.Equal(1, Convert.ToInt32(await view.DeleteKey(bulk[1].Id, Cancel), CultureInfo.InvariantCulture));
            await Untouched();
            Assert.Equal("2", await Scalar(connection, $"SELECT COUNT(*) FROM {Qualified(ItemCopy, schema)}"));

            await view.DropTable(Cancel);
            Assert.False(await view.TableExists(Cancel));
            await view.CreateTableIfRequired(Cancel);
            Assert.True(await view.TableExists(Cancel));
            await view.DropTableIfExists(Cancel);
            await view.DropTableIfExists(Cancel);
            Assert.False(await view.TableExists(Cancel));
            await Untouched();
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task A_view_that_names_no_table_works_on_the_default_one(bool throughDatabase)
        {
            await using var connection = await Open(database);
            var session = database.Use(connection);
            var view = throughDatabase ? database.Table<ViewItem>() : session.Table<ViewItem>();

            var added = new ViewItem { Label = "new", Quantity = 9 };
            await view.Insert(added, Cancel);
            await view.BulkInsert([new ViewItem { Label = "newer", Quantity = 11 }], Cancel);

            Assert.Equal(["also", "keep", "new", "newer"], (await view.Query(Cancel)).Select(i => i.Label).Order());
            Assert.Equal("new", (await view.QueryKey(added.Id, Cancel))!.Label);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public async Task Every_operation_of_a_view_runs_in_its_transaction(bool commit, bool otherSchema)
        {
            var schema = otherSchema ? OtherSchema : null;
            await using var connection = await Open(database);
            var session = database.Use(connection);
            var outside = session.Table<ViewItem>(ItemCopy, schema);
            await outside.CreateTable(Cancel);
            await outside.Insert(new ViewItem { Label = "seed", Quantity = 1 }, Cancel);

            await using (var transaction = await connection.BeginTransactionAsync(Cancel))
            {
                //SQL Server and MySQL refuse a command that leaves out the pending transaction of its
                //connection, so each of these proves the transaction reached it.
                var view = database.Use(connection, transaction).Table<ViewItem>(ItemCopy, schema);
                Assert.True(await view.TableExists(Cancel));
                await view.CreateTableIfRequired(Cancel);
                var first = new ViewItem { Label = "a", Quantity = 2 };
                await view.Insert(first, Cancel);
                var second = new ViewItem { Label = "b", Quantity = 3 };
                await view.Insert<int>(second, Cancel);
                await view.BulkInsert([new ViewItem { Label = "c", Quantity = 4 }, new ViewItem { Label = "d", Quantity = 5 }], Cancel);
                first.Label = "a2";
                await view.Update(first, Cancel);
                await view.UpdateColumn(second, nameof(ViewItem.Quantity), 30, Cancel);
                Assert.Equal(30, (await view.QueryKey(second.Id, Cancel))!.Quantity);
                Assert.Equal(5, (await view.Query(Cancel)).Count);
                Assert.Single(await view.Query(new { Label = "c" }, Cancel));
                Assert.NotNull(await view.QuerySingle(new { Label = "d" }, Cancel));
                Assert.True(await view.Exists(new { Label = "a2" }, Cancel));
                Assert.Equal(2, (await view.QueryKeys([first.Id, second.Id], Cancel)).Count);
                Assert.Equal(5, (await Read(view.QueryStream(Cancel))).Count);
                Assert.Single(await Read(view.QueryStream(new { Label = "c" }, Cancel)));
                await view.Delete((await view.QuerySingle(new { Label = "c" }, Cancel))!, Cancel);
                await view.DeleteKey((await view.QuerySingle(new { Label = "d" }, Cancel))!.Id, Cancel);

                await database.Use(connection, transaction).Table<ViewItem>().Insert(new ViewItem { Label = "default", Quantity = 6 }, Cancel);

                if (commit)
                    await transaction.CommitAsync(Cancel);
                else
                    await transaction.RollbackAsync(Cancel);
            }

            string[] expected = commit ? ["a2", "b", "seed"] : ["seed"];
            Assert.Equal(expected, (await outside.Query(Cancel)).Select(i => i.Label).Order(StringComparer.Ordinal));
            Assert.Equal(commit ? 3 : 2, (await session.Table<ViewItem>().Query()).Count);
        }

        [Fact]
        public async Task The_table_statements_of_a_view_run_in_its_transaction()
        {
            Assert.SkipUnless(TransactionalDdl, "A DDL statement commits the transaction on this server.");
            await using var connection = await Open(database);
            var session = database.Use(connection);

            await using (var transaction = await connection.BeginTransactionAsync(Cancel))
            {
                var view = database.Use(connection, transaction).Table<ViewItem>(ItemCopy, OtherSchema);
                await view.CreateTable(Cancel);
                await view.Insert(new ViewItem { Label = "a" }, Cancel);
                await view.DropTable(Cancel);
                await view.CreateTableIfRequired(Cancel);
                await view.DropTableIfExists(Cancel);
                await view.CreateTable(Cancel);
                Assert.True(await view.TableExists(Cancel));
                await transaction.RollbackAsync(Cancel);
            }

            Assert.False(await session.Table<ViewItem>(ItemCopy, OtherSchema).TableExists(Cancel));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        [Exercises("IDatabaseTable`1.NewKey(CancellationToken)")]
        public async Task Each_kind_of_key_works_through_a_view(bool throughDatabase)
        {
            await using var connection = await Open(database);
            var session = database.Use(connection);

            await Cycle<ViewTagged>(connection, throughDatabase, label => new() { Label = label }, r => r.Id);
            await Cycle<ViewSelf>(connection, throughDatabase, label => new() { Id = "id-" + label, Label = label }, r => r.Id);
            await Cycle<ViewGuid>(connection, throughDatabase, label => new() { Label = label }, r => r.Id);
            await Cycle<ViewCode>(connection, throughDatabase, label => new() { Code = "code-" + label, Label = label }, r => r.Code);
            await Cycle<ViewPair>(connection, throughDatabase, label => new() { First = "f-" + label, Second = "s-" + label, Label = label }, null);

            var key = await session.Table<ViewTagged>("ViewTaggedCopy", OtherSchema).NewKey(Cancel);
            Assert.StartsWith("tg_", key, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public async Task An_entity_with_handlers_works_through_a_view(bool throughDatabase, bool otherSchema)
        {
            var schema = otherSchema ? OtherSchema : null;
            await using var handled = Build(builder => builder
                .AddTypeHandler(new EmailHandler())
                .AddTypeHandler(new MoneyHandler())
                .AddTypeHandler(new OrderIdHandler())
                .AddTypeHandler(new CustomerIdHandler())
                .AddTypeHandler(new PriorityAsTextHandler()));
            var db = handled.GetRequiredService<IDatabase>();
            await using var connection = await Open(db);
            var session = db.Use(connection);
            await session.Table<HandledOrder>().CreateTable();
            var orders = throughDatabase ? db.Table<HandledOrder>("HandledOrderCopy", schema) : session.Table<HandledOrder>("HandledOrderCopy", schema);
            await orders.CreateTable(Cancel);

            var first = Order("first@example.com", 12.5m);
            var returned = await orders.Insert<OrderId>(first, Cancel);
            Assert.True(returned.Value > 0);
            Assert.Equal(returned, first.Id);
            await orders.BulkInsert([Order("bulk@example.com", 3m)], Cancel);

            Assert.Equal("first@example.com", await Scalar(connection, $"SELECT [Contact] FROM {Qualified("HandledOrderCopy", schema)} WHERE [Id] = {first.Id.Value}"));
            AssertSame(first, await orders.QueryKey(first.Id, Cancel));
            var bulk = Assert.Single(await orders.Query(new { Contact = new Email("bulk@example.com") }, Cancel));
            Assert.Equal(new Money(3m), bulk.Total);

            first.Contact = new Email("changed@example.com");
            first.Discount = null;
            await orders.Update(first, Cancel);
            await orders.UpdateColumn(first, nameof(HandledOrder.Total), new Money(99m), Cancel);
            first.Total = new Money(99m);
            AssertSame(first, await orders.QuerySingle(new { Contact = new Email("changed@example.com") }, Cancel));
            Assert.Equal(2, (await orders.QueryKeys([first.Id, bulk.Id], Cancel)).Count);
            AssertSame(first, Assert.Single(await Read(orders.QueryStream(new { first.Id }, Cancel))));
            Assert.True(await orders.Exists(new { first.Total }, Cancel));

            await orders.DeleteKey(first.Id, Cancel);
            await orders.Delete(bulk, Cancel);
            Assert.Empty(await orders.Query(Cancel));
            Assert.Empty(await session.Table<HandledOrder>().Query());

            //A key stored through a handler, and an enum stored as text.
            await session.Table<HandledAccount>().CreateTable();
            var accounts = throughDatabase ? db.Table<HandledAccount>("HandledAccountCopy", schema) : session.Table<HandledAccount>("HandledAccountCopy", schema);
            await accounts.CreateTable(Cancel);
            var account = new HandledAccount { Id = new CustomerId(Guid.NewGuid()), Priority = Priority.High };
            await accounts.Insert(account, Cancel);
            await accounts.BulkInsert([new HandledAccount { Id = new CustomerId(Guid.NewGuid()), Priority = Priority.Low }], Cancel);
            Assert.Equal("High", await Scalar(connection, $"SELECT [Priority] FROM {Qualified("HandledAccountCopy", schema)} WHERE [Priority] <> 'Low'"));
            account.Previous = Priority.Normal;
            await accounts.Update(account, Cancel);
            Assert.Equal(Priority.Normal, (await accounts.QueryKey(account.Id, Cancel))!.Previous);
            await accounts.Delete(account, Cancel);
            Assert.Equal(Priority.Low, Assert.Single(await accounts.Query(Cancel)).Priority);
            Assert.Empty(await session.Table<HandledAccount>().Query());
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task An_entity_with_a_mapper_works_through_a_view(bool throughDatabase)
        {
            await using var mapped = Build(builder => builder.UseTypeMapper(ours => new Prefixing(ours)));
            var db = mapped.GetRequiredService<IDatabase>();
            await using var connection = await Open(db);
            var session = db.Use(connection);
            var view = throughDatabase ? db.Table<ViewItem>(ItemCopy, OtherSchema) : session.Table<ViewItem>(ItemCopy, OtherSchema);
            await view.CreateTable(Cancel);
            var labels = $"SELECT [Label] FROM {Qualified(ItemCopy, OtherSchema)} WHERE [Quantity] = ";

            var first = new ViewItem { Label = "x", Quantity = 1 };
            await view.Insert(first, Cancel);
            await view.BulkInsert([new ViewItem { Label = "y", Quantity = 2 }], Cancel);

            Assert.Equal("m:x", await Scalar(connection, labels + "1"));
            Assert.Equal("m:y", await Scalar(connection, labels + "2"));
            //The mapper decides by entity, so the filter object is not converted: it filters on another column.
            Assert.Equal("x", Assert.Single(await view.Query(new { Quantity = 1 }, Cancel)).Label);

            first.Label = "z";
            await view.Update(first, Cancel);
            Assert.Equal("m:z", await Scalar(connection, labels + "1"));
            await view.UpdateColumn(first, nameof(ViewItem.Label), "w", Cancel);
            Assert.Equal("m:w", await Scalar(connection, labels + "1"));
            Assert.Equal("w", (await view.QueryKey(first.Id, Cancel))!.Label);
            await Untouched();
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task A_mapped_table_serves_every_operation_of_its_database(bool otherSchema)
        {
            var schema = otherSchema ? OtherSchema : null;
            await using var mapped = Build(builder => builder.MapTable<ViewItem>("ViewMapped", schema));
            var db = mapped.GetRequiredService<IDatabase>();
            await using var connection = await Open(db);
            var session = db.Use(connection);
            var count = $"SELECT COUNT(*) FROM {Qualified("ViewMapped", schema)}";

            Assert.False(await session.Table<ViewItem>().TableExists());
            await session.Table<ViewItem>().CreateTable();
            Assert.True(await session.Table<ViewItem>().TableExists());

            var first = new ViewItem { Label = "a", Quantity = 1 };
            await db.Table<ViewItem>().Insert(first);
            var second = new ViewItem { Label = "b", Quantity = 2 };
            await session.Table<ViewItem>().Insert(second, Cancel);
            await session.Table<ViewItem>().BulkInsert([new ViewItem { Label = "c", Quantity = 3 }], Cancel);
            Assert.Equal("3", await Scalar(connection, count));

            first.Label = "a2";
            await db.Table<ViewItem>().Update(first);
            await db.Table<ViewItem>().UpdateColumn(second, nameof(ViewItem.Quantity), 20);
            await session.Table<ViewItem>().UpdateColumn(second, nameof(ViewItem.Label), "b2", Cancel);
            Assert.Equal(["a2", "b2", "c"], (await db.Table<ViewItem>().Query()).Select(i => i.Label).Order());
            Assert.Equal("a2", (await db.Table<ViewItem>().QuerySingle(new { first.Id }))!.Label);
            Assert.Equal(20, Assert.Single(await db.Table<ViewItem>().Query(new { Label = "b2" })).Quantity);
            Assert.True(await db.Table<ViewItem>().Exists(new { Label = "c" }));
            Assert.Equal(2, (await session.Table<ViewItem>().QueryKeys([first.Id, second.Id])).Count);
            Assert.Equal(3, (await Read(db.Table<ViewItem>().QueryStream(Cancel))).Count);
            Assert.Equal(3, (await db.Query<ViewItem>(await db.Table<ViewItem>().BuildSelectStatement(), null)).Count);
            await db.Table<ViewItem>().DeleteKey(first.Id);
            await session.Table<ViewItem>().Delete(second, Cancel);
            Assert.Equal("1", await Scalar(connection, count));
            await Untouched();

            //A view of the database or of its connection starts from the mapped table, and one that
            //names a table has the last word, without a schema of its own.
            Assert.Equal("c", Assert.Single(await db.Table<ViewItem>().Query(Cancel)).Label);
            Assert.Equal("c", Assert.Single(await session.Table<ViewItem>().Query(Cancel)).Label);
            var elsewhere = db.Table<ViewItem>(ItemCopy);
            await elsewhere.CreateTable(Cancel);
            await elsewhere.Insert(new ViewItem { Label = "elsewhere" }, Cancel);
            Assert.Equal("elsewhere", Assert.Single(await session.Table<ViewItem>(ItemCopy).Query(Cancel)).Label);
            Assert.Equal("1", await Scalar(connection, count));
            Assert.Equal(["also", "keep"], (await session.Table<ViewItem>("ViewItems").Query(Cancel)).Select(i => i.Label).Order());

            await session.Table<ViewItem>().DropTable();
            Assert.False(await db.Table<ViewItem>().TableExists(Cancel));
            await Untouched();
        }

        [Fact]
        public async Task Two_named_databases_map_one_entity_each_to_its_own_table()
        {
            var services = new ServiceCollection();
            fixture.AddDatabase(services, "left", Configure).MapTable<ViewItem>("ViewMappedLeft");
            fixture.AddDatabase(services, "right", Configure).MapTable<ViewItem>("ViewMappedRight", OtherSchema);
            await using var two = services.BuildServiceProvider();
            var left = two.GetRequiredKeyedService<IDatabase>("left");
            var right = two.GetRequiredKeyedService<IDatabase>("right");
            await using var leftConnection = await Open(left);
            var session = left.Use(leftConnection);
            await using var rightConnection = await Open(right);
            var on = right.Use(rightConnection);
            await session.Table<ViewItem>().CreateTable();
            await on.Table<ViewItem>().CreateTable();

            await left.Table<ViewItem>().Insert(new ViewItem { Label = "left" });
            await right.Table<ViewItem>().Insert(new ViewItem { Label = "right" });
            await on.Table<ViewItem>().BulkInsert([new ViewItem { Label = "right again" }], Cancel);

            Assert.Equal("left", Assert.Single(await left.Table<ViewItem>().Query()).Label);
            Assert.Equal(["right", "right again"], (await right.Table<ViewItem>().Query()).Select(i => i.Label).Order(StringComparer.Ordinal));
            Assert.Equal("1", await Scalar(leftConnection, $"SELECT COUNT(*) FROM {Qualified("ViewMappedLeft", null)}"));
            Assert.Equal("2", await Scalar(leftConnection, $"SELECT COUNT(*) FROM {Qualified("ViewMappedRight", OtherSchema)}"));
            //The first database again, after the second has read the same type, and the declared table.
            Assert.Equal("left", Assert.Single(await left.Table<ViewItem>().Query(Cancel)).Label);
            await Untouched();
        }

        [Fact]
        public async Task A_foreign_key_gets_a_constraint_name_of_its_own_in_each_table()
        {
            await using var connection = await Open(database);
            var session = database.Use(connection);
            await session.Table<ViewParent>().CreateTable();
            await session.Table<ViewParent>().Insert(new ViewParent { Id = "a" }, Cancel);
            await session.Table<ViewChild>().CreateTable();
            var longest = "ViewChild" + new string('n', MaxTableName - "ViewChild".Length);
            await using var mapped = Build(builder => builder.MapTable<ViewChild>("ViewChildMapped"));
            await using var mappedConnection = await Open(mapped.GetRequiredService<IDatabase>());
            var on = mapped.GetRequiredService<IDatabase>().Use(mappedConnection);
            await on.Table<ViewChild>().CreateTable();

            foreach (var name in new[] { "ViewChildCopy", longest })
            {
                var view = session.Table<ViewChild>(name);
                await view.CreateTable(Cancel);
            }

            foreach (var view in new[] { session.Table<ViewChild>(), session.Table<ViewChild>("ViewChildCopy"), session.Table<ViewChild>(longest), on.Table<ViewChild>() })
            {
                await view.Insert(new ViewChild { ParentId = "a" }, Cancel);
                await view.BulkInsert([new ViewChild { ParentId = "a" }], Cancel);
                //The referenced table is still the one the attribute names.
                await ServerRefuses(() => view.Insert(new ViewChild { ParentId = "nobody" }, Cancel));
                Assert.Equal(2, (await view.Query(Cancel)).Count);
            }

            var constraints = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var table in new[] { "ViewChildren", "ViewChildCopy", longest, "ViewChildMapped" })
                constraints[table] = (await ForeignKeyName(connection, table))!;

            Assert.Equal("FK_ViewChildren_ViewParents", constraints["ViewChildren"]);
            Assert.Equal(4, constraints.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.All(constraints.Values, name => Assert.InRange(name.Length, 1, MaxConstraintName));
            Assert.All(constraints.Values, name => Assert.StartsWith("FK_ViewChildren_ViewParents", name, StringComparison.Ordinal));
        }

        [Fact]
        public async Task A_foreign_key_in_another_schema_is_resolved_as_the_server_resolves_its_name()
        {
            await using var connection = await Open(database);
            var session = database.Use(connection);
            await session.Table<ViewParent>().CreateTable();
            await session.Table<ViewParent>().Insert(new ViewParent { Id = "default" }, Cancel);
            var parents = session.Table<ViewParent>("ViewParents", OtherSchema);
            await parents.CreateTable(Cancel);
            await parents.Insert(new ViewParent { Id = "other" }, Cancel);
            var children = session.Table<ViewChild>("ViewChildren", OtherSchema);
            await children.CreateTable(Cancel);

            var (found, missing) = UnqualifiedReferenceStaysInSchema ? ("other", "default") : ("default", "other");
            await children.Insert(new ViewChild { ParentId = found }, Cancel);
            await ServerRefuses(() => children.Insert(new ViewChild { ParentId = missing }, Cancel));
        }

        [Theory]
        [InlineData("view\"quote")]
        [InlineData("view`tick")]
        [InlineData("view'apostrophe")]
        [InlineData("view]bracket")]
        [InlineData("view[open")]
        [InlineData("view;semicolon")]
        [InlineData("view--comment")]
        [InlineData("view/*comment*/")]
        [InlineData("view with spaces")]
        [InlineData("view.dot")]
        [InlineData("a]; DROP TABLE ViewItems; --")]
        [InlineData("b`; DROP TABLE ViewItems; --")]
        [InlineData("c\"; DROP TABLE ViewItems; --")]
        [InlineData("d'; DROP TABLE ViewItems; --")]
        public async Task A_hostile_name_is_a_name_and_nothing_else(string name)
        {
            await using var connection = await Open(database);
            var session = database.Use(connection);
            var view = session.Table<ViewItem>(name);
            await view.DropTableIfExists(Cancel);
            try
            {
                await view.CreateTable(Cancel);
                Assert.True(await view.TableExists(Cancel));
                Assert.Equal(1, await TablesNamed(connection, name));

                var first = new ViewItem { Label = "a", Quantity = 1 };
                await view.Insert(first, Cancel);
                await database.Table<ViewItem>(name).BulkInsert([new ViewItem { Label = "b", Quantity = 2 }], Cancel);
                await view.UpdateColumn(first, nameof(ViewItem.Quantity), 5, Cancel);
                Assert.Equal([2, 5], (await view.Query(Cancel)).Select(i => i.Quantity).Order());
                Assert.Equal("a", (await view.QueryKey(first.Id, Cancel))!.Label);
                first.Label = "z";
                await view.Update(first, Cancel);
                Assert.Equal("z", Assert.Single(await view.Query(new { first.Id }, Cancel)).Label);
                await view.Delete(first, Cancel);
                Assert.Single(await view.Query(Cancel));
                await Untouched();
            }
            finally
            {
                await view.DropTableIfExists(CancellationToken.None);
            }

            Assert.Equal(0, await TablesNamed(connection, name));
            await Untouched();
        }

        [Fact]
        public async Task A_hostile_schema_is_a_name_and_nothing_else()
        {
            await using var connection = await Open(database);
            var session = database.Use(connection);
            var view = session.Table<ViewItem>("ViewItems", "s]\"`'; DROP TABLE ViewItems; --");

            Assert.False(await view.TableExists(Cancel));
            await ServerRefuses(() => view.CreateTable(Cancel));
            await ServerRefuses(() => view.Query(Cancel));
            await ServerRefuses(() => view.DropTable(Cancel));
            await Untouched();
        }

        private async Task Cycle<T>(DbConnection connection, bool throughDatabase, Func<string, T> make, Func<T, object>? key)
            where T : class, ILabelled
        {
            var name = typeof(T).Name + "Copy";
            await fixture.Database.Use(connection).Table<T>().CreateTable();
            var view = throughDatabase ? database.Table<T>(name, OtherSchema) : fixture.Database.Use(connection).Table<T>(name, OtherSchema);
            await view.CreateTable(Cancel);

            await view.Insert(make("one"), Cancel);
            await view.BulkInsert([make("two"), make("three")], Cancel);
            var rows = (await view.Query(Cancel)).ToDictionary(r => r.Label);
            Assert.Equal(["one", "three", "two"], rows.Keys.Order(StringComparer.Ordinal));

            var one = rows["one"];
            one.Label = "uno";
            await view.Update(one, Cancel);
            await view.UpdateColumn(rows["two"], nameof(ILabelled.Label), "dos", Cancel);
            Assert.Equal("dos", Assert.Single(await view.Query(new { Label = "dos" }, Cancel)).Label);

            if (key is null)
            {
                await view.Delete(rows["three"], Cancel);
            }
            else
            {
                Assert.Equal("uno", (await view.QueryKey(key(one), Cancel))!.Label);
                Assert.Equal(2, (await view.QueryKeys([key(one), key(rows["two"])], Cancel)).Count);
                await view.DeleteKey(key(rows["three"]), Cancel);
            }

            await view.Delete(one, Cancel);
            Assert.Equal("dos", Assert.Single(await view.Query(Cancel)).Label);
            Assert.Empty(await fixture.Database.Use(connection).Table<T>().Query());
        }

        //The default table of ViewItem, read through a connection that knows no mapping.
        private async Task Untouched()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var rows = await session.Table<ViewItem>().Query();
            Assert.Equal(["also:8", "keep:7"], rows.Select(r => $"{r.Label}:{r.Quantity}").Order(StringComparer.Ordinal));
        }

        private async Task ServerRefuses(Func<Task> operation)
        {
            var refused = await Record.ExceptionAsync(operation);
            Assert.NotNull(refused);
            Assert.IsType(fixture.ServerExceptionType, refused);
        }

        private static async Task<List<T>> Read<T>(IAsyncEnumerable<T> rows)
        {
            var read = new List<T>();
            await foreach (var row in rows)
                read.Add(row);
            return read;
        }

        private static string Qualified(string table, string? schema) => schema is null ? $"[{table}]" : $"[{schema}].[{table}]";

        private static async Task<DbConnection> Open(IDatabase database)
        {
            var session = await database.OpenSession(Cancel);
            return session.Connection;
        }

        private static async Task Execute(DbConnection connection, string sql)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(Cancel);
        }

        //Raw SQL: what the table holds, past every handler.
        private async Task<string?> Scalar(DbConnection connection, string sql)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = TestSql.Quote(fixture, sql);
            return Convert.ToString(await command.ExecuteScalarAsync(Cancel), CultureInfo.InvariantCulture);
        }

        private static async Task<int> TablesNamed(DbConnection connection, string name)
        {
            await using var command = Catalog(connection, "SELECT COUNT(*) FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_NAME = @name", name);
            return Convert.ToInt32(await command.ExecuteScalarAsync(Cancel), CultureInfo.InvariantCulture);
        }

        private static async Task<string?> ForeignKeyName(DbConnection connection, string table)
        {
            await using var command = Catalog(connection, "SELECT CONSTRAINT_NAME FROM INFORMATION_SCHEMA.TABLE_CONSTRAINTS WHERE CONSTRAINT_TYPE = 'FOREIGN KEY' AND TABLE_NAME = @name", table);
            return (string?)await command.ExecuteScalarAsync(Cancel);
        }

        private static DbCommand Catalog(DbConnection connection, string sql, string name)
        {
            var command = connection.CreateCommand();
            command.CommandText = sql;
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@name";
            parameter.Value = name;
            command.Parameters.Add(parameter);
            return command;
        }

        private void Configure(DatabaseOptions options) => options.ConnectionString = fixture.ConnectionString;

        private ServiceProvider Build(Action<IDatabaseBuilder> configure)
        {
            var services = new ServiceCollection();
            configure(fixture.AddDatabase(services, null, Configure));
            return services.BuildServiceProvider();
        }

        private async Task DropAll()
        {
            await using var connection = await fixture.OpenAsync();
            var longest = "ViewChild" + new string('n', MaxTableName - "ViewChild".Length);

            //The children first: their foreign keys hold the parents.
            await Drop<ViewChild>(connection, "ViewChildren", "ViewChildCopy", "ViewChildMapped", longest);
            await Drop<ViewParent>(connection, "ViewParents");
            await Drop<ViewItem>(connection, "ViewItems", ItemCopy, "ViewMapped", "ViewMappedLeft", "ViewMappedRight");
            await Drop<ViewTagged>(connection, "ViewTagged", "ViewTaggedCopy");
            await Drop<ViewSelf>(connection, "ViewSelf", "ViewSelfCopy");
            await Drop<ViewGuid>(connection, "ViewGuids", "ViewGuidCopy");
            await Drop<ViewCode>(connection, "ViewCodes", "ViewCodeCopy");
            await Drop<ViewPair>(connection, "ViewPairs", "ViewPairCopy");
            await Drop<HandledOrder>(connection, "HandledOrders", "HandledOrderCopy");
            await Drop<HandledAccount>(connection, "HandledAccounts", "HandledAccountCopy");
        }

        //Each name in the other schema first, then in the default one.
        private async Task Drop<T>(DbConnection connection, params string[] names)
        {
            foreach (var name in names)
            {
                await fixture.Database.Use(connection).Table<T>(name, OtherSchema).DropTableIfExists(CancellationToken.None);
                await fixture.Database.Use(connection).Table<T>(name).DropTableIfExists(CancellationToken.None);
            }
        }

        private static HandledOrder Order(string contact, decimal total) => new()
        {
            Contact = new Email(contact),
            Backup = new Email("backup." + contact),
            Total = new Money(total),
            Discount = new Money(0.5m),
            Customer = new CustomerId(Guid.NewGuid()),
            Parent = new OrderId(42),
        };

        private static void AssertSame(HandledOrder expected, HandledOrder? actual)
        {
            Assert.NotNull(actual);
            Assert.Equal(
                [expected.Id, expected.Contact, expected.Backup, expected.Total, expected.Discount, expected.Customer, expected.Referrer, expected.Parent],
                new object?[] { actual.Id, actual.Contact, actual.Backup, actual.Total, actual.Discount, actual.Customer, actual.Referrer, actual.Parent });
        }

        private sealed class Prefixing(TypeMapper inner) : DelegatingTypeMapper(inner)
        {
            private readonly Prefix prefix = new();

            public override TypeHandler? GetHandler(ColumnDescriptor column)
                => column.Property.DeclaringType == typeof(ViewItem) && column.Name == nameof(ViewItem.Label) ? prefix : base.GetHandler(column);
        }

        private sealed class Prefix : TypeHandler<string, string>
        {
            public override string ToStored(string value) => "m:" + value;

            public override string FromStored(string value) => value[2..];
        }
    }
}
