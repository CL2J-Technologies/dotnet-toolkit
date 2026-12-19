using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.TypeHandlers;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     A mapper that declares text as <c>nvarchar</c> on SQL Server: the parameters have to
    ///     follow, or what a <c>varchar</c> cannot hold is lost on the way in and never found again.
    /// </summary>
    [Collection(SqlServerCollection.Name)]
    public class TypeMapperUnicodeTests(SqlServerFixture fixture) : IAsyncLifetime
    {
        private ServiceProvider provider = null!;
        private IDatabase database = null!;

        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        public async ValueTask InitializeAsync()
        {
            var services = new ServiceCollection();
            ((IDatabaseFixture)fixture).AddDatabase(services, null, o => o.ConnectionString = fixture.ConnectionString)
                .UseTypeMapper(ours => new National(ours));
            provider = services.BuildServiceProvider();
            database = provider.GetRequiredService<IDatabase>();

            await using var session = await database.OpenSession();
            await session.Table<NationalNote>().DropTableIfExists(Cancel);
            await session.Table<NationalNote>().CreateTable();
        }

        public async ValueTask DisposeAsync()
        {
            await using (var session = await database.OpenSession())
                await session.Table<NationalNote>().DropTableIfExists(CancellationToken.None);
            await provider.DisposeAsync();
            GC.SuppressFinalize(this);
        }

        [Fact]
        public async Task A_text_key_the_mapper_declares_nvarchar_keeps_what_it_holds()
        {
            await using var session = await database.OpenSession(Cancel);
            var first = new NationalNote { Id = "Ω-日本", Text = "ключ" };
            var second = new NationalNote { Id = "Ψ-中文", Text = "θ" };

            await session.Table<NationalNote>().Insert(first, Cancel);
            await session.Table<NationalNote>().BulkInsert([second], Cancel);

            Assert.Equal("ключ", (await session.Table<NationalNote>().QueryKey(first.Id, Cancel))!.Text);
            Assert.Equal("θ", (await session.Table<NationalNote>().QuerySingle(new { second.Id }, Cancel))!.Text);
            Assert.Equal(2, (await session.Table<NationalNote>().QueryKeys(new object[] { first.Id, second.Id }, Cancel)).Count);

            first.Text = "Ω";
            await session.Table<NationalNote>().Update(first, Cancel);
            Assert.Equal("Ω", Assert.Single(await session.Table<NationalNote>().Query(new { first.Text }, Cancel)).Text);

            await session.Table<NationalNote>().Delete(first, Cancel);
            await session.Table<NationalNote>().DeleteKey(second.Id, Cancel);
            Assert.Empty(await session.Table<NationalNote>().Query(Cancel));
        }

        [Table("NationalNotes")]
        private sealed class NationalNote
        {
            [Column(Key = KeyType.Key, Length = 40)]
            public string Id { get; set; } = string.Empty;

            [Column(Length = 40)]
            public string? Text { get; set; }
        }

        private sealed class National(TypeMapper inner) : DelegatingTypeMapper(inner)
        {
            public override string? GetColumnType(ColumnDescriptor column)
                => column.Property.PropertyType == typeof(string) ? "nvarchar(40)" : base.GetColumnType(column);
        }
    }
}
