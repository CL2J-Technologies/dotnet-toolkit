using cl2j.Database.DataAnnotations;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     Keys of each type that makes sense as one, read by key, by keys and by example; and a
    ///     nested public class, which a reader has to name as <c>Outer.Inner</c>, not
    ///     <c>Namespace.Name</c>.
    ///
    ///     <para>
    ///     The half of the original class that reads tables the library did not create stays with
    ///     SQL Server (see <c>TypeKeyAndForeignTableTests</c> in its test project): it is raw SQL
    ///     casts to SQL Server's column types and the exact conversions of SqlClient's getters,
    ///     neither of which a provider shares. A provider writes the equivalent against its own
    ///     types. No hook is needed here: the key tests use only the library's own DDL, and a Guid
    ///     key is the server's to generate on every provider.
    ///     </para>
    /// </summary>
    public abstract class TypeKeyAndForeignTableTestsBase(IDatabaseFixture fixture)
    {
        /// <summary>The fixture the derived class was built with.</summary>
        protected IDatabaseFixture Fixture => fixture;

        [Fact]
        public async Task An_int_key_is_read_by_key_by_keys_and_by_example()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<IdentityKeyedRow>().DropTableIfExists(CancellationToken.None);
            await session.Table<IdentityKeyedRow>().CreateTable();
            try
            {
                var first = await session.Table<IdentityKeyedRow>().Insert<int>(new IdentityKeyedRow { Label = "one" });
                var second = await session.Table<IdentityKeyedRow>().Insert<int>(new IdentityKeyedRow { Label = "two" });

                Assert.Equal("two", (await session.Table<IdentityKeyedRow>().QueryKey(second))!.Label);
                Assert.Equal("one", Assert.Single(await session.Table<IdentityKeyedRow>().Query(new { Id = first })).Label);
                Assert.Equal(2, (await session.Table<IdentityKeyedRow>().QueryKeys([first, second])).Count);
                Assert.Null(await session.Table<IdentityKeyedRow>().QueryKey(second + 1));
            }
            finally
            {
                await session.Table<IdentityKeyedRow>().DropTableIfExists(CancellationToken.None);
            }
        }

        [Fact]
        public async Task A_long_key_is_read_by_key_by_keys_and_by_example()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<LongKeyRow>().DropTableIfExists(CancellationToken.None);
            await session.Table<LongKeyRow>().CreateTable();
            try
            {
                var first = await session.Table<LongKeyRow>().Insert<long>(new LongKeyRow { Label = "one" });
                var second = await session.Table<LongKeyRow>().Insert<long>(new LongKeyRow { Label = "two" });

                Assert.Equal("two", (await session.Table<LongKeyRow>().QueryKey(second))!.Label);
                Assert.Equal("one", Assert.Single(await session.Table<LongKeyRow>().Query(new { Id = first })).Label);
                Assert.Equal(2, (await session.Table<LongKeyRow>().QueryKeys([first, second])).Count);
            }
            finally
            {
                await session.Table<LongKeyRow>().DropTableIfExists(CancellationToken.None);
            }
        }

        [Fact]
        public async Task A_Guid_key_is_read_by_key_by_keys_and_by_example()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<GuidKeyRow>().DropTableIfExists(CancellationToken.None);
            await session.Table<GuidKeyRow>().CreateTable();
            try
            {
                await session.Table<GuidKeyRow>().Insert(new GuidKeyRow { Label = "one" });
                await session.Table<GuidKeyRow>().Insert(new GuidKeyRow { Label = "two" });
                var rows = await session.Table<GuidKeyRow>().Query();
                var two = rows.Single(r => r.Label == "two").Id;
                var one = rows.Single(r => r.Label == "one").Id;

                Assert.Equal("two", (await session.Table<GuidKeyRow>().QueryKey(two))!.Label);
                Assert.Equal("one", Assert.Single(await session.Table<GuidKeyRow>().Query(new { Id = one })).Label);
                Assert.Equal(2, (await session.Table<GuidKeyRow>().QueryKeys([one, two])).Count);
                Assert.Null(await session.Table<GuidKeyRow>().QueryKey(Guid.NewGuid()));
            }
            finally
            {
                await session.Table<GuidKeyRow>().DropTableIfExists(CancellationToken.None);
            }
        }

        [Fact]
        public async Task A_string_key_is_read_by_key_by_keys_and_by_example()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<PlainKeyedRow>().DropTableIfExists(CancellationToken.None);
            await session.Table<PlainKeyedRow>().CreateTable();
            try
            {
                await session.Table<PlainKeyedRow>().Insert(new PlainKeyedRow { Code = "a-1", Label = "one" });
                await session.Table<PlainKeyedRow>().BulkInsert(new[] { new PlainKeyedRow { Code = "b-2", Label = "two" } });

                Assert.Equal("one", (await session.Table<PlainKeyedRow>().QueryKey("a-1"))!.Label);
                Assert.Equal("two", Assert.Single(await session.Table<PlainKeyedRow>().Query(new { Code = "b-2" })).Label);
                Assert.Equal(2, (await session.Table<PlainKeyedRow>().QueryKeys(["a-1", "b-2"])).Count);
                Assert.Null(await session.Table<PlainKeyedRow>().QueryKey("c-3"));
            }
            finally
            {
                await session.Table<PlainKeyedRow>().DropTableIfExists(CancellationToken.None);
            }
        }

        [Fact]
        public async Task A_Guid_key_the_caller_supplies_is_not_what_the_server_stores()
        {
            //Pinned: a Guid key is left to the server (DEFAULT NEWID()), for Insert and BulkInsert
            //alike, so a Guid set on the property is ignored. Nothing fails, which is the reason to
            //have the test.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<GuidKeyRow>().DropTableIfExists(CancellationToken.None);
            await session.Table<GuidKeyRow>().CreateTable();
            try
            {
                var supplied = Guid.NewGuid();

                await session.Table<GuidKeyRow>().Insert(new GuidKeyRow { Id = supplied, Label = "x" });

                Assert.NotEqual(supplied, Assert.Single(await session.Table<GuidKeyRow>().Query()).Id);
            }
            finally
            {
                await session.Table<GuidKeyRow>().DropTableIfExists(CancellationToken.None);
            }
        }

        [Fact]
        public async Task A_nested_public_class_is_read_like_any_other()
        {
            //A reader names the entity, and a nested class is not Namespace.Name: this is the case
            //that failed while KeyAndJsonFixTests was written, when the reader was compiled at run time.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<NestedRow>().DropTableIfExists(CancellationToken.None);
            await session.Table<NestedRow>().CreateTable();
            try
            {
                await session.Table<NestedRow>().Insert(new NestedRow { Label = "nested" });

                Assert.Equal("nested", Assert.Single(await session.Table<NestedRow>().Query()).Label);
            }
            finally
            {
                await session.Table<NestedRow>().DropTableIfExists(CancellationToken.None);
            }
        }

        [Table("NestedRow")]
        public sealed class NestedRow
        {
            [Column(Name = "Id", Key = KeyType.Key)]
            public int Id { get; set; }

            [Column(Name = "Label", Length = 20)]
            public string Label { get; set; } = string.Empty;
        }
    }
}
