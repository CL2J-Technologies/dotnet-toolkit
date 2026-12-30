using System.Globalization;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Domain;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     A string key is compared whole: a value never reaches the row whose key holds another
    ///     character, even one that looks like it or that stands where the code page has none.
    /// </summary>
    public abstract class KeyCharacterTestsBase(IDatabaseFixture fixture) : IAsyncLifetime
    {
        private const string Accented = "\u00e9";
        private const string Plain = "plain";

        private ServiceProvider provider = null!;
        private IDatabase database = null!;

        /// <summary>True when the collation of the server may hold two of the pairs equal by itself.</summary>
        protected virtual bool CollationMayHoldEqual => false;

        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        /// <summary>A value asked for, and the other value stored.</summary>
        public static TheoryData<string, string> Pairs => new()
        {
            { "\u0101dmin", "admin" },
            { "O\u02bcNeil", "O'Neil" },
            { "a\u6587", "a?" },
        };

        public async ValueTask InitializeAsync()
        {
            var services = new ServiceCollection();
            fixture.AddDatabase(services, null, o => o.ConnectionString = fixture.ConnectionString).AddTypeHandler(new EmailHandler());
            provider = services.BuildServiceProvider();
            database = provider.GetRequiredService<IDatabase>();

            await DropTables(Cancel);
            await database.Table<KeyCharRow>().CreateTable(Cancel);
            await database.Table<KeyPairRow>().CreateTable(Cancel);
            await database.Table<KeyMailRow>().CreateTable(Cancel);
        }

        public async ValueTask DisposeAsync()
        {
            await DropTables(CancellationToken.None);
            await provider.DisposeAsync();
            GC.SuppressFinalize(this);
        }

        private async Task DropTables(CancellationToken cancellationToken)
        {
            await database.Table<KeyCharRow>().DropTableIfExists(cancellationToken);
            await database.Table<KeyPairRow>().DropTableIfExists(cancellationToken);
            await database.Table<KeyMailRow>().DropTableIfExists(cancellationToken);
        }

        private static KeyCharRow Row(string key, string label = "kept") => new() { Id = key, Code = key, Label = label };

        private async Task Store(params string[] keys)
        {
            foreach (var key in keys)
                await database.Table<KeyCharRow>().Insert(Row(key), Cancel);
        }

        //Stores the row of the other key, then asks the server what its own column holds equal to the
        //value asked for: a pair it holds equal by itself tells nothing about what is sent.
        private async Task StoreUnlessTheCollationHoldsThemEqual(string asked, string stored)
        {
            await Store(stored);

            //Asked through the driver alone, so that nothing of the library types the parameter.
            await using var connection = await fixture.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = TestSql.Quote(connection, "SELECT COUNT(*) FROM [KeyCharRows] WHERE [Id] = @asked");
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@asked";
            parameter.Value = asked;
            command.Parameters.Add(parameter);
            if (Convert.ToInt32(await command.ExecuteScalarAsync(Cancel), CultureInfo.InvariantCulture) == 0)
                return;

            Assert.True(CollationMayHoldEqual, $"The server holds '{asked}' and '{stored}' equal.");
            Assert.Skip("The collation of the column holds the two equal.");
        }

        private async Task AssertKept(string key)
            => Assert.Equal("kept", Assert.Single(await database.Table<KeyCharRow>().Query(Cancel), r => r.Id == key).Label);

        [Theory]
        [MemberData(nameof(Pairs))]
        public async Task A_key_lookup_returns_no_row_of_another_key(string asked, string stored)
        {
            await StoreUnlessTheCollationHoldsThemEqual(asked, stored);
            await Store(Accented, Plain);
            var view = database.Table<KeyCharRow>();
            await using var connection = await database.CreateConnection();

            Assert.Null(await view.QueryKey(asked, Cancel));
            Assert.Null(await connection.QueryKey<KeyCharRow>(asked));
            var several = await view.QueryKeys([asked, Accented, Plain], Cancel);
            var fromConnection = await connection.QueryKeys<KeyCharRow>(new object[] { asked, Accented, Plain });
            var fromDatabase = await database.QueryKeys<KeyCharRow>([asked, Accented, Plain]);

            string[] expected = [Plain, Accented];
            Assert.Equal(expected, several.Select(r => r.Id).Order(StringComparer.Ordinal));
            Assert.Equal(expected, fromConnection.Select(r => r.Id).Order(StringComparer.Ordinal));
            Assert.Equal(expected, fromDatabase.Select(r => r.Id).Order(StringComparer.Ordinal));
        }

        [Theory]
        [MemberData(nameof(Pairs))]
        public async Task An_update_changes_no_row_of_another_key(string asked, string stored)
        {
            await StoreUnlessTheCollationHoldsThemEqual(asked, stored);
            var view = database.Table<KeyCharRow>();
            await using var connection = await database.CreateConnection();

            var updated = await view.Update(Row(asked, "changed"), Cancel);
            await view.UpdateColumn(Row(asked), nameof(KeyCharRow.Label), "changed", Cancel);
            await connection.Update(Row(asked, "changed"));
            await connection.UpdateColumn(Row(asked), nameof(KeyCharRow.Label), "changed");
            await database.Update(Row(asked, "changed"));
            await database.Update(Row(asked), nameof(KeyCharRow.Label), "changed");

            Assert.Equal(0, updated);
            await AssertKept(stored);
        }

        [Theory]
        [MemberData(nameof(Pairs))]
        public async Task A_delete_removes_no_row_of_another_key(string asked, string stored)
        {
            await StoreUnlessTheCollationHoldsThemEqual(asked, stored);
            var view = database.Table<KeyCharRow>();
            await using var connection = await database.CreateConnection();

            Assert.Equal(0, await view.DeleteKey(asked, Cancel));
            Assert.Equal(0, await view.Delete(Row(asked), Cancel));
            await connection.DeleteKey<KeyCharRow>(asked);
            await connection.Delete(Row(asked));
            await database.DeleteKey<KeyCharRow>(asked);

            await AssertKept(stored);
        }

        //Raw SQL takes its parameters from the properties of the object, keys included.
        [Theory]
        [MemberData(nameof(Pairs))]
        public async Task Raw_sql_given_an_entity_reaches_no_row_of_another_key(string asked, string stored)
        {
            await StoreUnlessTheCollationHoldsThemEqual(asked, stored);
            await using var connection = await database.CreateConnection();

            var found = await connection.Query<KeyCharRow>(
                TestSql.Quote(connection, "SELECT [Id],[Code],[Label] FROM [KeyCharRows] WHERE [Id] = @Id"), Row(asked));
            var changed = await connection.Execute(
                TestSql.Quote(connection, "UPDATE [KeyCharRows] SET [Label] = 'changed' WHERE [Id] = @Id"), Row(asked));

            Assert.Empty(found);
            Assert.Equal(0, changed);
            await AssertKept(stored);
        }

        [Theory]
        [MemberData(nameof(Pairs))]
        public async Task A_filter_on_the_key_returns_no_row_of_another_value(string asked, string stored)
        {
            await StoreUnlessTheCollationHoldsThemEqual(asked, stored);
            var view = database.Table<KeyCharRow>();

            Assert.Empty(await view.Query(new { Id = asked }, Cancel));
            Assert.Empty(await view.Query(Row(asked), Cancel));
            Assert.Null(await view.QuerySingle(new { Id = asked }, Cancel));
            Assert.False(await view.Exists(new { Id = asked }, Cancel));
        }

        //The server converts what is written to the column, so this may be refused as a duplicate:
        //what matters is that the row of the other key stays as it is.
        [Theory]
        [MemberData(nameof(Pairs))]
        public async Task A_write_of_a_new_row_leaves_the_row_of_another_key(string asked, string stored)
        {
            await StoreUnlessTheCollationHoldsThemEqual(asked, stored);
            var view = database.Table<KeyCharRow>();

            await Record.ExceptionAsync(() => view.Insert(Row(asked, "changed"), Cancel));

            await AssertKept(stored);
        }

        [Theory]
        [MemberData(nameof(Pairs))]
        public async Task A_composite_key_reaches_no_row_of_another_key(string asked, string stored)
        {
            await StoreUnlessTheCollationHoldsThemEqual(asked, stored);
            var view = database.Table<KeyPairRow>();
            await view.Insert(new KeyPairRow { Left = stored, Right = "x", Label = "kept" }, Cancel);
            var other = new KeyPairRow { Left = asked, Right = "x", Label = "changed" };

            Assert.Equal(0, await view.Update(other, Cancel));
            await view.UpdateColumn(other, nameof(KeyPairRow.Label), "changed", Cancel);
            Assert.Equal(0, await view.Delete(other, Cancel));

            Assert.Equal("kept", Assert.Single(await view.Query(Cancel)).Label);
        }

        [Theory]
        [MemberData(nameof(Pairs))]
        public async Task A_key_stored_as_a_string_by_its_handler_reaches_no_row_of_another_key(string asked, string stored)
        {
            await StoreUnlessTheCollationHoldsThemEqual(asked, stored);
            var view = database.Table<KeyMailRow>();
            await view.Insert(new KeyMailRow { Id = new Email(stored), Label = "kept" }, Cancel);

            Assert.Null(await view.QueryKey(new Email(asked), Cancel));
            Assert.Null(await view.QueryKey(asked, Cancel));
            Assert.Empty(await view.QueryKeys([new Email(asked)], Cancel));
            Assert.Equal(0, await view.DeleteKey(new Email(asked), Cancel));

            Assert.Single(await view.Query(Cancel));
        }

        [Fact]
        public async Task A_key_outside_ascii_is_still_found_changed_and_deleted()
        {
            await Store(Accented);
            var view = database.Table<KeyCharRow>();

            Assert.NotNull(await view.QueryKey(Accented, Cancel));
            Assert.Single(await view.QueryKeys([Accented], Cancel));
            Assert.Single(await view.Query(new { Code = Accented }, Cancel));
            Assert.Equal(1, await view.Update(Row(Accented, "changed"), Cancel));
            await view.UpdateColumn(Row(Accented), nameof(KeyCharRow.Label), "column", Cancel);
            Assert.Equal("column", (await view.QueryKey(Accented, Cancel))!.Label);
            Assert.Equal(1, await view.DeleteKey(Accented, Cancel));
        }
    }

    [Table("KeyCharRows")]
    public sealed class KeyCharRow
    {
        [Column(Key = KeyType.Key, Length = 40)]
        public string Id { get; set; } = string.Empty;

        [Column(TypeName = "varchar(40)")]
        public string Code { get; set; } = string.Empty;

        [Column(Length = 40)]
        public string Label { get; set; } = string.Empty;
    }

    [Table("KeyPairRows")]
    public sealed class KeyPairRow
    {
        [Column(Key = KeyType.Key, Length = 40)]
        public string Left { get; set; } = string.Empty;

        [Column(Key = KeyType.Key, Length = 40)]
        public string Right { get; set; } = string.Empty;

        [Column(Length = 40)]
        public string Label { get; set; } = string.Empty;
    }

    [Table("KeyMailRows")]
    public sealed class KeyMailRow
    {
        [Column(Key = KeyType.Key, Length = 40)]
        public Email Id { get; set; } = null!;

        [Column(Length = 40)]
        public string Label { get; set; } = string.Empty;
    }
}
