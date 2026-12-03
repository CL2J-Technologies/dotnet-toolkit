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

            await using var connection = await database.CreateConnection();
            await connection.DropTableIfExists(typeof(NationalNote), Cancel);
            await connection.CreateTable<NationalNote>();
        }

        public async ValueTask DisposeAsync()
        {
            await using (var connection = await database.CreateConnection())
                await connection.DropTableIfExists(typeof(NationalNote), CancellationToken.None);
            await provider.DisposeAsync();
            GC.SuppressFinalize(this);
        }

        [Fact]
        public async Task A_text_key_the_mapper_declares_nvarchar_keeps_what_it_holds()
        {
            await using var connection = await database.CreateConnection();
            var first = new NationalNote { Id = "Ω-日本", Text = "ключ" };
            var second = new NationalNote { Id = "Ψ-中文", Text = "θ" };

            await connection.Insert(first);
            await connection.BulkInsert([second]);

            Assert.Equal("ключ", (await connection.QueryKey<NationalNote>(first.Id))!.Text);
            Assert.Equal("θ", (await connection.QuerySingle<NationalNote>(new { second.Id }))!.Text);
            Assert.Equal(2, (await connection.QueryKeys<NationalNote>(new object[] { first.Id, second.Id })).Count);

            first.Text = "Ω";
            await connection.Update(first);
            Assert.Equal("Ω", Assert.Single(await connection.Query<NationalNote>(new { first.Text })).Text);

            await connection.Delete(first);
            await connection.DeleteKey<NationalNote>(second.Id);
            Assert.Empty(await connection.Query<NationalNote>());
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
