using System.Data;
using System.Data.Common;
using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Domain;
using Microsoft.Data.SqlClient;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     What each public path binds for a handled column. The parameters are real
    ///     <see cref="SqlParameter"/> objects, and each is compared with the one the same operation
    ///     binds on a twin entity declared with the stored types: value, type, size, precision.
    /// </summary>
    public class TypeHandlerParameterTests
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        private static SingleConnectionDatabase Connect(ICommandBuilder builder, object? scalar = null)
        {
            var connection = new RecordingDbConnection { ParameterFactory = () => new SqlParameter(), ScalarResult = scalar };
            return new SingleConnectionDatabase(builder, connection);
        }

        private static string[] Parameters(DbCommand command)
            => [.. command.Parameters.Cast<DbParameter>().Select(p => $"{p.ParameterName} {p.Value?.GetType().Name}:{p.Value} {p.DbType} size={p.Size} precision={p.Precision},{p.Scale}")];

        //Runs the same operation on both and returns what each bound.
        private static async Task<(string[] Handled, string[] Plain)> Both(Func<IDatabase, Task> handled, Func<IDatabase, Task> plain)
        {
            var builder = TypeHandlerHarness.SqlServer();
            var first = Connect(builder);
            var second = Connect(builder);

            await handled(first);
            await plain(second);

            return (Parameters(first.Commands.Single()), Parameters(second.Commands.Single()));
        }

        private static Contact Filled() => new()
        {
            Id = new OrderId(3),
            Email = new Email("a@b.c"),
            Backup = new Email("d@e.f"),
            Total = new Money(45.5m),
            Discount = new Money(0.25m),
            Priority = Priority.High,
            Previous = Priority.Low,
            Parent = new OrderId(2),
        };

        private static PlainContact FilledPlain() => new()
        {
            Id = 3,
            Email = "a@b.c",
            Backup = "d@e.f",
            Total = 45.5m,
            Discount = 0.25m,
            Priority = "High",
            Previous = "Low",
            Parent = 2,
        };

        private static Contact Empty() => new() { Id = new OrderId(3), Email = null! };

        //Total is a value type on both sides, Priority is not nullable on either: only what can be
        //null is.
        private static PlainContact EmptyPlain() => new() { Id = 3, Email = null!, Priority = "Low" };

        [Fact]
        public async Task Insert_binds_the_stored_values()
        {
            var (handled, plain) = await Both(c => c.Table<Contact>().Insert(Filled()), c => c.Table<PlainContact>().Insert(FilledPlain()));

            Assert.Equal(plain, handled);
            Assert.Contains("Email String:a@b.c String size=4000 precision=0,0", handled);
            Assert.Contains("Total Decimal:45.5 Decimal size=0 precision=38,18", handled);
        }

        [Fact]
        public async Task A_null_is_declared_as_a_null_of_the_stored_type()
        {
            var (handled, plain) = await Both(c => c.Table<Contact>().Update(Empty()), c => c.Table<PlainContact>().Update(EmptyPlain()));

            Assert.Equal(plain, handled);
            Assert.Contains("Email DBNull: String size=4000 precision=0,0", handled);
            Assert.Contains("Discount DBNull: Decimal size=0 precision=38,18", handled);
            Assert.Contains("Parent DBNull: Int32 size=0 precision=0,0", handled);
        }

        [Fact]
        public async Task Update_binds_the_stored_values()
        {
            var (handled, plain) = await Both(c => c.Table<Contact>().Update(Filled()), c => c.Table<PlainContact>().Update(FilledPlain()));

            Assert.Equal(plain, handled);
        }

        [Fact]
        public async Task Update_of_one_column_binds_the_stored_value_and_key()
        {
            var (handled, plain) = await Both(
                c => c.Table<Contact>().UpdateColumn(Filled(), "Email", new Email("new@b.c")),
                c => c.Table<PlainContact>().UpdateColumn(FilledPlain(), "Email", "new@b.c"));

            Assert.Equal(plain, handled);

            var (emptied, emptiedPlain) = await Both(
                c => c.Table<Contact>().UpdateColumn(Filled(), "Discount", (Money?)null),
                c => c.Table<PlainContact>().UpdateColumn(FilledPlain(), "Discount", (decimal?)null));

            Assert.Equal(emptiedPlain, emptied);
        }

        [Fact]
        public async Task Delete_binds_the_stored_key()
        {
            var (handled, plain) = await Both(c => c.Table<Contact>().Delete(Filled()), c => c.Table<PlainContact>().Delete(FilledPlain()));

            Assert.Equal(plain, handled);
            Assert.Equal(["Id Int32:3 Int32 size=0 precision=0,0"], handled);
        }

        [Fact]
        public async Task Query_by_an_anonymous_object_binds_the_stored_values()
        {
            var (handled, plain) = await Both(
                c => c.Table<Contact>().Query(new { Email = new Email("a@b.c"), Total = new Money(2m), Priority = Priority.Normal }),
                c => c.Table<PlainContact>().Query(new { Email = "a@b.c", Total = 2m, Priority = "Normal" }));

            Assert.Equal(plain, handled);

            var (single, singlePlain) = await Both(
                c => c.Table<Contact>().QuerySingle((object)new { Parent = new OrderId(2) }),
                c => c.Table<PlainContact>().QuerySingle((object)new { Parent = 2 }));

            Assert.Equal(singlePlain, single);
        }

        [Fact]
        public async Task QueryStream_and_Execute_bind_the_stored_values()
        {
            static async Task Drain<T>(IAsyncEnumerable<T> rows)
            {
                await foreach (var row in rows)
                    Assert.NotNull(row);
            }

            var (streamed, streamedPlain) = await Both(
                c => Drain(c.Table<Contact>().QueryStream(new { Email = new Email("a@b.c") })),
                c => Drain(c.Table<PlainContact>().QueryStream(new { Email = "a@b.c" })));

            Assert.Equal(streamedPlain, streamed);

            var (executed, executedPlain) = await Both(
                c => c.Execute("SELECT 1", new { Email = new Email("a@b.c") }),
                c => c.Execute("SELECT 1", new { Email = "a@b.c" }));

            Assert.Equal(executedPlain, executed);
        }

        [Fact]
        public async Task A_key_can_be_given_as_the_domain_value_or_as_the_stored_one()
        {
            var expected = new[] { "Id String:d1 AnsiString size=8000 precision=0,0" };

            var (domain, plain) = await Both(
                c => c.Table<DocumentKeyed>().QueryKey(new DocumentId("d1")),
                c => c.Table<PlainDocumentKeyed>().QueryKey("d1"));
            var (raw, _) = await Both(c => c.Table<DocumentKeyed>().QueryKey("d1"), c => c.Table<PlainDocumentKeyed>().QueryKey("d1"));
            var (deleted, _) = await Both(c => c.Table<DocumentKeyed>().DeleteKey(new DocumentId("d1")), c => c.Table<PlainDocumentKeyed>().DeleteKey("d1"));

            Assert.Equal(expected, plain);
            Assert.Equal(expected, domain);
            Assert.Equal(expected, raw);
            Assert.Equal(expected, deleted);
        }

        [Fact]
        public async Task Several_keys_can_mix_domain_and_stored_values()
        {
            var (handled, plain) = await Both(
                c => c.Table<DocumentKeyed>().QueryKeys([new DocumentId("a"), "b"]),
                c => c.Table<PlainDocumentKeyed>().QueryKeys(["a", "b"]));

            Assert.Equal(plain, handled);
            Assert.Equal(
                ["key0 String:a AnsiString size=8000 precision=0,0", "key1 String:b AnsiString size=8000 precision=0,0"],
                handled);
        }

        [Theory]
        [InlineData(5)]
        [InlineData(5UL)]
        public async Task Insert_writes_the_identity_back_as_the_domain_value(object identity)
        {
            var database = Connect(TypeHandlerHarness.SqlServer(), identity);
            var contact = Filled();

            var result = await database.Table<Contact>().Insert(contact, Token);

            Assert.Equal(new OrderId(5), contact.Id);
            Assert.Equal(identity, result);
        }

        [Fact]
        public async Task Insert_returns_the_identity_as_the_domain_type_asked_for()
        {
            var builder = TypeHandlerHarness.SqlServer();

            Assert.Equal(new OrderId(7), await Connect(builder, 7UL).Table<Contact>().Insert<OrderId>(Filled(), Token));
            Assert.Equal(new OrderId(7), await Connect(builder, 7).Table<Contact>().Insert<OrderId?>(Filled(), Token));
            Assert.Null(await Connect(builder, DBNull.Value).Table<Contact>().Insert<OrderId?>(Filled(), Token));
            Assert.Equal(7, await Connect(builder, 7).Table<Contact>().Insert<int>(Filled(), Token));
        }

        [Fact]
        public async Task A_generated_key_is_converted_for_a_string_stored_id()
        {
            var builder = TypeHandlerHarness.SqlServer(TypeHandlerHarness.AddDomainHandlers, new FixedIdentifierGenerator("g1"));
            var database = Connect(builder);
            var document = new GeneratedDocument();

            await database.Table<GeneratedDocument>().Insert(document, Token);

            Assert.Equal(new DocumentId("g1"), document.Id);
            Assert.Equal(["Id String:g1 AnsiString size=8000 precision=0,0"], Parameters(database.Commands.Single()));
        }

        [Fact]
        public async Task A_generated_key_does_not_fit_an_id_stored_as_another_type()
        {
            var builder = TypeHandlerHarness.SqlServer(TypeHandlerHarness.AddDomainHandlers, new FixedIdentifierGenerator("g1"));

            await Assert.ThrowsAsync<ArgumentException>(() => Connect(builder).Table<GeneratedCustomer>().Insert(new GeneratedCustomer(), Token));
        }

        [Fact]
        public async Task A_handler_returning_null_writes_a_database_null()
        {
            var builder = TypeHandlerHarness.SqlServer(b => b.AddTypeHandler<Email, string>(_ => null!, a => new Email(a)));
            var database = Connect(builder);

            await database.Execute("SELECT 1", new { Email = new Email("dropped") });

            Assert.Equal(["Email DBNull: String size=4000 precision=0,0"], Parameters(database.Commands.Single()));
        }

        [Fact]
        public async Task What_a_handler_throws_reaches_the_caller_as_it_is()
        {
            var failure = new InvalidTimeZoneException("handler");
            var builder = TypeHandlerHarness.SqlServer(b => b.AddTypeHandler<Email, string>(_ => throw failure, a => new Email(a)));

            var thrown = await Assert.ThrowsAsync<InvalidTimeZoneException>(() => Connect(builder).Execute("SELECT 1", new { Email = new Email("x") }));

            Assert.Same(failure, thrown);
        }

        private static ICommandBuilder WithNumberOffset(Action<IDatabaseBuilder>? more = null)
            => TypeHandlerHarness.SqlServer(b =>
            {
                b.AddTypeHandler<int, int>(value => value - 1000, stored => stored + 1000);
                more?.Invoke(b);
            });

        [Fact]
        public async Task A_handler_on_a_built_in_type_converts_what_is_bound_from_a_property_of_that_type()
        {
            var database = Connect(TypeHandlerHarness.SqlServer(b => b.AddTypeHandler<string, string>(s => $"<{s}>", s => s)));

            await database.Execute("SELECT 1", new { Name = "a", Count = 5 });

            Assert.Equal(["Name String:<a> String size=4000 precision=0,0", "Count Int32:5 Int32 size=0 precision=0,0"], Parameters(database.Commands.Single()));
        }

        [Fact]
        public async Task The_identity_of_a_handled_built_in_property_goes_through_its_handler()
        {
            var builder = WithNumberOffset();
            var item = new Numbered();

            await Connect(builder, 7).Table<Numbered>().Insert(item, Token);

            Assert.Equal(1007, item.Id);
            Assert.Equal(1007, await Connect(builder, 7).Table<Numbered>().Insert<int>(new Numbered(), Token));
            Assert.Equal(1007, await Connect(builder, 7).Table<Numbered>().Insert<int?>(new Numbered(), Token));
            //long has no handler: what the server returned.
            Assert.Equal(7L, await Connect(builder, 7).Table<Numbered>().Insert<long>(new Numbered(), Token));
        }

        [Fact]
        public async Task A_handler_on_a_built_in_type_is_not_applied_to_the_identity_of_another_type()
        {
            var builder = WithNumberOffset(TypeHandlerHarness.AddDomainHandlers);
            var database = Connect(builder, 7);
            var contact = Filled();

            var number = await database.Table<Contact>().Insert<int>(contact, Token);

            Assert.Equal(7, number);
            Assert.Equal(new OrderId(7), contact.Id);
            //Handlers do not chain: an id stored as an int is bound as its own handler returned it.
            Assert.Contains("Parent Int32:2 Int32 size=0 precision=0,0", Parameters(database.Commands.Single()));
        }

        [Fact]
        public async Task A_generated_key_on_a_handled_string_property_is_the_property_value()
        {
            var builder = TypeHandlerHarness.SqlServer(b => b.AddTypeHandler<string, string>(s => $"<{s}>", s => s.Trim('<', '>') + "!"), new FixedIdentifierGenerator("g1"));
            var database = Connect(builder);
            var item = new GeneratedText();

            await database.Table<GeneratedText>().Insert(item, Token);

            Assert.Equal("g1", item.Id);
            Assert.Equal(["Id String:<g1> AnsiString size=8000 precision=0,0"], Parameters(database.Commands.Single()));
        }

        private sealed class Numbered
        {
            [Column(Key = KeyType.Key)]
            public int Id { get; set; }

            public string? Name { get; set; }
        }

        private sealed class GeneratedText
        {
            [Column(Key = KeyType.AutoGeneratedKey, Length = 40)]
            public string Id { get; set; } = null!;
        }

        [Table("Contacts")]
        private sealed class PlainContact
        {
            [Column(Key = KeyType.Key)]
            public int Id { get; set; }

            [Column(Length = 100)]
            public string Email { get; set; } = null!;

            public string? Backup { get; set; }

            [Column(Length = 18, Decimals = 2)]
            public decimal Total { get; set; }

            [Column(Length = 18, Decimals = 2)]
            public decimal? Discount { get; set; }

            [Column(Length = 10)]
            public string Priority { get; set; } = null!;

            [Column(Length = 10)]
            public string? Previous { get; set; }

            public int? Parent { get; set; }
        }

        [Table("DocumentKeyed")]
        private sealed class PlainDocumentKeyed
        {
            [Column(Key = KeyType.Key, Length = 40)]
            public string Id { get; set; } = null!;

            [Column(Length = 40)]
            public string? Title { get; set; }
        }

        private sealed class FixedIdentifierGenerator(string key) : IIdentifierGenerator
        {
            public string GenerateKey(Descriptors.ColumnDescriptor columnDescriptor) => key;
        }

        private sealed class GeneratedDocument
        {
            [Column(Key = KeyType.AutoGeneratedKey, Length = 40)]
            public DocumentId Id { get; set; }
        }

        private sealed class GeneratedCustomer
        {
            [Column(Key = KeyType.AutoGeneratedKey)]
            public CustomerId Id { get; set; }
        }
    }
}
