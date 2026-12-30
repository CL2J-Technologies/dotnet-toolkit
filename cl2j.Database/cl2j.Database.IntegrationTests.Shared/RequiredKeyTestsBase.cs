using cl2j.Database.DataAnnotations;
using cl2j.Database.Keys;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     A key marked <c>Required</c>, against a real server: the table is created, a row inserted
    ///     and read back. A single key the server does not supply is declared <c>NOT NULL</c> with its
    ///     key, and <c>Required</c> used to add a second <c>NOT NULL</c>, which a server may refuse.
    ///     Each test creates its own table, so that one shape failing does not hide another.
    /// </summary>
    public abstract class RequiredKeyTestsBase(IDatabaseFixture fixture)
    {
        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        //Creates the table, runs the test, drops the table.
        private async Task With<T>(Func<System.Data.Common.DbConnection, Task> test)
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<T>().DropTableIfExists(Cancel);
            await session.Table<T>().CreateTable(Cancel);
            try
            {
                await test(connection);
            }
            finally
            {
                await session.Table<T>().DropTableIfExists(CancellationToken.None);
            }
        }

        [Fact]
        public Task A_required_Guid_key_supplied_by_the_caller_round_trips()
            => With<RkCallerGuidRow>(async connection =>
            {
                var id = Guid.NewGuid();

                await fixture.Database.Use(connection).Table<RkCallerGuidRow>().Insert(new RkCallerGuidRow { Id = id, Label = "guid" }, Cancel);

                Assert.Equal("guid", (await fixture.Database.Use(connection).Table<RkCallerGuidRow>().QueryKey(id, Cancel))!.Label);
            });

        [Fact]
        public Task A_required_int_key_the_caller_supplies_round_trips()
            => With<RkKeyCallerIntRow>(async connection =>
            {
                await fixture.Database.Use(connection).Table<RkKeyCallerIntRow>().Insert(new RkKeyCallerIntRow { Id = 42, Label = "forty-two" }, Cancel);

                Assert.Equal("forty-two", (await fixture.Database.Use(connection).Table<RkKeyCallerIntRow>().QueryKey(42, Cancel))!.Label);
            });

        [Fact]
        public Task A_required_string_key_declared_as_a_plain_key_round_trips()
            => With<RkStringKeyRow>(async connection =>
            {
                await fixture.Database.Use(connection).Table<RkStringKeyRow>().Insert(new RkStringKeyRow { Code = "abc", Label = "string" }, Cancel);

                Assert.Equal("string", (await fixture.Database.Use(connection).Table<RkStringKeyRow>().QueryKey("abc", Cancel))!.Label);
            });

        [Fact]
        public Task A_composite_key_whose_parts_are_required_round_trips()
            => With<RkCompositeRow>(async connection =>
            {
                await fixture.Database.Use(connection).Table<RkCompositeRow>().Insert(new RkCompositeRow { Batch = 1, Code = "abc", Label = "composite" }, Cancel);

                var read = Assert.Single(await fixture.Database.Use(connection).Table<RkCompositeRow>().Query(new { Batch = 1, Code = "abc" }, Cancel));
                Assert.Equal("composite", read.Label);
            });
    }

    [Table("RkCallerGuid")]
    public sealed class RkCallerGuidRow
    {
        [Column(KeySource = KeySource.Caller, Required = true)]
        public Guid Id { get; set; }

        [Column(Length = 50)]
        public string Label { get; set; } = string.Empty;
    }

    [Table("RkKeyCallerInt")]
    public sealed class RkKeyCallerIntRow
    {
        [Column(IsKey = true, KeySource = KeySource.Caller, Required = true)]
        public int Id { get; set; }

        [Column(Length = 50)]
        public string Label { get; set; } = string.Empty;
    }

    [Table("RkStringKey")]
    public sealed class RkStringKeyRow
    {
        [Column(IsKey = true, Required = true, Length = 20)]
        public string Code { get; set; } = string.Empty;

        [Column(Length = 50)]
        public string Label { get; set; } = string.Empty;
    }

    [Table("RkComposite")]
    public sealed class RkCompositeRow
    {
        [Column(IsKey = true, Required = true)]
        public int Batch { get; set; }

        [Column(IsKey = true, Required = true, Length = 20)]
        public string Code { get; set; } = string.Empty;

        [Column(Length = 50)]
        public string Label { get; set; } = string.Empty;
    }
}
