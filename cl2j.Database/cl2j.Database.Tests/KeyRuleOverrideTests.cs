using System.Reflection;
using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Descriptors;
using cl2j.Database.Domain;
using cl2j.Database.Exceptions;
using cl2j.Database.Keys;
using cl2j.Database.TypeHandlers;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     A provider says which keys its server supplies and which of them it reads back, and the
    ///     whole library follows what it says. See issue #156.
    /// </summary>
    public class KeyRuleOverrideTests
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        /// <summary>A provider with the key rules the test gives; a rule left out is the default one.</summary>
        private sealed class Rules(
            Func<Type, bool>? serverSupplies = null,
            Func<ColumnDescriptor, bool>? readsBack = null,
            Func<TypeMapper, TypeMapper>? mapper = null) : TestProviderCommandBuilder
        {
            protected override bool IsServerSuppliedType(Type storedType)
                => serverSupplies?.Invoke(storedType) ?? base.IsServerSuppliedType(storedType);

            public override bool HasIdentityReadBack(ColumnDescriptor column)
                => readsBack?.Invoke(column) ?? base.HasIdentityReadBack(column);

            protected override TypeMapper CreateTypeMapper(TypeMapper builtIn) => mapper?.Invoke(builtIn) ?? builtIn;
        }

        //A server that never numbers a long and fills a string in, which it cannot report back.
        private static Rules OwnRules() => new(
            serverSupplies: type => type == typeof(int) || type == typeof(string),
            readsBack: column => column.StoredType == typeof(int));

        private sealed class Reading
        {
            [Column(Key = KeyType.Key)]
            public long Id { get; set; }

            public int Position { get; set; }
        }

        private sealed class Ticket
        {
            [Column(Key = KeyType.Key, Length = 50)]
            public string Id { get; set; } = string.Empty;

            public int Position { get; set; }
        }

        private sealed class Counter
        {
            [Column(Key = KeyType.Key)]
            public int Id { get; set; }

            public int Position { get; set; }
        }

        private sealed class Badge
        {
            [Column(Key = KeyType.Key)]
            public Guid Id { get; set; }

            public int Position { get; set; }
        }

        private sealed class OptionalBadge
        {
            [Column(Key = KeyType.Key)]
            public Guid? Id { get; set; }
        }

        private sealed class DeclaredTicket
        {
            [Column(KeySource = KeySource.Server, Length = 50)]
            public string Id { get; set; } = string.Empty;
        }

        private sealed class DeclaredReading
        {
            [Column(KeySource = KeySource.Server)]
            public long Id { get; set; }
        }

        private sealed class Account
        {
            [Column(Key = KeyType.Key)]
            public CustomerId Id { get; set; }
        }

        //A connection that carries the builder, as those of a registered database do.
        private static SingleConnectionDatabase Connection(ICommandBuilder builder, object? scalar = null)
            => new(builder, new RecordingDbConnection { ScalarResult = scalar });

        private static TableDescriptor Describe<T>(ICommandBuilder builder)
            => TableDescriptorFactory.Create(typeof(T), builder.DatabaseFormatter);

        private static KeySource? SourceOfKey<T>(ICommandBuilder builder) => Assert.Single(Describe<T>(builder).Keys).KeySource;

        //The insert statement the library ran and the item as it was left.
        private static async Task<string> Insert<T>(ICommandBuilder builder, T item, object? scalar, string? table = null)
        {
            var database = Connection(builder, scalar);

            if (table is null)
                await database.Table<T>().Insert(item, Token);
            else
                await database.Table<T>(table).Insert(item, Token);

            return Assert.Single(database.Commands).CommandText;
        }

        /// <summary>A provider that only adds the string to the keys its server supplies.</summary>
        private sealed class SuppliesStrings : TestProviderCommandBuilder
        {
            protected override bool IsServerSuppliedType(Type storedType)
                => storedType == typeof(string) || base.IsServerSuppliedType(storedType);
        }

        //A string comes from a column default, like a Guid: no "last identity" function reports it.
        [Fact]
        public void A_string_key_the_server_supplies_is_not_read_back_unless_the_builder_says_so()
        {
            var builder = new SuppliesStrings();

            Assert.False(builder.HasIdentityReadBack(Describe<Ticket>(builder).Keys[0]));
            Assert.Equal("INSERT INTO `Ticket` (`Position`) VALUES (@Position)", builder.GetInsertStatement(typeof(Ticket)).Text);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("Archive")]
        public async Task Insert_leaves_a_string_key_the_server_supplies_as_it_was(string? table)
        {
            var item = new Ticket { Id = "mine" };

            //What MySQL answers LAST_INSERT_ID() with when the table has no identity.
            var text = await Insert(new SuppliesStrings(), item, 0UL, table);

            Assert.DoesNotContain("SELECT ID()", text);
            Assert.Equal("mine", item.Id);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("Archive")]
        public async Task An_insert_asked_for_a_value_leaves_a_string_key_the_server_supplies_as_it_was(string? table)
        {
            var item = new Ticket { Id = "mine" };
            var database = Connection(new SuppliesStrings(), 0UL);

            if (table is null)
                await database.Table<Ticket>().Insert<string>(item, Token);
            else
                await database.Table<Ticket>(table).Insert<string>(item, Token);

            Assert.DoesNotContain("SELECT ID()", Assert.Single(database.Commands).CommandText);
            Assert.Equal("mine", item.Id);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("Archive")]
        public async Task A_bulk_insert_leaves_out_a_string_key_the_server_supplies_and_keeps_it_on_the_item(string? table)
        {
            var builder = new SuppliesStrings();
            var database = Connection(builder);
            var item = new Ticket { Id = "mine" };

            if (table is null)
                await database.Table<Ticket>().BulkInsert([item], Token);
            else
                await database.Table<Ticket>(table).BulkInsert([item], Token);

            Assert.Equal(["Position"], builder.LastBulk!.Columns.Select(c => c.Name));
            Assert.Equal("mine", item.Id);
        }

        [Fact]
        public void The_source_of_a_key_follows_the_rule_of_the_builder()
        {
            var builder = OwnRules();

            Assert.Equal(KeySource.Caller, SourceOfKey<Reading>(builder));
            Assert.Equal(KeySource.Server, SourceOfKey<Ticket>(builder));
            Assert.Equal(KeySource.Server, SourceOfKey<Counter>(builder));
            Assert.Equal(KeySource.Caller, SourceOfKey<Badge>(builder));
        }

        [Fact]
        public void A_builder_that_overrides_nothing_keeps_the_rules()
        {
            var builder = new Rules();

            Assert.Equal(KeySource.Server, SourceOfKey<Reading>(builder));
            Assert.Equal(KeySource.Caller, SourceOfKey<Ticket>(builder));
            Assert.Equal(KeySource.Server, SourceOfKey<Counter>(builder));
            Assert.Equal(KeySource.Server, SourceOfKey<Badge>(builder));
            Assert.True(builder.HasIdentityReadBack(Describe<Reading>(builder).Keys[0]));
            Assert.True(builder.HasIdentityReadBack(Describe<Counter>(builder).Keys[0]));
            Assert.False(builder.HasIdentityReadBack(Describe<Badge>(builder).Keys[0]));
            Assert.False(builder.HasIdentityReadBack(Describe<Ticket>(builder).Keys[0]));
        }

        [Fact]
        public void Two_builders_with_different_rules_describe_a_type_each_in_its_way()
        {
            var own = OwnRules();
            var usual = new Rules();

            var first = Describe<Reading>(usual);
            var second = Describe<Reading>(own);

            Assert.NotSame(first, second);
            Assert.Equal(KeySource.Server, first.Keys[0].KeySource);
            Assert.Equal(KeySource.Caller, second.Keys[0].KeySource);
            //And each keeps its own.
            Assert.Same(first, Describe<Reading>(usual));
            Assert.Same(second, Describe<Reading>(own));
        }

        [Fact]
        public void Create_table_declares_no_identity_for_a_key_the_caller_supplies()
        {
            var text = OwnRules().GetCreateTableStatement(typeof(Reading)).Text;

            Assert.Contains("`Id` BIGINT NOT NULL", text);
            Assert.Contains("PRIMARY KEY (`Id`)", text);
            Assert.DoesNotContain("AUTO PK", text);
        }

        [Fact]
        public void Create_table_declares_a_server_default_for_a_string_key_the_server_supplies()
        {
            var text = OwnRules().GetCreateTableStatement(typeof(Ticket)).Text;

            Assert.Contains("`Id` VARCHAR(50) DEFAULT UUID() PK", text);
            Assert.DoesNotContain("AUTO PK", text);
            Assert.DoesNotContain("CONSTRAINT", text);
        }

        [Fact]
        public void Create_table_keeps_the_default_of_a_Guid_key_the_builder_reads_back()
        {
            var text = new Rules(readsBack: _ => true).GetCreateTableStatement(typeof(Badge)).Text;

            Assert.Contains("`Id` CHAR(36) DEFAULT UUID() PK", text);
            Assert.DoesNotContain("AUTO PK", text);
        }

        [Fact]
        public void A_nullable_Guid_key_a_builder_supplies_takes_the_default_and_is_not_read_back()
        {
            var builder = new Rules(serverSupplies: type => type == typeof(Guid?));

            Assert.Contains("DEFAULT UUID() PK", builder.GetCreateTableStatement(typeof(OptionalBadge)).Text);
            Assert.DoesNotContain("SELECT ID()", builder.GetInsertStatement(typeof(OptionalBadge)).Text);
            Assert.False(builder.HasIdentityReadBack(Describe<OptionalBadge>(builder).Keys[0]));
        }

        [Fact]
        public void Insert_sends_a_key_the_caller_supplies_and_asks_for_no_identity()
        {
            var text = OwnRules().GetInsertStatement(typeof(Reading)).Text;

            Assert.Equal("INSERT INTO `Reading` (`Id`,`Position`) VALUES (@Id,@Position)", text);
        }

        [Fact]
        public void Insert_leaves_out_a_key_the_server_supplies_and_asks_for_what_is_read_back()
        {
            var builder = OwnRules();

            Assert.Equal("INSERT INTO `Ticket` (`Position`) VALUES (@Position)", builder.GetInsertStatement(typeof(Ticket)).Text);
            Assert.Equal("INSERT INTO `Counter` (`Position`) VALUES (@Position);SELECT ID()", builder.GetInsertStatement(typeof(Counter)).Text);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("Archive")]
        public async Task A_bulk_insert_writes_the_columns_the_rules_leave_in(string? table)
        {
            var builder = OwnRules();
            var database = Connection(builder);

            await Bulk(new Reading { Id = 5 });
            Assert.Equal(["Id", "Position"], builder.LastBulk!.Columns.Select(c => c.Name));
            Assert.Equal(5L, builder.LastBulk.Rows.Rows[0]["Id"]);

            await Bulk(new Ticket { Id = "given" });
            Assert.Equal(["Position"], builder.LastBulk!.Columns.Select(c => c.Name));

            Task Bulk<T>(T item)
                => table is null
                    ? database.Table<T>().BulkInsert([item], Token)
                    : database.Table<T>(table).BulkInsert([item], Token);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("Archive")]
        public async Task A_key_the_caller_supplies_is_not_written_over(string? table)
        {
            var item = new Reading { Id = 5 };

            var text = await Insert(OwnRules(), item, 99L, table);

            Assert.DoesNotContain("SELECT ID()", text);
            Assert.Equal(5, item.Id);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("Archive")]
        public async Task A_key_the_builder_reads_back_is_written_on_the_item(string? table)
        {
            var given = Guid.NewGuid();
            var item = new Badge();

            var text = await Insert(new Rules(readsBack: _ => true), item, given, table);

            Assert.EndsWith(";SELECT ID()", text);
            Assert.Equal(given, item.Id);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("Archive")]
        public async Task A_key_the_builder_does_not_read_back_is_left_as_it_was(string? table)
        {
            var item = new Counter();

            var text = await Insert(new Rules(readsBack: _ => false), item, 99, table);

            Assert.DoesNotContain("SELECT ID()", text);
            Assert.Equal(0, item.Id);
        }

        [Fact]
        public async Task A_builder_that_reads_everything_back_is_only_asked_about_keys_the_server_supplies()
        {
            var item = new Reading { Id = 5 };

            var text = await Insert(new Rules(serverSupplies: _ => false, readsBack: _ => true), item, 99L);

            Assert.DoesNotContain("SELECT ID()", text);
            Assert.Equal(5, item.Id);
        }

        [Fact]
        public async Task The_type_asked_of_an_insert_is_read_with_the_handler_of_the_key_the_builder_reads_back()
        {
            //A handler only the type mapper gives, so only the key that is read back leads to it.
            var builder = new Rules(
                readsBack: _ => true,
                mapper: builtIn => new FirstOfTypeMappers(new FunctionTypeMapper(c => c.Name == "Id" ? new CustomerIdHandler() : null), builtIn));
            var given = Guid.NewGuid();
            var database = Connection(builder, given);

            var returned = await database.Table<Account>().Insert<CustomerId>(new Account(), Token);

            Assert.Equal(new CustomerId(given), returned);
        }

        [Fact]
        public void A_key_may_be_declared_server_supplied_when_the_builder_supplies_its_type()
        {
            var builder = OwnRules();

            Assert.Equal(KeySource.Server, SourceOfKey<DeclaredTicket>(builder));
        }

        [Fact]
        public void A_key_declared_server_supplied_is_refused_when_the_builder_does_not_supply_its_type()
        {
            var failure = Assert.Throws<DatabaseException>(() => Describe<DeclaredReading>(OwnRules()));

            Assert.Equal("DeclaredReading.Id: the server does not supply a key stored as a 'Int64': it supplies a single int, long or Guid key, unless the provider says otherwise.", failure.Message);
        }

        [Fact]
        public void A_formatter_that_is_not_a_command_builder_keeps_the_rules()
        {
            var formatter = Plain(OwnRules());

            Assert.Equal(KeySource.Server, TableDescriptorFactory.Create(typeof(Reading), formatter).Keys[0].KeySource);
            Assert.Equal(KeySource.Caller, TableDescriptorFactory.Create(typeof(Ticket), formatter).Keys[0].KeySource);
            var failure = Assert.Throws<DatabaseException>(() => TableDescriptorFactory.Create(typeof(DeclaredTicket), formatter));
            Assert.StartsWith("DeclaredTicket.Id: the server does not supply a key stored as a 'String'", failure.Message);
        }

        [Fact]
        public async Task A_command_builder_whose_formatter_is_not_relational_reads_back_as_before()
        {
            var inner = new Rules(readsBack: _ => false);
            var builder = Foreign.Around(inner, Plain(inner));
            var item = new Counter();

            await Insert(builder, item, 99);

            Assert.Equal(99, item.Id);
        }

        //A formatter that is not a command builder: everything is forwarded to one.
        private static IDatabaseFormatter Plain(RelationalCommandBuilder builder)
        {
            var formatter = DispatchProxy.Create<IDatabaseFormatter, Forwarding>();
            ((Forwarding)(object)formatter).Answer = (method, args) => method.Invoke(builder, args);
            return formatter;
        }

        /// <summary>What a proxy answers, given by the test that makes it.</summary>
        public class Forwarding : DispatchProxy
        {
            internal Func<MethodInfo, object?[]?, object?> Answer { get; set; } = null!;

            protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Answer(targetMethod!, args);
        }

        //A command builder that does not derive from RelationalCommandBuilder, with a formatter of
        //its own.
        private static class Foreign
        {
            internal static ICommandBuilder Around(ICommandBuilder inner, IDatabaseFormatter formatter)
            {
                var builder = DispatchProxy.Create<ICommandBuilder, Forwarding>();
                ((Forwarding)(object)builder).Answer = (method, args)
                    => method.Name == $"get_{nameof(ICommandBuilder.DatabaseFormatter)}" ? formatter : method.Invoke(inner, args);
                return builder;
            }
        }
    }
}
