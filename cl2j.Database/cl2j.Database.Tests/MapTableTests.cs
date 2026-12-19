using System.Data.Common;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using cl2j.Database.Exceptions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     <c>MapTable</c> names the table a type lives in for one database. The order is: the view,
    ///     then <c>MapTable</c>, then <c>[Table]</c>, then the type name. See issue #152.
    /// </summary>
    public class MapTableTests
    {
        private static IDatabaseBuilder Register(IServiceCollection services, string? name = null, Func<ICommandBuilder>? commandBuilder = null)
            => services.AddDatabaseProvider(
                name,
                options => options.ConnectionString = "recording",
                commandBuilder ?? (() => new TestProviderCommandBuilder()),
                (options, builder, logger) => new RecordingDatabase(builder, options, logger));

        private static RecordingDatabase Database(Action<IDatabaseBuilder> configure)
        {
            var services = new ServiceCollection();
            configure(Register(services));
            return (RecordingDatabase)services.BuildServiceProvider().GetRequiredService<IDatabase>();
        }

        private static Task<string> Select<T>(RecordingDatabase database)
            => database.Use(database.Open()).Table<T>().BuildSelectStatement(cancellationToken: TestContext.Current.CancellationToken);

        private static async Task<string> Select<T>(DatabaseTable<T> view)
            => await view.BuildSelectStatement(cancellationToken: TestContext.Current.CancellationToken);

        [Fact]
        public async Task A_mapped_type_lives_in_the_mapped_table()
        {
            var database = Database(b => b.MapTable<Parcel>("Parcels_eu", "eu"));

            Assert.Contains("FROM `eu`.`Parcels_eu`", await Select<Parcel>(database), StringComparison.Ordinal);
        }

        [Fact]
        public async Task A_mapping_without_a_schema_inherits_none()
        {
            var database = Database(b => b.MapTable<Parcel>("Parcels_eu"));

            var statement = await Select<Parcel>(database);

            Assert.Contains("FROM `Parcels_eu`", statement, StringComparison.Ordinal);
            Assert.DoesNotContain("sales", statement, StringComparison.Ordinal);
        }

        [Fact]
        public async Task The_view_wins_over_the_mapping_which_wins_over_the_attribute_which_wins_over_the_type_name()
        {
            var plain = Database(_ => { });
            var mapped = Database(b => b.MapTable<Parcel>("Mapped", "map").MapTable<Crate>("MappedCrate"));

            Assert.Contains("FROM `Crate`", await Select<Crate>(plain), StringComparison.Ordinal);
            Assert.Contains("FROM `sales`.`Parcels`", await Select<Parcel>(plain), StringComparison.Ordinal);
            Assert.Contains("FROM `map`.`Mapped`", await Select<Parcel>(mapped), StringComparison.Ordinal);
            Assert.Contains("FROM `MappedCrate`", await Select<Crate>(mapped), StringComparison.Ordinal);
            Assert.Contains("FROM `map`.`Mapped`", await Select(mapped.Table<Parcel>()), StringComparison.Ordinal);

            //Over the mapping, and nothing of it inherited.
            var view = await Select(mapped.Table<Parcel>("Viewed"));
            Assert.Contains("FROM `Viewed`", view, StringComparison.Ordinal);
            Assert.DoesNotContain("map", view, StringComparison.Ordinal);
            Assert.Contains("FROM `v`.`Viewed`", await Select(mapped.Use(mapped.Open()).Table<Parcel>("Viewed", "v")), StringComparison.Ordinal);
        }

        [Fact]
        public async Task A_mapping_is_for_the_exact_type()
        {
            var database = Database(b => b.MapTable<Parcel>("Mapped"));

            Assert.DoesNotContain("Mapped", await Select<DerivedParcel>(database), StringComparison.Ordinal);
        }

        [Fact]
        public async Task Each_database_has_its_own_mappings()
        {
            var services = new ServiceCollection();
            Register(services).MapTable<Parcel>("Default");
            Register(services, "europe").MapTable<Parcel>("Europe");
            Register(services, "asia").MapTable<Parcel>("Asia");
            Register(services, "plain");
            using var provider = services.BuildServiceProvider();

            Task<string> Statement(string? name) => Select<Parcel>(((RecordingDatabase)(name is null
                ? provider.GetRequiredService<IDatabase>()
                : provider.GetRequiredKeyedService<IDatabase>(name))));

            Assert.Contains("FROM `Default`", await Statement(null), StringComparison.Ordinal);
            Assert.Contains("FROM `Europe`", await Statement("europe"), StringComparison.Ordinal);
            Assert.Contains("FROM `Asia`", await Statement("asia"), StringComparison.Ordinal);
            Assert.Contains("FROM `sales`.`Parcels`", await Statement("plain"), StringComparison.Ordinal);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("named")]
        public void A_type_is_mapped_once_per_database(string? name)
        {
            var builder = Register(new ServiceCollection(), name).MapTable<Parcel>("First");

            var exception = Assert.Throws<InvalidOperationException>(() => builder.MapTable<Parcel>("Second"));

            Assert.Contains(nameof(Parcel), exception.Message, StringComparison.Ordinal);
            Assert.Contains(name ?? "default", exception.Message, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData(null, null, "name")]
        [InlineData("", null, "name")]
        [InlineData(" ", null, "name")]
        [InlineData("Mapped", "", "schema")]
        [InlineData("Mapped", "\t", "schema")]
        public void A_blank_name_or_schema_is_refused_at_registration(string? name, string? schema, string parameter)
        {
            var builder = Register(new ServiceCollection());

            Assert.ThrowsAny<ArgumentException>(() => builder.MapTable<Parcel>(name!, schema)).AssertParameter(parameter);
        }

        [Fact]
        public void A_mapping_needs_a_builder()
        {
            Assert.Throws<ArgumentNullException>(() => ((IDatabaseBuilder)null!).MapTable<Parcel>("Mapped"));
        }

        [Fact]
        public void A_mapping_needs_a_command_builder_that_can_serve_it()
        {
            var services = new ServiceCollection();
            Register(services, commandBuilder: () => ForeignCommandBuilder.Around(new TestProviderCommandBuilder())).MapTable<Parcel>("Mapped");
            using var provider = services.BuildServiceProvider();

            var exception = Assert.Throws<DatabaseException>(() => provider.GetRequiredService<ICommandBuilder>());

            Assert.Contains("table mapping", exception.Message, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task A_command_builder_that_does_not_derive_from_the_base_class_serves_the_default_table_only()
        {
            var database = new RecordingDatabase(ForeignCommandBuilder.Around(new TestProviderCommandBuilder()));
            var token = TestContext.Current.CancellationToken;

            await database.Table<Parcel>().Query(token);
            var exception = await Assert.ThrowsAsync<DatabaseException>(() => database.Table<Parcel>("Archive").Query(token));

            Assert.Contains(nameof(RelationalCommandBuilder), exception.Message, StringComparison.Ordinal);
            Assert.Single(database.Connections.SelectMany(c => c.Commands));
        }

        public static TheoryData<string> StatementOperations => ["TableExists", "DropTable", "CreateTable", "Insert", "Update", "UpdateColumn", "Delete", "Query", "QueryFiltered", "QueryStream", "QueryKey", "QueryKeys", "BuildSelectStatement"];

        [Theory]
        [MemberData(nameof(StatementOperations))]
        public async Task A_provider_that_changes_a_statement_by_type_only_cannot_move_it(string operation)
        {
            var database = new RecordingDatabase(new TypeStatementOverrides()) { Configure = c => c.ScalarResult = 1 };
            var token = TestContext.Current.CancellationToken;

            Task Run(DatabaseTable<Parcel> view) => operation switch
            {
                "TableExists" => view.TableExists(token),
                "DropTable" => view.DropTable(token),
                "CreateTable" => view.CreateTable(token),
                "Insert" => view.Insert(new Parcel(), token),
                "Update" => view.Update(new Parcel(), token),
                "UpdateColumn" => view.UpdateColumn(new Parcel(), "Label", "a", token),
                "Delete" => view.Delete(new Parcel(), token),
                "Query" => view.Query(token),
                "QueryFiltered" => view.Query(new { Label = "a" }, token),
                "QueryStream" => Task.Run(async () => { await foreach (var _ in view.QueryStream(token)) { } }, token),
                "QueryKey" => view.QueryKey(1, token),
                "QueryKeys" => view.QueryKeys([1], token),
                _ => view.BuildSelectStatement(cancellationToken: token),
            };

            await Run(database.Table<Parcel>());
            var sent = database.Connections.SelectMany(c => c.Commands).Count();

            var exception = await Assert.ThrowsAsync<DatabaseException>(() => Run(database.Table<Parcel>("Archive")));

            Assert.Contains(nameof(TypeStatementOverrides), exception.Message, StringComparison.Ordinal);
            Assert.Equal(sent, database.Connections.SelectMany(c => c.Commands).Count());
        }

        [Fact]
        public async Task Only_the_statement_a_provider_changed_by_type_is_refused()
        {
            var builder = new InsertByTypeOnly();
            var database = new RecordingDatabase(builder);
            var token = TestContext.Current.CancellationToken;

            await database.Table<Parcel>("Archive").Query(token);
            await database.Table<Parcel>().Insert(new Parcel(), token);
            await Assert.ThrowsAsync<DatabaseException>(() => database.Table<Parcel>("Archive").Insert(new Parcel(), token));

            Assert.Equal(1, builder.Calls);
        }

        [Fact]
        public async Task A_provider_that_changes_both_statements_serves_both_tables()
        {
            var database = new RecordingDatabase(new InsertByBoth());
            var token = TestContext.Current.CancellationToken;

            await database.Table<Parcel>().Insert(new Parcel(), token);
            await database.Table<Parcel>("Archive").Insert(new Parcel(), token);

            Assert.All(database.Connections.SelectMany(c => c.Commands), c => Assert.EndsWith("/*both*/", c.CommandText, StringComparison.Ordinal));
        }

        [Fact]
        public async Task A_provider_with_a_bulk_insert_of_its_own_cannot_move_it()
        {
            var database = new RecordingDatabase(new OwnBulkInsert());
            var token = TestContext.Current.CancellationToken;

            await database.Table<Parcel>().BulkInsert([new Parcel()], token);
            await Assert.ThrowsAsync<DatabaseException>(() => database.Table<Parcel>("Archive").BulkInsert([new Parcel()], token));
        }
    }
}
