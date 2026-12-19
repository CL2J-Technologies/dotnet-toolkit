using System.Data;
using System.Data.Common;
using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Descriptors;
using cl2j.Database.Domain;
using cl2j.Database.Exceptions;
using cl2j.Database.Helpers;
using Microsoft.Data.SqlClient;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     What a column becomes under a type mapper: how it is declared, bound and read, and how often
    ///     the mapper is asked.
    /// </summary>
    public class TypeMapperColumnTests
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        private static TableDescriptor Describe<T>(ICommandBuilder builder)
            => TableDescriptorFactory.Create(typeof(T), builder.DatabaseFormatter);

        private static ColumnDescriptor Column<T>(ICommandBuilder builder, string name)
            => Describe<T>(builder).Columns.Single(c => c.Name == name);

        private static string[] Lines(ICommandBuilder builder, Type type)
            => [.. builder.GetCreateTableStatement(type).Text.Split('\n').Select(line => line.Trim().TrimStart(','))];

        private static SingleConnectionDatabase Connect(ICommandBuilder builder, object? scalar = null)
        {
            var connection = new RecordingDbConnection { ParameterFactory = () => new SqlParameter(), ScalarResult = scalar };
            return new SingleConnectionDatabase(builder, connection);
        }

        private static Dictionary<string, DbType> Types(DbCommand command)
            => command.Parameters.Cast<DbParameter>().ToDictionary(p => p.ParameterName.TrimStart('@'), p => p.DbType);

        private static Paper NewPaper() => new() { Id = "é-1", Day = new DateTime(2026, 1, 2), At = new DateTime(2026, 1, 2, 3, 4, 5), Title = "t" };

        private static ICommandBuilder Papers()
            => TypeHandlerHarness.SqlServer(b => b.UseTypeMapper(ours => new FirstOfTypeMappers(
                new FunctionTypeMapper(columnType: c => c.Name switch { "Id" => "nvarchar(40)", "Day" => "date", _ => null }),
                ours)));

        [Fact]
        public async Task Parameters_follow_the_column_type_a_mapper_names()
        {
            var plain = Connect(TypeHandlerHarness.SqlServer(_ => { }));
            var mapped = Connect(Papers());

            await plain.Table<Paper>().Update(NewPaper(), Token);
            await mapped.Table<Paper>().Update(NewPaper(), Token);

            var before = Types(plain.Commands.Single());
            var after = Types(mapped.Commands.Single());
            Assert.Equal(DbType.AnsiString, before["Id"]);
            Assert.Equal(DbType.DateTime2, before["Day"]);
            Assert.Equal(DbType.String, after["Id"]);
            Assert.Equal(DbType.DateTime, after["Day"]);
            //Not named by the mapper: as before.
            Assert.Equal(DbType.DateTime2, after["At"]);
        }

        //Read on every insert, so a database without extensions must not pay for the lookup.
        [Fact]
        public void Reading_the_mapper_of_a_database_without_extensions_allocates_nothing()
        {
            var builder = (RelationalCommandBuilder)TypeHandlerHarness.SqlServer(_ => { });
            for (var i = 0; i < 100; i++)
                Assert.Null(builder.CustomTypeMapper);

            var custom = 0;
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 1000; i++)
            {
                if (builder.CustomTypeMapper is not null)
                    custom++;
            }
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.Equal(0, custom);
            Assert.Equal(0, allocated);
        }

        [Fact]
        public void A_passed_through_provider_type_is_not_a_declared_type()
        {
            var plain = TypeHandlerHarness.SqlServer(_ => { });
            var forwarding = TypeHandlerHarness.SqlServer(b => b.UseTypeMapper(ours => new ForwardingTypeMapper(ours)));

            Assert.All(Describe<Paper>(forwarding).Columns, c => Assert.Null(c.DeclaredType));
            Assert.Equal(Lines(plain, typeof(Paper)), Lines(forwarding, typeof(Paper)));
        }

        [Fact]
        public void A_rewritten_provider_type_is_a_declared_type()
        {
            var builder = TypeHandlerHarness.SqlServer(b => b.UseTypeMapper(ours
                => new RewritingTypeMapper(ours, t => t.Replace("varchar", "nvarchar", StringComparison.Ordinal))));

            Assert.Equal("nvarchar(40)", Column<Paper>(builder, "Id").DeclaredType);
            Assert.Null(Column<Paper>(builder, "At").DeclaredType);
            Assert.Contains("[Title] nvarchar(40) DEFAULT 'x'", Lines(builder, typeof(Paper)));
        }

        [Fact]
        public void A_type_name_wins_and_a_json_column_asks_no_mapper()
        {
            var counting = default(CountingTypeMapper)!;
            var builder = TypeHandlerHarness.SqlServer(b => b.UseTypeMapper(_ => counting = new CountingTypeMapper(
                new FunctionTypeMapper(columnType: _ => "mine"))));

            var typed = Column<DeclaredContact>(builder, "Typed");
            var document = Column<DeclaredContact>(builder, "Document");

            Assert.Equal("citext", typed.DeclaredType);
            Assert.Equal("citext", builder.DatabaseFormatter.GetColumnDataType(typed));
            Assert.Null(document.DeclaredType);
            Assert.Equal("nvarchar(max)", builder.DatabaseFormatter.GetColumnDataType(document));
            Assert.Equal("mine", Column<DeclaredContact>(builder, "Needed").DeclaredType);
            Assert.Equal(["DeclaredContact.Typed", "DeclaredContact.Needed"], counting.Handlers);
            Assert.Equal(["DeclaredContact.Needed"], counting.ColumnTypes);
        }

        [Fact]
        public async Task The_mapper_is_asked_once_per_column()
        {
            var counting = default(CountingTypeMapper)!;
            var builder = TypeHandlerHarness.SqlServer(b => b.UseTypeMapper(ours => counting = new CountingTypeMapper(ours)));
            var database = Connect(builder);

            await database.Table<Paper>().Insert(NewPaper(), Token);
            await database.Table<Paper>().Insert(NewPaper(), Token);
            await database.Table<Paper>().Update(NewPaper(), Token);
            await database.Table<Paper>().Update(NewPaper(), Token);
            _ = Lines(builder, typeof(Paper));
            _ = Lines(builder, typeof(Paper));
            _ = Describe<Paper>(builder).Columns.Select(c => c.DeclaredType).ToList();

            string[] columns = ["Paper.At", "Paper.Day", "Paper.Id", "Paper.Title"];
            Assert.Equal(columns, counting.Handlers.Order(StringComparer.Ordinal));
            Assert.Equal(columns, counting.ColumnTypes.Order(StringComparer.Ordinal));
        }

        [Fact]
        public void Threads_that_need_a_column_type_at_once_ask_the_mapper_once()
        {
            using var asking = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var asked = 0;
            var builder = TypeHandlerHarness.SqlServer(b => b.UseTypeMapper(_ => new FunctionTypeMapper(columnType: _ =>
            {
                Interlocked.Increment(ref asked);
                asking.Set();
                release.Wait(Token);
                return "date";
            })));
            var column = Column<Paper>(builder, "Day");
            string? first = null, second = null;
            var one = new Thread(() => first = column.DeclaredType) { IsBackground = true };
            var two = new Thread(() => second = column.DeclaredType) { IsBackground = true };
            var limit = TimeSpan.FromSeconds(30);

            one.Start();
            Assert.True(asking.Wait(limit, Token));
            two.Start();
            //Held at the column while the first answer is still coming.
            Assert.True(SpinWait.SpinUntil(() => (two.ThreadState & System.Threading.ThreadState.WaitSleepJoin) != 0, limit));
            release.Set();
            Assert.True(one.Join(limit));
            Assert.True(two.Join(limit));

            Assert.Equal(["date", "date"], [first, second]);
            Assert.Equal(1, asked);
        }

        [Fact]
        public void A_decimal_without_a_length_is_read_but_not_created()
        {
            var builder = TypeHandlerHarness.SqlServer(b => b.UseTypeMapper(ours => new ForwardingTypeMapper(ours)));
            var table = new DataTable();
            table.Columns.Add("Id", typeof(int));
            table.Columns.Add("Value", typeof(decimal));
            table.Rows.Add(1, 2.5m);

            var descriptor = Describe<Reading>(builder);
            Assert.Null(Column<Reading>(builder, "Value").DeclaredType);
            using var data = table.CreateDataReader();
            var reader = DbReaderExtensions.GetRowReader<Reading>(descriptor);
            var ordinals = reader.GetOrdinals(data);
            Assert.True(data.Read());
            Assert.Equal(2.5m, reader.Read(data, ordinals)!.Value);

            var exception = Assert.Throws<DatabaseException>(() => builder.GetCreateTableStatement(typeof(Reading)));
            Assert.Contains("[Column(Length = 18, Decimals = 2)]", exception.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task A_mapper_that_throws_for_a_column_type_fails_only_create_table()
        {
            var asked = 0;
            var builder = TypeHandlerHarness.SqlServer(b => b.UseTypeMapper(_ => new FunctionTypeMapper(columnType: _ =>
            {
                ++asked;
                throw new InvalidOperationException("no types today");
            })));

            await Connect(builder).Table<Paper>().Update(NewPaper(), Token);
            Assert.Null(Column<Paper>(builder, "Id").DeclaredType);
            var exception = Assert.Throws<InvalidOperationException>(() => builder.GetCreateTableStatement(typeof(Paper)));
            Assert.Equal("no types today", exception.Message);
            Assert.Throws<InvalidOperationException>(() => builder.GetCreateTableStatement(typeof(Paper)));
            //Once for each column that something asked about: the parameters, then CREATE TABLE.
            Assert.InRange(asked, 1, Describe<Paper>(builder).Columns.Count);
        }

        [Fact]
        public void A_mapper_that_asks_for_the_declared_type_it_is_answering_gets_none()
        {
            var inside = new List<string?>();
            var builder = TypeHandlerHarness.SqlServer(b => b.UseTypeMapper(_ => new FunctionTypeMapper(columnType: c =>
            {
                inside.Add(c.DeclaredType);
                return "mine";
            })));

            Assert.Equal("mine", Column<Paper>(builder, "Day").DeclaredType);
            Assert.Equal([null], inside);
        }

        [Fact]
        public void A_mapper_sees_the_whole_column()
        {
            var seen = new Dictionary<string, (KeyType Key, bool Composite)>();
            var builder = TypeHandlerHarness.SqlServer(b => b.UseTypeMapper(ours => new FirstOfTypeMappers(
                new FunctionTypeMapper(c =>
                {
                    seen[CountingTypeMapper.Name(c)] = (c.ColumnAtribute.Key, c.IsPartOfCompositeKey);
                    return null;
                }),
                ours)));

            _ = Describe<Toggle>(builder);
            _ = Describe<OrderLine>(builder);

            //Id is a key by convention alone.
            Assert.NotEqual(default, seen["Toggle.Id"].Key);
            Assert.False(seen["Toggle.Id"].Composite);
            Assert.True(seen["OrderLine.Order"].Composite);
        }

        [Fact]
        public void A_column_type_alone_keeps_the_generated_reader()
        {
            var plain = TypeHandlerHarness.SqlServer(_ => { });
            var builder = TypeHandlerHarness.SqlServer(b => b.UseTypeMapper(_ => new FunctionTypeMapper(columnType: _ => "mine")));

            Assert.Equal(RuntimeRowReader.Shape(Describe<Toggle>(plain)), RuntimeRowReader.Shape(Describe<Toggle>(builder)));
            Assert.True(DbReaderExtensions.GetRowReader<Toggle>(Describe<Toggle>(builder)).IsGenerated);
        }

        [Fact]
        public async Task A_handler_may_be_given_to_one_property_of_a_built_in_type()
        {
            var builder = TypeHandlerHarness.SqlServer(b => b.UseTypeMapper(ours => new FirstOfTypeMappers(
                new FunctionTypeMapper(c => c.Name == "Active" ? new YesNoHandler() : null),
                ours)));
            var table = new DataTable();
            table.Columns.Add("Id", typeof(int));
            table.Columns.Add("Active", typeof(string));
            table.Columns.Add("Archived", typeof(bool));
            table.Columns.Add("Label", typeof(string));
            table.Rows.Add(1, "Y", true, "x");

            var shape = RuntimeRowReader.Shape(Describe<Toggle>(builder));
            Assert.Contains("Active=Active:H", shape, StringComparison.Ordinal);
            Assert.DoesNotContain("Archived=Archived:H", shape, StringComparison.Ordinal);
            var database = Connect(builder);
            database.ReaderShape = table;
            var row = Assert.Single(await database.Table<Toggle>().Query(Token));
            Assert.True(row.Active);
            Assert.True(row.Archived);
            Assert.Contains("[Active] varchar(max)", Lines(builder, typeof(Toggle)));

            var writing = Connect(builder);
            await writing.Table<Toggle>().Update(new Toggle { Id = 1, Active = true, Archived = true }, Token);
            Assert.Equal("Y", writing.Commands.Single().Parameters["Active"].Value);
            Assert.Equal(true, writing.Commands.Single().Parameters["Archived"].Value);
        }

        [Fact]
        public void Two_properties_of_one_type_may_have_different_handlers()
        {
            var tagged = new Prefixed("backup:");
            var builder = TypeHandlerHarness.SqlServer(b => b
                .UseTypeMapper(ours => new FirstOfTypeMappers(new FunctionTypeMapper(c => c.Name == "Backup" ? tagged : null), ours))
                .AddTypeHandler(new EmailHandler())
                .AddTypeHandler(new MoneyHandler())
                .AddTypeHandler(new OrderIdHandler()));
            var table = new DataTable();
            table.Columns.Add("Id", typeof(int));
            table.Columns.Add("Email", typeof(string));
            table.Columns.Add("Backup", typeof(string));
            table.Columns.Add("Total", typeof(decimal));
            table.Columns.Add("Discount", typeof(decimal));
            table.Columns.Add("Parent", typeof(int));
            table.Columns.Add("Tags", typeof(string[]));
            table.Rows.Add(1, "a@b.c", "d@e.f", 1m, DBNull.Value, DBNull.Value, DBNull.Value);

            var reader = DbReaderExtensions.GetRowReader<Mailbox>(Describe<Mailbox>(builder));
            using var data = table.CreateDataReader();
            var ordinals = reader.GetOrdinals(data);
            Assert.True(data.Read());
            var row = reader.Read(data, ordinals)!;

            Assert.True(reader.IsGenerated);
            Assert.Equal(new Email("a@b.c"), row.Email);
            Assert.Equal(new Email("backup:d@e.f"), row.Backup);
        }

        [Fact]
        public async Task The_identity_comes_back_through_a_handler_only_a_mapper_knows()
        {
            var builder = TypeHandlerHarness.SqlServer(b => b.UseTypeMapper(ours => new FirstOfTypeMappers(DomainTypeMapper.Handlers, ours)));
            var contact = new Contact { Email = new Email("a@b.c") };

            var identity = await Connect(builder, 7m).Table<Contact>().Insert<OrderId>(contact, Token);

            Assert.Equal(new OrderId(7), identity);
            Assert.Equal(new OrderId(7), contact.Id);
        }

        private sealed class Prefixed(string prefix) : TypeHandlers.TypeHandler<Email, string>
        {
            public override string ToStored(Email value) => value.Address;

            public override Email FromStored(string value) => new(prefix + value);
        }
    }
}
