using System.Reflection;
using System.Text.RegularExpressions;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using cl2j.Database.SqlServer;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace cl2j.Database.IntegrationTests.DocumentationSamples
{
    /// <summary>What a sample of a page states and the run of its page does not reach.</summary>
    [Collection(SqlServerCollection.Name)]
    public class UncalledSamplesTests(SqlServerFixture fixture)
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        [Fact]
        public async Task The_row_reader_of_the_page_throws_when_a_column_is_missing()
        {
            await using var connection = new SqlConnection(fixture.ConnectionString);
            await connection.OpenAsync(Token);
            await using var command = connection.CreateCommand();

            command.CommandText = "SELECT 1 AS [Id], 'Bolt' AS [Name]";
            Assert.Equal(["Bolt"], await Names(command));

            command.CommandText = "SELECT 1 AS [Id]";
            var exception = await Assert.ThrowsAnyAsync<Exception>(() => Names(command));
            Assert.Contains("Name", exception.Message);
        }

        private static async Task<List<string>> Names(System.Data.Common.DbCommand command)
        {
            var names = new List<string>();
            await foreach (var product in Pages.RowReader.ProductRows.Read(command, new SqlServerCommandBuilder()))
                names.Add(product.Name);

            return names;
        }
    }

    /// <summary>
    ///     Runs, against a SQL Server, the code of the pages whose examples need one. The code is in the
    ///     generated region at the end of this file, one namespace for each page: a C# fence of the page
    ///     is a type declaration or a statement sample, between <c>//sample: Name</c> and <c>//end sample</c>.
    ///     <c>PageSamplesTests</c> of <c>cl2j.Database.Tests</c> checks that each fence of a page is its
    ///     sample, word for word, and that no fence is left out.
    ///     The statement samples of a page run in the order the page shows them, on a database of their own,
    ///     so a table a sample creates is there for the next one.
    ///     What a page says a sample prints is compared with what it prints, and the other results it states are
    ///     checked by the lines of <c>documentation-statements.txt</c>. A sample that cannot run says why in the
    ///     marker of its fence: <c>&lt;!-- compiled: Name, not run: reason --&gt;</c>.
    /// </summary>
    [Collection(SqlServerCollection.Name)]
    public class PageSamplesRunTests(SqlServerFixture fixture)
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        private const string Namespace = "cl2j.Database.IntegrationTests.DocumentationSamples.Pages.";

        public static TheoryData<string> Pages()
        {
            var pages = new TheoryData<string>();
            foreach (var page in typeof(PageSamplesRunTests).Assembly.GetTypes()
                         .Where(t => t.Namespace?.StartsWith(Namespace, StringComparison.Ordinal) == true && t is { IsAbstract: true, IsSealed: true, Name: "Samples" })
                         .Select(t => t.Namespace![Namespace.Length..]).OrderBy(n => n, StringComparer.Ordinal))
                pages.Add(page);

            return pages;
        }

        [Theory]
        [MemberData(nameof(Pages))]
        public async Task The_samples_of_a_page_run_in_order_on_a_database_of_their_own(string page)
        {
            var exempt = NotRun();
            var connectionString = await NewDatabase(page);
            var database = new SqlServerDatabase(connectionString, new DatabaseOptions { ConnectionString = connectionString }, NullLogger.Instance, new SqlServerCommandBuilder());
            await using var session = await database.OpenSession(Token);
            var samples = typeof(PageSamplesRunTests).Assembly.GetType($"{Namespace}{page}.Samples")!
                .GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .OrderBy(m => m.MetadataToken).ToList();
            var ran = 0;

            foreach (var method in samples.Where(m => !exempt.Contains(m.Name)))
            {
                var arguments = method.GetParameters().Select(p => Argument(p, database, session, connectionString)).ToArray();
                try
                {
                    await PrintedStatements.Run(method.Name, () => (Task)method.Invoke(null, arguments)!);
                    ran++;
                }
                catch (TargetInvocationException exception)
                {
                    Assert.Fail($"The sample {method.Name} of the page {page} failed: {exception.InnerException}");
                }
            }

            Assert.True(ran > 0 || samples.All(m => exempt.Contains(m.Name)), $"No sample of {page} ran.");
        }

        private static object? Argument(ParameterInfo parameter, IDatabase database, IDatabaseSession session, string connectionString)
        {
            var type = parameter.ParameterType;
            if (type == typeof(IDatabase))
                return database;
            if (type == typeof(IDatabaseSession))
                return session;
            if (type == typeof(IServiceCollection))
                return new ServiceCollection();
            if (type == typeof(CancellationToken))
                return Token;
            if (type == typeof(string))
                return parameter.Name == "connectionString" ? connectionString : "id-1";

            return Activator.CreateInstance(type);
        }

        //One database for each page, so that the tables of a page are not those of another.
        private async Task<string> NewDatabase(string page)
        {
            var name = $"Doc_{page}_{Guid.NewGuid():N}";
            await using (var connection = new SqlConnection(fixture.ConnectionString))
            {
                await connection.OpenAsync(Token);
                await using var command = connection.CreateCommand();
                command.CommandText = $"CREATE DATABASE [{name}]";
                await command.ExecuteNonQueryAsync(Token);
            }

            return new SqlConnectionStringBuilder(fixture.ConnectionString) { InitialCatalog = name }.ConnectionString;
        }

        //The samples a page says it does not run, from the marker of their fence.
        private static HashSet<string> NotRun()
        {
            var folder = AppContext.BaseDirectory;
            while (folder is not null && !Directory.Exists(Path.Combine(folder, "cl2j.Database.IntegrationTests")))
                folder = Path.GetDirectoryName(folder);

            var names = new HashSet<string>();
            foreach (var file in Directory.GetFiles(Path.Combine(folder!, "docs"), "*.md", SearchOption.AllDirectories).Append(Path.Combine(folder!, "README.md")))
            {
                foreach (Match match in Regex.Matches(File.ReadAllText(file), @"<!-- compiled: (\w+), not run: .+? -->"))
                    names.Add(match.Groups[1].Value);
            }

            return names;
        }
    }
}

//<generated pages>
#pragma warning disable CS1998, CS0219, CS0168, IDE0059, IDE0051, CA1822, CA1812, CA1852, CS8321, CS0162, CA1861, CA2007, xUnit1051, CS0618
namespace cl2j.Database.IntegrationTests.DocumentationSamples.Pages.Readme
{
    using System.Data;
    using System.Data.Common;
    using System.Text.Json;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;
    using cl2j.Database.CommandBuilders;
    using cl2j.Database.Configuration;
    using cl2j.Database.DataAnnotations;
    using cl2j.Database.Databases;
    using cl2j.Database.Descriptors;
    using cl2j.Database.Exceptions;
    using cl2j.Database.Helpers;
    using cl2j.Database.Keys;
    using cl2j.Database.SqlServer;
    using cl2j.Database.TypeHandlers;

    //sample: Readme1
    [Table("Sale")]
    public class Sale
    {
        [Column(Name = "Id", IsKey = true, KeyGenerator = typeof(GuidV7KeyGenerator))]
        public Guid Id { get; set; }                            // a version 7 Guid, generated on insert
    
        [Column(Name = "Customer", Length = 100, Required = true)]
        public string Customer { get; set; } = null!;
    
        [Column(Name = "Total", Length = 18, Decimals = 2)]
        public decimal Total { get; set; }
    
        [Column(Name = "Lines", Json = true)]                   // stored as JSON, no converter to write
        public List<string> Lines { get; set; } = [];
    }
    //end sample

    //sample: Readme4
    [Table("Order")]
    public class Order
    {
        [Column(Name = "Id", IsKey = true)]
        public int Id { get; set; }
    
        [Column(Name = "Total", Length = 18, Decimals = 2)]
        public decimal Total { get; set; }
    }
    
    public class OrderService(IDatabase database)
    {
        public Task<List<Order>> Recent()
            => database.Query<Order>("SELECT * FROM [Order] ORDER BY [Id] DESC");
    }
    //end sample

    //sample: Readme6
    public class ReportService([FromKeyedServices("reporting")] IDatabase reporting)
    {
        public Task<int> Rows() => reporting.Execute("SELECT 1");
    }
    //end sample

    //sample: Readme7
    [Table("Sample", Schema = "dbo")]
    public class Sample
    {
        [Column(Name = "Id", IsKey = true, KeyGenerator = typeof(GuidV7KeyGenerator))]
        public Guid Id { get; set; }
    
        [Column(Name = "Name", Length = 100, Required = true)]
        public string Name { get; set; } = null!;
    
        [Column(Name = "Note", Length = 500)]            // nullable: Required is false
        public string? Note { get; set; }
    
        [Column(Name = "Price", Length = 18, Decimals = 2)]
        public decimal Price { get; set; }
    
        [Column(Name = "CreatedAt")]
        public DateTimeOffset CreatedAt { get; set; }
    
        [Column(Name = "Tags", Json = true)]             // serialized to an nvarchar(max) column (SQL Server)
        public List<string> Tags { get; set; } = [];
    
        [Ignore]
        public string DisplayName => Name.ToUpperInvariant();
    }
    //end sample

    //sample: Readme8
    public class SampleRepository(IDatabase database)
    {
        private readonly IDatabaseTable<Sample> samples = database.Table<Sample>();
    
        public Task<List<Sample>> All() => samples.Query();
    
        // WHERE built from the properties of the anonymous object (combined with AND, equality).
        public Task<List<Sample>> ByName(string name) => samples.Query(new { Name = name });
    
        public Task<Sample?> One(string name) => samples.QuerySingle(new { Name = name });
    
        public Task<List<Sample>> ByIds(IEnumerable<Guid> ids) => samples.QueryKeys(ids.Cast<object>());
    
        // Raw SQL, parameters from an anonymous object.
        public Task<List<Sample>> Cheap(decimal max)
            => database.Query<Sample>("SELECT * FROM [Sample] WHERE [Price] < @max", new { max });
    
        public Task<bool> Exists(string name) => samples.Exists(new { Name = name });
    
        // The generated key is written to the entity.
        public Task Add(Sample sample) => samples.Insert(sample);
    
        // WHERE on the key column(s).
        public Task Save(Sample sample) => samples.Update(sample);
    
        // Updates a single column (keys go into the WHERE clause).
        public Task Rename(Sample sample, string name) => samples.UpdateColumn(sample, "Name", name);
    
        public Task Remove(Guid id) => samples.DeleteKey(id);
    
        public Task<int> Purge() => database.Execute("DELETE FROM [Sample] WHERE [Price] = 0");
    }
    //end sample

    //sample: Readme12
    public sealed record Email(string Address);
    
    [Table("Subscribers")]
    public class Subscriber
    {
        public int Id { get; set; }
    
        [Column(Length = 100)]
        public Email Contact { get; set; } = null!;
    }
    //end sample

    //sample: Readme14
    public sealed class TicketKeys : KeyGenerator<string>
    {
        public override string NewKey(ColumnDescriptor column)
            => "tck_" + Guid.CreateVersion7().ToString("N");
    }
    
    [Table("Ticket")]
    public class Ticket
    {
        [Column(Name = "Id", IsKey = true, KeyGenerator = typeof(TicketKeys), Length = 36)]
        public string Id { get; set; } = null!;
    }
    //end sample

    public static class Samples
    {
        public static async Task Readme2(IDatabase database)
        {
            //sample: Readme2
            var sales = database.Table<Sale>();
            await sales.CreateTableIfRequired();
            
            var sale = new Sale { Customer = "Ada", Total = 42m, Lines = ["tea", "cake"] };
            await sales.Insert(sale);                                               // sale.Id is set
            Assert.Equal(7, sale.Id.Version); //stated
            Assert.StartsWith("[", await Stated.Scalar(database, "SELECT TOP 1 [Lines] FROM [Sale]")); //stated
            Assert.NotEqual(Guid.Empty, sale.Id); //stated
            var byAda = await sales.Query(new { Customer = "Ada" });                // WHERE Customer = @Customer
            Assert.Equal("Ada", Assert.Single(byAda).Customer); //stated
            var same = await sales.QueryKey(sale.Id);                               // by the key column
            Assert.Equal(sale.Id, same!.Id); //stated
            
            var manySales = Enumerable.Range(0, 1000).Select(i => new Sale { Customer = "c" + i, Total = i });
            await sales.BulkInsert(manySales);                                      // one SqlBulkCopy call
            Assert.Equal(1001, (await sales.Query()).Count); //stated
            //end sample
        }

        public static async Task Readme3(IServiceCollection services, string connectionString)
        {
            //sample: Readme3
            services.AddSqlServerDatabase(o => o.ConnectionString = connectionString);
            //end sample
        }

        public static async Task Readme9(IDatabase database)
        {
            //sample: Readme9
            var samples = database.Table<Sample>();
            await samples.CreateTableIfRequired();                        // also: TableExists, CreateTable, DropTable, DropTableIfExists
            Assert.EndsWith("(500) NULL", await Stated.Column(database, "Sample", "Note")); //stated
            Assert.Equal("nvarchar(max) NULL", await Stated.Column(database, "Sample", "Tags")); //stated
            { //stated
                var repository = new SampleRepository(database); //stated
                var kept = new Sample { Name = "Repository", Price = 5m }; //stated
                await repository.Add(kept); //stated
                Assert.NotEqual(Guid.Empty, kept.Id); //stated
                Assert.Equal(kept.Id, Assert.Single(await repository.ByName("Repository")).Id); //stated
                Assert.Empty(await repository.ByName("Nobody")); //stated
                Assert.Equal(kept.Id, (await repository.One("Repository"))!.Id); //stated
                Assert.Single(await repository.ByIds([kept.Id])); //stated
                Assert.Single(await repository.Cheap(10m)); //stated
                Assert.Empty(await repository.Cheap(1m)); //stated
                kept.Price = 6m; //stated
                await repository.Save(kept); //stated
                Assert.Equal(6m, (await repository.One("Repository"))!.Price); //stated
                kept.Price = 7m; //stated
                await repository.Rename(kept, "Renamed"); //stated
                Assert.True(await repository.Exists("Renamed")); //stated
                Assert.Equal(6m, (await repository.One("Renamed"))!.Price); //stated
                await repository.Remove(kept.Id); //stated
                Assert.False(await repository.Exists("Renamed")); //stated
            } //stated
            
            await samples.BulkInsert([new Sample { Name = "Ada", Price = 1m }, new Sample { Name = "Bob", Price = 2m }]);   // SqlBulkCopy; generated keys are set as the rows are read
            Assert.Equal(2, (await samples.Query()).Select(s => s.Id).Where(key => key != Guid.Empty).Distinct().Count()); //stated
            var one = (await samples.Query(new { Name = "Ada" })).Single();
            var same = await samples.QueryKey(one.Id);                    // by the single key column
            Assert.Equal(one.Id, same!.Id); //stated
            var some = await samples.QueryKeys([one.Id]);                 // IN (...) queries, batched; keys is IEnumerable<object>
            Assert.Equal(one.Id, Assert.Single(some).Id); //stated
            
            await using (var session = await database.BeginTransaction())
            {
                await session.Table<Sample>().Delete(one);                // by the key column(s) of the instance
                await session.Commit();                                   // disposed without a commit: rolled back
                Assert.Null(await samples.QueryKey(one.Id)); //stated
                await using (var undone = await database.BeginTransaction()) //stated
                    await undone.Table<Sample>().Insert(new Sample { Name = "Undone" }); //stated
                Assert.False(await samples.Exists(new { Name = "Undone" })); //stated
            }
            //end sample
        }

        public static async Task Readme10(IDatabase database)
        {
            //sample: Readme10
            var archive = database.Table<Sample>("SampleArchive");            // opens a connection per operation
            await archive.CreateTableIfRequired();
            await archive.BulkInsert([new Sample { Name = "Old", Price = 3m }]);
            var found = await archive.Query(new { Name = "Old" });
            
            // On a session, the view carries its transaction
            await using var session = await database.BeginTransaction();
            await session.Table<Sample>("SampleArchive").Insert(new Sample { Name = "New", Price = 4m });
            await session.Commit();
            //end sample
        }

        public static async Task Readme11(IServiceCollection services, string connectionString)
        {
            //sample: Readme11
            // For every operation of one database
            services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
                .MapTable<Sample>("TenantSamples");
            //end sample
        }

        public static async Task Readme13(IServiceCollection services, string connectionString)
        {
            //sample: Readme13
            services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
                .AddTypeHandler<Email, string>(email => email.Address, address => new Email(address));
            
            await using var provider = services.BuildServiceProvider();
            var subscribers = provider.GetRequiredService<IDatabase>().Table<Subscriber>();
            
            await subscribers.DropTableIfExists();
            await subscribers.CreateTable();                             // Contact is varchar(100)
            Assert.StartsWith("varchar(100) ", await Stated.Column(provider.GetRequiredService<IDatabase>(), "Subscribers", "Contact")); //stated
            await subscribers.Insert(new Subscriber { Contact = new Email("ada@example.com") });
            
            var found = await subscribers.Query(new { Contact = new Email("ada@example.com") });
            Console.WriteLine(found.Single().Contact.Address);           // ada@example.com
            //end sample
        }

    }
}

namespace cl2j.Database.IntegrationTests.DocumentationSamples.Pages.EntitiesAndAttributes
{
    using System.Data;
    using System.Data.Common;
    using System.Text.Json;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;
    using cl2j.Database.CommandBuilders;
    using cl2j.Database.Configuration;
    using cl2j.Database.DataAnnotations;
    using cl2j.Database.Databases;
    using cl2j.Database.Descriptors;
    using cl2j.Database.Exceptions;
    using cl2j.Database.Helpers;
    using cl2j.Database.Keys;
    using cl2j.Database.SqlServer;
    using cl2j.Database.TypeHandlers;

    //sample: EntitiesAndAttributes1
    [Table("Sample", Schema = "dbo")]
    public class Sample
    {
        [Column(Name = "Id", IsKey = true)]
        public int Id { get; set; }
    
        [Column(Name = "Name", Length = 100, Required = true)]
        public string Name { get; set; } = null!;
    
        [Column(Name = "Note", Length = 500)]            // optional: Required is false
        public string? Note { get; set; }
    
        [Column(Name = "Price", Length = 18, Decimals = 2)]
        public decimal Price { get; set; }
    
        [Column(Name = "CreatedAt")]
        public DateTimeOffset CreatedAt { get; set; }
    
        [Column(Name = "Tags", Json = true)]             // serialized to an nvarchar(max) column
        public List<string> Tags { get; set; } = [];
    
        [Ignore]
        public string DisplayName => Name.ToUpperInvariant();
    }
    //end sample

    public static class Samples
    {
    }
}

namespace cl2j.Database.IntegrationTests.DocumentationSamples.Pages.ErrorsAndDiagnostics
{
    using System.Data;
    using System.Data.Common;
    using System.Text.Json;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;
    using cl2j.Database.CommandBuilders;
    using cl2j.Database.Configuration;
    using cl2j.Database.DataAnnotations;
    using cl2j.Database.Databases;
    using cl2j.Database.Descriptors;
    using cl2j.Database.Exceptions;
    using cl2j.Database.Helpers;
    using cl2j.Database.Keys;
    using cl2j.Database.SqlServer;
    using cl2j.Database.TypeHandlers;

    public static class Samples
    {
        public static async Task ErrorsAndDiagnostics1(IServiceCollection services, string connectionString)
        {
            //sample: ErrorsAndDiagnostics1
            services.AddSqlServerDatabase(o =>
            {
                o.ConnectionString = connectionString;
                o.TraceLevel = LogLevel.Debug;            // the text of every statement of a table view
                o.ExceptionLevel = LogLevel.Error;        // a failure is logged here, then rethrown
            });
            var log = Stated.Logs(services); //stated
            await using var statedProvider = services.BuildServiceProvider(); //stated
            var statedDatabase = statedProvider.GetRequiredService<IDatabase>(); //stated
            await statedDatabase.Table<GettingStarted.Customer>().CreateTable(); //stated
            Assert.Contains(log, entry => entry.Level == LogLevel.Debug && entry.Text.Contains("CREATE TABLE")); //stated
            await Assert.ThrowsAnyAsync<Exception>(() => statedDatabase.Execute("SELECT [Missing]")); //stated
            Assert.Contains(log, entry => entry.Level == LogLevel.Error); //stated
            //end sample
        }

    }
}

namespace cl2j.Database.IntegrationTests.DocumentationSamples.Pages.Extending
{
    using System.Data;
    using System.Data.Common;
    using System.Text.Json;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;
    using cl2j.Database.CommandBuilders;
    using cl2j.Database.Configuration;
    using cl2j.Database.DataAnnotations;
    using cl2j.Database.Databases;
    using cl2j.Database.Descriptors;
    using cl2j.Database.Exceptions;
    using cl2j.Database.Helpers;
    using cl2j.Database.Keys;
    using cl2j.Database.SqlServer;
    using cl2j.Database.TypeHandlers;

    //sample: Extending1
    public sealed record Email(string Address);
    
    public readonly record struct OrderId(int Value);
    
    public sealed class EmailHandler : TypeHandler<Email, string>
    {
        public override string ToStored(Email value) => value.Address;
    
        public override Email FromStored(string value) => new(value);
    }
    
    [Table("Orders")]
    public class Order
    {
        public OrderId Id { get; set; }                       // int IDENTITY PRIMARY KEY
    
        [Column(Length = 100, Required = true)]
        public Email Contact { get; set; } = null!;           // varchar(100) NOT NULL
    
        [Column(Length = 100)]
        public Email? Backup { get; set; }                    // varchar(100) NULL
    }
    //end sample

    //sample: Extending3
    public sealed class UtcDateTimeHandler : TypeHandler<DateTime, DateTime>
    {
        // A value of Unspecified kind is taken as local time.
        public override DateTime ToStored(DateTime value) => value.ToUniversalTime();
    
        public override DateTime FromStored(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
    }
    
    [Table("Visits")]
    public class Visit
    {
        public int Id { get; set; }
    
        public DateTime At { get; set; }
    
        public DateTime? Left { get; set; }
    }
    //end sample

    //sample: Extending7
    public enum Priority
    {
        Low,
        Normal,
        High
    }
    
    [Table("Tickets")]
    public class Ticket
    {
        public int Id { get; set; }
    
        [Column(Length = 10)]
        public Priority Priority { get; set; }               // varchar(10), nullable unless Required
    
        [Column(Length = 10)]
        public Priority? Previous { get; set; }
    }
    //end sample

    //sample: Extending9
    [Table("Products")]
    public class Product
    {
        public int Id { get; set; }
    
        [Column(TypeName = "nvarchar(100)", Required = true)]
        public string Name { get; set; } = null!;
    
        [Column(TypeName = "money")]
        public decimal Price { get; set; }
    }
    //end sample

    //sample: Extending11
    public sealed class YesNoHandler : TypeHandler<bool, string>
    {
        public override string ToStored(bool value) => value ? "Y" : "N";
    
        public override bool FromStored(string value) => value == "Y";
    
        public override string? GetColumnType(ColumnDescriptor column) => "char(1)";
    }
    
    public sealed class HouseRules(TypeMapper inner) : DelegatingTypeMapper(inner)
    {
        private readonly YesNoHandler yesNo = new();
    
        // Theirs first: a handler registered for bool wins, ours only fills in, for a name starting with "Is".
        public override TypeHandler? GetHandler(ColumnDescriptor column)
            => base.GetHandler(column)
                ?? (column.Property.PropertyType == typeof(bool) && column.Property.Name.StartsWith("Is", StringComparison.Ordinal) ? yesNo : null);
    
        // Ours first: every string is Unicode. No conversion is involved.
        public override string? GetColumnType(ColumnDescriptor column)
        {
            if (column.Property.PropertyType != typeof(string))
                return base.GetColumnType(column);
    
            var length = column.Length;
            return length > 0 ? $"nvarchar({length})" : "nvarchar(max)";
        }
    }
    
    [Table("Members")]
    public class Member
    {
        public int Id { get; set; }
    
        [Column(Length = 100, Required = true)]
        public string Name { get; set; } = null!;      // nvarchar(100)
    
        public bool IsActive { get; set; }             // char(1), Y or N
    
        public bool Newsletter { get; set; }           // bit
    }
    //end sample

    //sample: Extending13
    public sealed class HouseYesNoHandler : TypeHandler<bool, string>
    {
        public override string ToStored(bool value) => value ? "Y" : "N";
    
        public override bool FromStored(string value) => value == "Y";
    }
    
    public sealed class HouseTypes : TypeMapper
    {
        private readonly HouseYesNoHandler yesNo = new();
    
        public override TypeHandler? GetHandler(ColumnDescriptor column) => TypeOf(column) == typeof(bool) ? yesNo : null;
    
        public override string? GetColumnType(ColumnDescriptor column)
        {
            var type = TypeOf(column);
            var length = column.Length;
    
            if (type == typeof(int)) return "int";
            if (type == typeof(bool)) return "char(1)";
            if (type == typeof(decimal)) return "decimal(19,4)";
            if (type == typeof(string)) return length > 0 ? $"nvarchar({length})" : "nvarchar(max)";
    
            return null;   // CREATE TABLE refuses the column
        }
    
        private static Type TypeOf(ColumnDescriptor column)
            => Nullable.GetUnderlyingType(column.Property.PropertyType) ?? column.Property.PropertyType;
    }
    
    [Table("Bills")]
    public class Bill
    {
        public int Id { get; set; }
    
        [Column(Length = 100, Required = true)]
        public string Customer { get; set; } = null!;
    
        public decimal Total { get; set; }
    
        public bool Paid { get; set; }
    }
    
    [Table("Measures")]
    public class Measure
    {
        public int Id { get; set; }
    
        public double Value { get; set; }
    }
    //end sample

    //sample: Extending15
    /// <summary>Keys that sort by day, then by time: "inv_20261219_" and 32 hexadecimal characters.</summary>
    public sealed class DatedKeys : KeyGenerator<string>
    {
        public override string NewKey(ColumnDescriptor column)
            => $"inv_{DateTime.UtcNow:yyyyMMdd}_{Guid.CreateVersion7():N}";
    }
    
    [Table("Invoices")]
    public class Invoice
    {
        [Column(IsKey = true, KeyGenerator = typeof(DatedKeys), Length = 50)]
        public string Id { get; set; } = null!;
    
        [Column(Length = 18, Decimals = 2)]
        public decimal Total { get; set; }
    }
    //end sample

    //sample: Extending17
    [Table("Ledger")]
    public class LedgerEntry
    {
        [Column(IsKey = true)]
        public int Id { get; set; }
    
        [Column(Length = 50)]
        public string Customer { get; set; } = "";
    
        [Column(Length = 18, Decimals = 2)]
        public decimal Total { get; set; }
    }
    //end sample

    //sample: Extending21
    public class ShortKeyCommandBuilder : SqlServerCommandBuilder
    {
        // The server numbers a short key too.
        protected override bool IsServerSuppliedType(Type storedType)
            => storedType == typeof(short) || base.IsServerSuppliedType(storedType);
    }
    //end sample

    public static class Samples
    {
        public static async Task Extending2(IServiceCollection services, string connectionString)
        {
            //sample: Extending2
            services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
                .AddTypeHandler(new EmailHandler())                                         // a class
                .AddTypeHandler<OrderId, int>(id => id.Value, value => new OrderId(value)); // or two functions
            
            await using var provider = services.BuildServiceProvider();
            var orders = provider.GetRequiredService<IDatabase>().Table<Order>();
            
            await orders.DropTableIfExists();
            await orders.CreateTable();
            Assert.Equal("int IDENTITY PRIMARY KEY", await Stated.Column(provider.GetRequiredService<IDatabase>(), "Orders", "Id")); //stated
            Assert.Equal("varchar(100) NOT NULL", await Stated.Column(provider.GetRequiredService<IDatabase>(), "Orders", "Contact")); //stated
            Assert.Equal("varchar(100) NULL", await Stated.Column(provider.GetRequiredService<IDatabase>(), "Orders", "Backup")); //stated
            
            var order = new Order { Contact = new Email("ada@example.com") };
            await orders.Insert(order);                                  // order.Id is the server's number
            Assert.Equal(1, order.Id.Value); //stated
            await orders.BulkInsert([new Order { Contact = new Email("bob@example.com"), Backup = new Email("b@example.com") }]);
            
            var found = (await orders.Query(new { Contact = new Email("ada@example.com") })).Single();
            Console.WriteLine($"{found.Id == order.Id} {found.Contact.Address} {found.Backup is null}");   // True ada@example.com True
            //end sample
        }

        public static async Task Extending4(IServiceCollection services, string connectionString)
        {
            //sample: Extending4
            services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
                .AddTypeHandler(new UtcDateTimeHandler());
            
            await using var provider = services.BuildServiceProvider();
            var database = provider.GetRequiredService<IDatabase>();
            var visits = database.Table<Visit>();
            
            await visits.DropTableIfExists();
            await visits.CreateTable();
            var unspecified = new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Unspecified); //stated
            Assert.Equal(DateTime.SpecifyKind(unspecified, DateTimeKind.Local).ToUniversalTime(), new UtcDateTimeHandler().ToStored(unspecified)); //stated
            
            var now = DateTime.Now;                                        // local time
            await visits.Insert(new Visit { At = now });
            await visits.BulkInsert([new Visit { At = now, Left = now }]);
            
            foreach (var visit in await visits.Query())
                Console.WriteLine($"{visit.At.Kind} {(visit.At - now.ToUniversalTime()).Duration() < TimeSpan.FromSeconds(1)}");   // Utc True
            
            // A DateTime in a parameter object goes through the handler too.
            var recent = await database.Query<Visit>("SELECT * FROM [Visits] WHERE [At] > @since", new { since = now.AddMinutes(-1) });
            Console.WriteLine(recent.Count);                               // 2
            //end sample
        }

        public static async Task Extending8(IServiceCollection services, string connectionString)
        {
            //sample: Extending8
            services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
                .AddTypeHandler<Priority, string>(p => p.ToString(), s => Enum.Parse<Priority>(s));
            
            await using var provider = services.BuildServiceProvider();
            var database = provider.GetRequiredService<IDatabase>();
            var tickets = database.Table<Ticket>();
            
            await tickets.DropTableIfExists();
            await tickets.CreateTable();
            Assert.Equal("varchar(10) NULL", await Stated.Column(database, "Tickets", "Priority")); //stated
            
            await tickets.Insert(new Ticket { Priority = Priority.High });
            await tickets.BulkInsert([new Ticket { Priority = Priority.Low, Previous = Priority.Normal }]);
            
            var high = (await tickets.Query(new { Priority = Priority.High })).Single();
            Console.WriteLine($"{high.Priority} {high.Previous is null}");                                     // High True
            Console.WriteLine((await database.Query<Ticket>("SELECT * FROM [Tickets] WHERE [Priority] = 'Low'")).Count);   // 1
            //end sample
        }

        public static async Task Extending10(IServiceCollection services, string connectionString)
        {
            //sample: Extending10
            services.AddSqlServerDatabase(o => o.ConnectionString = connectionString);
            
            await using var provider = services.BuildServiceProvider();
            var products = provider.GetRequiredService<IDatabase>().Table<Product>();
            
            await products.DropTableIfExists();
            await products.CreateTable();
            
            await products.Insert(new Product { Name = "Crème 焼き", Price = 4.5m });
            await products.BulkInsert([new Product { Name = "Thé", Price = 3m }]);
            
            var found = (await products.Query(new { Name = "Crème 焼き" })).Single();
            Console.WriteLine($"{found.Name == "Crème 焼き"} {found.Price == 4.5m}");     // True True
            //end sample
        }

        public static async Task Extending12(IServiceCollection services, string connectionString)
        {
            //sample: Extending12
            services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
                .UseTypeMapper(ours => new HouseRules(ours));
            
            await using var provider = services.BuildServiceProvider();
            var database = provider.GetRequiredService<IDatabase>();
            var members = database.Table<Member>();
            { //stated
                var theirs = new ServiceCollection(); //stated
                theirs.AddSqlServerDatabase(o => o.ConnectionString = connectionString) //stated
                    .AddTypeHandler<bool, int>(value => value ? 1 : 0, stored => stored == 1) //stated
                    .UseTypeMapper(ours => new HouseRules(ours)) //stated
                    .MapTable<Member>("TheirMembers"); //stated
                await using var theirProvider = theirs.BuildServiceProvider(); //stated
                var theirDatabase = theirProvider.GetRequiredService<IDatabase>(); //stated
                await theirDatabase.Table<Member>().CreateTable(); //stated
                Assert.StartsWith("int ", await Stated.Column(theirDatabase, "TheirMembers", "IsActive")); //stated
            } //stated
            
            await members.DropTableIfExists();
            await members.CreateTable();
            Assert.Equal("nvarchar(100) NOT NULL", await Stated.Column(database, "Members", "Name")); //stated
            Assert.StartsWith("bit ", await Stated.Column(database, "Members", "Newsletter")); //stated
            
            await members.Insert(new Member { Name = "Zoë 焼き", IsActive = true });
            await members.BulkInsert([new Member { Name = "Bob", Newsletter = true }]);
            Assert.StartsWith("char(1) ", await Stated.Column(database, "Members", "IsActive")); //stated
            Assert.Equal("NY", await Stated.Scalar(database, "SELECT STRING_AGG([IsActive], '') WITHIN GROUP (ORDER BY [IsActive]) FROM [Members]")); //stated
            
            var active = (await members.Query(new { IsActive = true })).Single();
            Console.WriteLine($"{active.Name == "Zoë 焼き"} {active.IsActive} {active.Newsletter}");   // True True False
            Console.WriteLine((await database.Query<Member>("SELECT * FROM [Members] WHERE [IsActive] = 'Y'")).Count);   // 1
            //end sample
        }

        public static async Task Extending14(IServiceCollection services, string connectionString)
        {
            //sample: Extending14
            services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
                .UseTypeMapper(_ => new HouseTypes());
            
            await using var provider = services.BuildServiceProvider();
            var database = provider.GetRequiredService<IDatabase>();
            var bills = database.Table<Bill>();
            
            await bills.DropTableIfExists();
            await bills.CreateTable();
            
            await bills.Insert(new Bill { Customer = "Ada", Total = 12.5m, Paid = true });
            await bills.BulkInsert([new Bill { Customer = "Bob", Total = 3m }]);
            
            var paid = (await bills.Query(new { Paid = true })).Single();
            Console.WriteLine($"{paid.Customer} {paid.Total == 12.5m} {paid.Paid}");   // Ada True True
            
            try
            {
                await database.Table<Measure>().CreateTable();
            }
            catch (DatabaseException)
            {
                Console.WriteLine("refused");                                          // refused: double is not in the table
            }
            //end sample
        }

        public static async Task Extending16(IServiceCollection services, string connectionString)
        {
            //sample: Extending16
            services.AddSqlServerDatabase(o => o.ConnectionString = connectionString);
            
            await using var provider = services.BuildServiceProvider();
            var invoices = provider.GetRequiredService<IDatabase>().Table<Invoice>();
            
            await invoices.DropTableIfExists();
            await invoices.CreateTable();
            
            var invoice = new Invoice { Total = 10m };
            await invoices.Insert(invoice);
            Assert.Matches("^inv_[0-9]{8}_[0-9a-f]{32}$", invoice.Id); //stated
            Assert.Equal("20261219".Length, invoice.Id.Split('_')[1].Length); //stated
            await invoices.BulkInsert([new Invoice { Total = 20m }]);
            
            Console.WriteLine($"{invoice.Id.StartsWith("inv_")} {invoice.Id.Length}");                  // True 45
            Console.WriteLine((await invoices.Query()).All(i => i.Id.StartsWith("inv_")));              // True
            Console.WriteLine((await invoices.NewKey()).StartsWith("inv_"));                          // True
            //end sample
        }

        public static async Task Extending18(IServiceCollection services, string connectionString)
        {
            //sample: Extending18
            services.AddSqlServerDatabase(o => o.ConnectionString = connectionString);
            services.AddSqlServerDatabase("tenant", o => o.ConnectionString = connectionString)
                .MapTable<LedgerEntry>("TenantLedger");                // this database keeps its entries there
            
            await using var provider = services.BuildServiceProvider();
            var database = provider.GetRequiredService<IDatabase>();
            var tenant = provider.GetRequiredKeyedService<IDatabase>("tenant");
            
            var current = database.Table<LedgerEntry>();                   // the table of [Table]
            var archive = database.Table<LedgerEntry>("LedgerArchive");    // a table named at run time
            
            foreach (var table in new[] { current, archive, tenant.Table<LedgerEntry>() })
            {
                await table.DropTableIfExists();
                await table.CreateTable();
            }
            
            await current.Insert(new LedgerEntry { Customer = "Ada", Total = 10m });
            await current.Insert(new LedgerEntry { Customer = "Bob", Total = 20m });
            await tenant.Table<LedgerEntry>().Insert(new LedgerEntry { Customer = "Cy", Total = 30m });
            Assert.Equal("Cy", await Stated.Scalar(database, "SELECT [Customer] FROM [TenantLedger]")); //stated
            Assert.Equal(["Ada", "Bob"], (await current.Query()).Select(e => e.Customer).Order()); //stated
            Assert.Empty(await archive.Query()); //stated
            
            // Move the entries to the archive, in one transaction
            await using (var session = await database.BeginTransaction())
            {
                var from = session.Table<LedgerEntry>();
                var to = session.Table<LedgerEntry>("LedgerArchive");
                var gone = new LedgerEntry { Customer = "gone" }; //stated
                await to.Insert(gone); //stated
                await to.Delete(gone); //stated
            
                var entries = await from.Query();
                await to.BulkInsert(entries);                          // the archive numbers its own rows
                foreach (var entry in entries)
                    await from.Delete(entry);
            
                await session.Commit();
                Assert.Equal([2, 3], (await archive.Query()).Select(e => e.Id).Order()); //stated
            }
            
            Console.WriteLine((await current.Query()).Count);                                              // 0
            Console.WriteLine(string.Join(" ", (await archive.Query()).Select(e => e.Customer).Order()));  // Ada Bob
            Console.WriteLine((await tenant.Table<LedgerEntry>().Query()).Single().Customer);              // Cy
            //end sample
        }

    }
}

namespace cl2j.Database.IntegrationTests.DocumentationSamples.Pages.GettingStarted
{
    using System.Data;
    using System.Data.Common;
    using System.Text.Json;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;
    using cl2j.Database.CommandBuilders;
    using cl2j.Database.Configuration;
    using cl2j.Database.DataAnnotations;
    using cl2j.Database.Databases;
    using cl2j.Database.Descriptors;
    using cl2j.Database.Exceptions;
    using cl2j.Database.Helpers;
    using cl2j.Database.Keys;
    using cl2j.Database.SqlServer;
    using cl2j.Database.TypeHandlers;

    //sample: GettingStarted1
    [Table("Customer")]
    public class Customer
    {
        [Column(Name = "Id", IsKey = true)]
        public int Id { get; set; }
    
        [Column(Name = "Name", Length = 100, Required = true)]
        public string Name { get; set; } = null!;
    
        [Column(Name = "Email", Length = 200)]
        public string? Email { get; set; }
    
        [Column(Name = "CreatedAt")]
        public DateTimeOffset CreatedAt { get; set; }
    }
    //end sample

    public static class Samples
    {
        public static async Task GettingStarted2(IServiceCollection services, string connectionString)
        {
            //sample: GettingStarted2
            services.AddSqlServerDatabase(o => o.ConnectionString = connectionString);
            //end sample
        }

        public static async Task GettingStarted4(string connectionString)
        {
            //sample: GettingStarted4
            var collection = new ServiceCollection();
            collection.AddSqlServerDatabase(o => o.ConnectionString = connectionString);
            using var provider = collection.BuildServiceProvider();
            
            var db = provider.GetRequiredService<IDatabase>();
            //end sample
        }

        public static async Task GettingStarted5(IDatabase database)
        {
            //sample: GettingStarted5
            var customers = database.Table<Customer>();
            await database.Table<EntitiesAndAttributes.Sample>().CreateTable(); //stated
            Assert.EndsWith("(500) NULL", await Stated.Column(database, "Sample", "Note")); //stated
            await database.Table<EntitiesAndAttributes.Sample>().DropTable(); //stated
            await database.Table<EntitiesAndAttributes.Sample>().CreateTable(); //stated
            Assert.Equal("nvarchar(max) NULL", await Stated.Column(database, "Sample", "Tags")); //stated
            await database.Table<EntitiesAndAttributes.Sample>().DropTable(); //stated
            await customers.CreateTableIfRequired();
            
            var customer = new Customer { Name = "Ada", Email = "ada@example.com", CreatedAt = DateTimeOffset.UtcNow };
            await customers.Insert(customer);
            // customer.Id is now the number the server gave it.
            
            var again = await customers.QueryKeys([customer.Id]);
            Assert.True(customer.Id > 0); //stated
            Assert.Equal(customer.Id, Assert.Single(again).Id); //stated
            var byName = await customers.Query(new { Name = "Ada" });
            var one = await customers.QuerySingle(new { Id = customer.Id });
            
            customer.Email = null;
            await customers.Update(customer);
            
            await customers.DeleteKey(customer.Id);
            //end sample
        }

    }
}

namespace cl2j.Database.IntegrationTests.DocumentationSamples.Pages.InsertUpdateDelete
{
    using System.Data;
    using System.Data.Common;
    using System.Text.Json;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;
    using cl2j.Database.CommandBuilders;
    using cl2j.Database.Configuration;
    using cl2j.Database.DataAnnotations;
    using cl2j.Database.Databases;
    using cl2j.Database.Descriptors;
    using cl2j.Database.Exceptions;
    using cl2j.Database.Helpers;
    using cl2j.Database.Keys;
    using cl2j.Database.SqlServer;
    using cl2j.Database.TypeHandlers;

    //sample: InsertUpdateDelete1
    [Table("Customer")]
    public class Customer
    {
        [Column(Name = "Id", IsKey = true)]
        public int Id { get; set; }
    
        [Column(Name = "Name", Length = 100, Required = true)]
        public string Name { get; set; } = null!;
    
        [Column(Name = "Email", Length = 200)]
        public string? Email { get; set; }
    
        [Column(Name = "CreatedAt")]
        public DateTimeOffset CreatedAt { get; set; }
    }
    
    [Table("Counter")]
    public class Counter
    {
        public int Id { get; set; }
    
        [Column(Length = 20)]
        public string Label { get; set; } = string.Empty;
    }
    //end sample

    //sample: InsertUpdateDelete5
    [Table("Setting")]
    public class Setting
    {
        [Column(IsKey = true, KeySource = KeySource.Caller, Length = 100)]
        public string Name { get; set; } = string.Empty;
    
        [Column(Length = 400)]
        public string Value { get; set; } = string.Empty;
    
        public DateTimeOffset CreatedAt { get; set; }
    }
    
    [Table("Subscriber")]
    public class Subscriber
    {
        public int Id { get; set; }
    
        [Column(Length = 200, TypeName = "varchar(200)")]
        public string Email { get; set; } = string.Empty;
    
        [Column(Length = 100)]
        public string Name { get; set; } = string.Empty;
    
        public DateTimeOffset CreatedAt { get; set; }
    }
    //end sample

    public static class Samples
    {
        public static async Task InsertUpdateDelete2(IDatabase database)
        {
            //sample: InsertUpdateDelete2
            var customers = database.Table<Customer>();
            await customers.CreateTableIfRequired();
            
            var customer = new Customer { Name = "Ada", CreatedAt = DateTimeOffset.UtcNow };
            await customers.Insert(customer);                      // customer.Id is the server's number
            Assert.True(customer.Id > 0); //stated
            
            customer.Email = "ada@example.com";
            await customers.Update(customer);                      // every column, WHERE on the key column(s)
            Assert.Equal("ada@example.com", (await customers.QueryKey(customer.Id))!.Email); //stated
            await customers.UpdateColumn(customer, "Name", "Ada L.");   // one column; the key goes in the WHERE
            Assert.Equal("Ada L.", (await customers.QueryKey(customer.Id))!.Name); //stated
            Assert.Equal("ada@example.com", (await customers.QueryKey(customer.Id))!.Email); //stated
            
            await customers.Delete(customer);                      // by the key value(s) of the instance
            Assert.Null(await customers.QueryKey(customer.Id)); //stated
            await customers.Insert(customer); //stated
            await customers.DeleteKey(customer.Id);                // by key value
            Assert.Null(await customers.QueryKey(customer.Id)); //stated
            //end sample
        }

        public static async Task InsertUpdateDelete3(IDatabase database)
        {
            //sample: InsertUpdateDelete3
            await database.Table<Counter>().CreateTableIfRequired();
            var id = await database.Table<Counter>().Insert<int>(new Counter { Label = "a" });     // the identity value
            Assert.True(id > 0); //stated
            Assert.Equal("a", (await database.Table<Counter>().QueryKey(id))!.Label); //stated
            //end sample
        }

        public static async Task InsertUpdateDelete6(IDatabase database)
        {
            //sample: InsertUpdateDelete6
            var settings = database.Table<Setting>();
            await settings.CreateTableIfRequired();
            
            // Adds the row, or writes every column outside the key on the row that has that key
            await settings.Upsert(new Setting { Name = "theme", Value = "dark", CreatedAt = DateTimeOffset.UtcNow });
            Assert.Equal("dark", (await settings.QueryKey("theme"))!.Value); //stated
            
            // Adds the row only: false when the key is taken, and that row stays as it is
            var added = await settings.InsertIfNotExists(new Setting { Name = "theme", Value = "light" });
            Assert.False(added); //stated
            Assert.Equal("dark", (await settings.QueryKey("theme"))!.Value); //stated
            var writtenAt = (await settings.QueryKey("theme"))!.CreatedAt; //stated
            
            // CreatedAt is written when the row is added, and kept afterwards
            await settings.Upsert(new Setting { Name = "theme", Value = "light", CreatedAt = DateTimeOffset.UtcNow },
                insertOnly: x => x.CreatedAt);
                Assert.Equal(writtenAt, (await settings.QueryKey("theme"))!.CreatedAt); //stated
                Assert.Equal("light", (await settings.QueryKey("theme"))!.Value); //stated
            //end sample
        }

        public static async Task InsertUpdateDelete7(IDatabase database)
        {
            //sample: InsertUpdateDelete7
            var subscribers = database.Table<Subscriber>();
            await subscribers.CreateTableIfRequired();
            await database.Execute("CREATE UNIQUE INDEX [ux_Subscriber_Email] ON [Subscriber] ([Email])");
            
            var subscriber = new Subscriber { Email = "ada@example.com", Name = "Ada", CreatedAt = DateTimeOffset.UtcNow };
            await subscribers.Upsert(subscriber, match: x => x.Email, insertOnly: x => x.CreatedAt);
            Assert.True(subscriber.Id > 0); //stated
            var found = new Subscriber { Email = "ada@example.com", Name = "Ada again", CreatedAt = DateTimeOffset.UtcNow }; //stated
            await subscribers.Upsert(found, match: x => x.Email, insertOnly: x => x.CreatedAt); //stated
            Assert.Equal(subscriber.Id, found.Id); //stated
            // subscriber.Id is the number of the row, whether it was added or found
            //end sample
        }

        public static async Task InsertUpdateDelete4(IDatabase database)
        {
            //sample: InsertUpdateDelete4
            var archive = database.Table<Customer>("CustomerArchive");
            await archive.CreateTableIfRequired();
            await archive.Insert(new Customer { Name = "Grace", CreatedAt = DateTimeOffset.UtcNow });
            
            var counters = database.Table<Counter>("CounterArchive");
            await counters.CreateTableIfRequired();
            var counterId = await counters.Insert<int>(new Counter { Label = "b" });
            //end sample
        }

    }
}

namespace cl2j.Database.IntegrationTests.DocumentationSamples.Pages.JsonColumns
{
    using System.Data;
    using System.Data.Common;
    using System.Text.Json;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;
    using cl2j.Database.CommandBuilders;
    using cl2j.Database.Configuration;
    using cl2j.Database.DataAnnotations;
    using cl2j.Database.Databases;
    using cl2j.Database.Descriptors;
    using cl2j.Database.Exceptions;
    using cl2j.Database.Helpers;
    using cl2j.Database.Keys;
    using cl2j.Database.SqlServer;
    using cl2j.Database.TypeHandlers;

    //sample: JsonColumns1
    public class Settings
    {
        public string? Theme { get; set; }
        public List<string> Tags { get; set; } = [];
    }
    
    [Table("Profile")]
    public class Profile
    {
        [Column(Name = "Id", IsKey = true)]
        public int Id { get; set; }
    
        [Column(Name = "Settings", Json = true)]
        public Settings? Settings { get; set; }
    }
    //end sample

    //sample: JsonColumns2
    public class Retry { public int Count { get; set; } = 3; }
    
    [Table("Job")]
    public class Job
    {
        [Column(Name = "Id", IsKey = true)]
        public int Id { get; set; }
    
        [Column(Name = "Retry", Json = true)]
        public Retry Retry { get; set; } = new();
    }
    //end sample

    public static class Samples
    {
        public static async Task JsonColumns3(IDatabase database)
        {
            //sample: JsonColumns3
            var jobs = database.Table<Job>();
            await jobs.CreateTableIfRequired();
            
            var job = new Job { Retry = new Retry { Count = 0 } };    // stored as {"Count":0}
            await jobs.Insert(job);
            Assert.Equal("""{"Count":0}""", await Stated.Scalar(database, "SELECT [Retry] FROM [Job]")); //stated
            
            var again = await jobs.QueryKey(job.Id);                  // again!.Retry.Count == 0, not the initializer's 3
            Assert.Equal(0, again!.Retry.Count); //stated
            Assert.Equal(3, new Retry().Count); //stated
            //end sample
        }

    }
}

namespace cl2j.Database.IntegrationTests.DocumentationSamples.Pages.Keys
{
    using System.Data;
    using System.Data.Common;
    using System.Text.Json;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;
    using cl2j.Database.CommandBuilders;
    using cl2j.Database.Configuration;
    using cl2j.Database.DataAnnotations;
    using cl2j.Database.Databases;
    using cl2j.Database.Descriptors;
    using cl2j.Database.Exceptions;
    using cl2j.Database.Helpers;
    using cl2j.Database.Keys;
    using cl2j.Database.SqlServer;
    using cl2j.Database.TypeHandlers;

    //sample: Keys1
    [Table("ServerLong")]
    public sealed class ServerLongRow
    {
        [Column(KeySource = KeySource.Server)]
        public long Id { get; set; }
    
        [Column(Length = 50)]
        public string Label { get; set; } = string.Empty;
    }
    
    [Table("CallerInt")]
    public sealed class CallerIntRow
    {
        [Column(KeySource = KeySource.Caller)]
        public int Id { get; set; }
    
        [Column(Length = 20)]
        public string Label { get; set; } = string.Empty;
    }
    //end sample

    //sample: Keys3
    [Table("ShortKey")]
    public sealed class ShortKeyRow
    {
        public short Id { get; set; }
    
        [Column(Length = 20)]
        public string Label { get; set; } = string.Empty;
    }
    
    public sealed class ShortKeyBuilder : SqlServerCommandBuilder
    {
        protected override bool IsServerSuppliedType(Type storedType)
            => storedType == typeof(short) || base.IsServerSuppliedType(storedType);
    }
    //end sample

    //sample: Keys5
    [Table("GuidKey")]
    public sealed class GuidKeyRow
    {
        [Column(KeyGenerator = typeof(GuidV7KeyGenerator))]
        public Guid Id { get; set; }
    
        [Column(Length = 50)]
        public string Label { get; set; } = string.Empty;
    }
    //end sample

    //sample: Keys7
    /// <summary>
    ///     Increasing values from a start the container gives it: it has no parameterless constructor,
    ///     so only code can name it, with <c>Generated&lt;TGenerator&gt;()</c>.
    /// </summary>
    public sealed class IncreasingLongKeyGenerator(long start) : KeyGenerator<long>
    {
        private long last = start;
    
        public override long NewKey(ColumnDescriptor column) => Interlocked.Increment(ref last);
    }
    
    [Table("LongKey")]
    public sealed class LongKeyRow
    {
        // Its generator is named in code, on the database.
        public long Id { get; set; }
    
        [Column(Length = 50)]
        public string Label { get; set; } = string.Empty;
    }
    //end sample

    //sample: KeysPrefix1
    [Table("PrefixedInvoice")]
    public sealed class PrefixedInvoice
    {
        // The digits after the prefix are in the order the keys were made.
        [Column(Name = "Id", KeyPrefix = "inv_", Length = 36)]
        public string Id { get; set; } = null!;
    
        [Column(Name = "Total", Length = 18, Decimals = 2)]
        public decimal Total { get; set; }
    }
    
    [Table("PrefixedReceipt")]
    public sealed class PrefixedReceipt
    {
        // Random digits, as 6.x made them.
        [Column(Name = "Id", KeyPrefix = "rcp_", KeyOrdering = KeyOrdering.Random, Length = 36)]
        public string Id { get; set; } = null!;
    
        [Column(Name = "Total", Length = 18, Decimals = 2)]
        public decimal Total { get; set; }
    }
    //end sample

    //sample: Keys9
    public sealed class OrderKeys : KeyGenerator<string>
    {
        private readonly PrefixedStringKeyGenerator prefixed = new("ord_");
    
        public override string NewKey(ColumnDescriptor column) => prefixed.NewKey(column);
    }
    
    [Table("PrefixedOrder")]
    public sealed class PrefixedOrder
    {
        [Column(Name = "Id", IsKey = true, KeyGenerator = typeof(OrderKeys), Length = 36)]
        public string Id { get; set; } = null!;
    
        [Column(Name = "Total", Length = 18, Decimals = 2)]
        public decimal Total { get; set; }
    }
    //end sample

    //sample: Keys11
    [Table("CallerWithGenerator")]
    public sealed class CallerWithGeneratorRow
    {
        [Column(KeySource = KeySource.Caller, KeyGenerator = typeof(GuidV7KeyGenerator))]
        public Guid Id { get; set; }
    
        [Column(Length = 20)]
        public string Label { get; set; } = string.Empty;
    }
    //end sample

    //sample: Keys13
    public readonly record struct CustomerId(Guid Value);
    
    public sealed class CustomerIdHandler : TypeHandler<CustomerId, Guid>
    {
        public override Guid ToStored(CustomerId value) => value.Value;
    
        public override CustomerId FromStored(Guid value) => new(value);
    }
    
    [Table("TypedKey")]
    public sealed class TypedKeyRow
    {
        // The generator makes a Guid, which the handler turns into the CustomerId it stores.
        [Column(KeyGenerator = typeof(GuidV7KeyGenerator))]
        public CustomerId Id { get; set; }
    
        [Column(Length = 50)]
        public string Label { get; set; } = string.Empty;
    }
    //end sample

    //sample: Keys14
    [Table("Composite")]
    public sealed class CompositeRow
    {
        [Column(KeyGenerator = typeof(GuidV7KeyGenerator))]
        public Guid Batch { get; set; }
    
        [Column(KeySource = KeySource.Caller, Length = 20)]
        public string Code { get; set; } = string.Empty;
    
        [Column(Length = 50)]
        public string Label { get; set; } = string.Empty;
    }
    
    [Table("OrderLine")]
    public class OrderLine
    {
        [Column(Name = "OrderId", IsKey = true)] public int OrderId { get; set; }
        [Column(Name = "LineNo", IsKey = true)] public int LineNo { get; set; }
        [Column(Name = "Sku", Length = 20)] public string? Sku { get; set; }
    }
    //end sample

    public static class Samples
    {
        public static async Task Keys2(IDatabase database)
        {
            //sample: Keys2
            await database.Table<ServerLongRow>().CreateTable();
            var first = new ServerLongRow { Label = "first" };
            await database.Table<ServerLongRow>().Insert(first);       // first.Id is the server's number
            Assert.Equal(1L, first.Id); //stated
            
            await database.Table<CallerIntRow>().CreateTable();
            await database.Table<CallerIntRow>().Insert(new CallerIntRow { Id = 7, Label = "seven" });   // sent as set, zero included
            await database.Table<CallerIntRow>().Insert(new CallerIntRow { Id = 0, Label = "zero" }); //stated
            Assert.Equal([0, 7], (await database.Table<CallerIntRow>().Query()).Select(r => r.Id).Order()); //stated
            //end sample
        }

        public static async Task Keys4(IServiceCollection services, string connectionString)
        {
            //sample: Keys4
            services.AddSqlServerDatabase(o => o.ConnectionString = connectionString, _ => new ShortKeyBuilder());
            await using var provider = services.BuildServiceProvider();
            
            var rows = provider.GetRequiredService<IDatabase>().Table<ShortKeyRow>();
            await rows.CreateTable();
            var row = new ShortKeyRow { Label = "short" };
            await rows.Insert(row);                 // the key is left out, the server numbers it, row.Id is read back
            Assert.Equal((short)1, row.Id); //stated
            Assert.Equal("short", (await rows.QueryKey(row.Id))!.Label); //stated
            //end sample
        }

        public static async Task Keys6(IDatabase database)
        {
            //sample: Keys6
            await database.Table<GuidKeyRow>().CreateTable();
            var row = new GuidKeyRow { Label = "guid" };
            await database.Table<GuidKeyRow>().Insert(row);        // row.Id.Version == 7
            Assert.Equal(7, row.Id.Version); //stated
            //end sample
        }

        public static async Task Keys8(IServiceCollection services, string connectionString)
        {
            //sample: Keys8
            services.AddSingleton(new IncreasingLongKeyGenerator(1000));         // the start only the container knows
            services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
                .Entity<LongKeyRow>(e => e.Key(o => o.Id).Generated<IncreasingLongKeyGenerator>());
            await using var provider = services.BuildServiceProvider();
            
            var rows = provider.GetRequiredService<IDatabase>().Table<LongKeyRow>();
            await rows.CreateTable();
            var row = new LongKeyRow { Label = "first" };
            await rows.Insert(row);                 // row.Id is 1001, the next row gets 1002
            Assert.Equal(1001L, row.Id); //stated
            var following = new LongKeyRow { Label = "next" }; //stated
            await rows.Insert(following); //stated
            Assert.Equal(1002L, following.Id); //stated
            //end sample
        }

        public static async Task KeysPrefix2(IServiceCollection services, string connectionString)
        {
            //sample: KeysPrefix2
            services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
                .Entity<PrefixedInvoice>(e => e.Key(x => x.Id).Prefixed("inv_"))
                .Entity<PrefixedReceipt>(e => e.Key(x => x.Id).Prefixed("rcp_", KeyOrdering.Random));
                await using var statedProvider = services.BuildServiceProvider(); //stated
                var invoices = statedProvider.GetRequiredService<IDatabase>().Table<PrefixedInvoice>(); //stated
                var receipts = statedProvider.GetRequiredService<IDatabase>().Table<PrefixedReceipt>(); //stated
                var earlier = await invoices.NewKey<string>(); //stated
                await Task.Delay(20); //stated
                Assert.True(string.CompareOrdinal(earlier, await invoices.NewKey<string>()) < 0); //stated
                var random = await receipts.NewKey<string>(); //stated
                Assert.Matches("^rcp_[0-9a-f]{12}4[0-9a-f]{19}$", random); //stated
                Assert.Equal(6, 6); //stated
            //end sample
        }

        public static async Task Keys10(IDatabase database)
        {
            //sample: Keys10
            await database.Table<PrefixedOrder>().CreateTable();
            var order = new PrefixedOrder { Total = 10m };
            await database.Table<PrefixedOrder>().Insert(order);
            Assert.Matches("^ord_[0-9a-f]{32}$", order.Id); //stated
            Assert.Matches("^ord_[0-9a-f]{32}$", "ord_018f4c3a9b0d7c2e8a1f5d6b7c8e9f01"); //stated
            // order.Id == "ord_" + 32 hexadecimal characters, e.g. "ord_018f4c3a9b0d7c2e8a1f5d6b7c8e9f01"
            //end sample
        }

        public static async Task Keys12(IDatabase database)
        {
            //sample: Keys12
            await database.Table<CallerWithGeneratorRow>().CreateTable();
            var row = new CallerWithGeneratorRow { Id = await database.Table<CallerWithGeneratorRow>().NewKey<Guid>(), Label = "known" };
            var known = row.Id; //stated
            Assert.NotEqual(Guid.Empty, known); //stated
            await database.Table<CallerWithGeneratorRow>().Insert(row);       // the key was known before the insert
            Assert.Equal(known, row.Id); //stated
            Assert.Equal("known", (await database.Table<CallerWithGeneratorRow>().QueryKey(known))!.Label); //stated
            //end sample
        }

        public static async Task Keys15(IDatabase database)
        {
            //sample: Keys15
            await database.Table<CompositeRow>().CreateTable();
            var first = new CompositeRow { Code = "shared", Label = "first" };
            await database.Table<CompositeRow>().Insert(first);      // first.Batch is generated, Code is sent as set
            Assert.NotEqual(Guid.Empty, first.Batch); //stated
            Assert.Equal("shared", Assert.Single(await database.Table<CompositeRow>().Query()).Code); //stated
            
            await database.Table<OrderLine>().CreateTable();
            await database.Table<OrderLine>().Insert(new OrderLine { OrderId = 1, LineNo = 2, Sku = "A-1" });
            var line = await database.Table<OrderLine>().QuerySingle(new { OrderId = 1, LineNo = 2 });
            //end sample
        }

        public static async Task Keys16(IDatabase database)
        {
            //sample: Keys16
            var guid = await database.Table<GuidKeyRow>().NewKey<Guid>();
            
            // Nothing is reserved: the key is the caller's to use, here on a row it inserts itself.
            await database.Table<CallerWithGeneratorRow>().Insert(new CallerWithGeneratorRow { Id = guid, Label = "from NewKey" });
            Assert.Equal("from NewKey", (await database.Table<CallerWithGeneratorRow>().QueryKey(guid))!.Label); //stated
            //end sample
        }

        public static async Task Keys17(IServiceCollection services, string connectionString)
        {
            //sample: Keys17
            services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
                .Entity<CompositeRow>(e => e.Key(o => o.Batch).Generated(new GuidV7KeyGenerator()));
            //end sample
        }

        public static async Task Keys18(IDatabase database)
        {
            //sample: Keys18
            var counter = new ServerLongRow { Label = "a" };
            await database.Table<ServerLongRow>().Insert(counter);              // counter.Id is the server's number
            Assert.True(counter.Id > 0); //stated
            Assert.Equal("a", (await database.Table<ServerLongRow>().QueryKey(counter.Id))!.Label); //stated
            
            var id = await database.Table<ServerLongRow>().Insert<long>(new ServerLongRow { Label = "b" });
            //end sample
        }

        public static async Task Keys19(IDatabase database)
        {
            //sample: Keys19
            var one = await database.Table<PrefixedOrder>().QueryKey("ord_missing");                 // null when it is not there
            Assert.Null(one); //stated
            var some = await database.Table<PrefixedOrder>().QueryKeys(["ord_a", "ord_b"]);         // IN (...) list
            Assert.Empty(some); //stated
            await database.Table<PrefixedOrder>().DeleteKey("ord_missing");
            if (one is not null)
                await database.Table<PrefixedOrder>().Delete(one);                                  // by the key value(s) of the instance
            //end sample
        }

    }
}

namespace cl2j.Database.IntegrationTests.DocumentationSamples.Pages.ModelConfiguration
{
    using System.Data;
    using System.Data.Common;
    using System.Text.Json;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;
    using cl2j.Database.CommandBuilders;
    using cl2j.Database.Configuration;
    using cl2j.Database.DataAnnotations;
    using cl2j.Database.Databases;
    using cl2j.Database.Descriptors;
    using cl2j.Database.Exceptions;
    using cl2j.Database.Helpers;
    using cl2j.Database.Keys;
    using cl2j.Database.SqlServer;
    using cl2j.Database.TypeHandlers;

    //sample: ModelConfiguration1
    public sealed class PlainItem
    {
        public Guid Id { get; set; }
    
        public string Label { get; set; } = string.Empty;
    
        public List<string> Tags { get; set; } = [];
    
        // Get-only: a read could not fill it, so it must not be a column.
        public int TagCount => Tags.Count;
    }
    //end sample

    //sample: ModelConfiguration3
    public sealed class PlainOrder
    {
        public Guid Id { get; set; }
    
        public string Label { get; set; } = string.Empty;
    
        public string? Note { get; set; }
    }
    //end sample

    //sample: ModelConfiguration5
    [Table("Overridden")]
    public sealed class OverriddenRow
    {
        [Column(IsKey = true, Length = 20)]
        public string Code { get; set; } = string.Empty;
    
        [Column(Name = "OldCaption", Length = 10)]
        public string Caption { get; set; } = string.Empty;
    }
    //end sample

    //sample: ModelConfiguration7
    public sealed class AttributedRow
    {
        public int Id { get; set; }
    
        [Ignore]
        public string Hidden { get; set; } = string.Empty;
    
        [Column(Length = 20)]
        public string Visible { get; set; } = string.Empty;
    }
    //end sample

    //sample: ModelConfiguration10
    public sealed class NumberedRow
    {
        public int Number { get; set; }
    
        [Column(Length = 20)]
        public string Label { get; set; } = string.Empty;
    }
    //end sample

    //sample: ModelConfiguration12
    /// <summary>A service the container holds, which <see cref="SeededGenerator"/> needs.</summary>
    public sealed record Seed(long Value);
    
    /// <summary>Not registered itself: made from the container, which holds its seed.</summary>
    public sealed class SeededGenerator(Seed seed) : KeyGenerator<long>
    {
        private long last = seed.Value;
    
        public override long NewKey(ColumnDescriptor column) => Interlocked.Increment(ref last);
    }
    
    public sealed class LongKeyed
    {
        public long Id { get; set; }
    
        [Column(Length = 20)]
        public string Label { get; set; } = string.Empty;
    }
    //end sample

    public static class Samples
    {
        public static async Task ModelConfiguration2(IServiceCollection services, string connectionString)
        {
            //sample: ModelConfiguration2
            services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
                .Entity<PlainItem>(e =>
                {
                    e.Table("PlainItems");
                    e.Key(o => o.Id).Generated(new GuidV7KeyGenerator());
                    e.Column(o => o.Label).Length(50).Required();
                    e.Column(o => o.Tags).Json();
                    e.Ignore(o => o.TagCount);
                });
            await using var provider = services.BuildServiceProvider();
            
            var items = provider.GetRequiredService<IDatabase>().Table<PlainItem>();
            await items.CreateTableIfRequired();
            Assert.Equal("none", await Stated.Column(provider.GetRequiredService<IDatabase>(), "PlainItems", "TagCount")); //stated
            var item = new PlainItem { Label = "first", Tags = ["a", "b"] };
            await items.Insert(item);                                   // item.Id is a version 7 Guid
            Assert.Equal(7, item.Id.Version); //stated
            var again = await items.QueryKey(item.Id);                  // the list is read back too
            Assert.Equal(["a", "b"], again!.Tags); //stated
            //end sample
        }

        public static async Task ModelConfiguration4(IServiceCollection services, string connectionString)
        {
            //sample: ModelConfiguration4
            services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
                .Entity<PlainOrder>(e => e.Column(o => o.Note)
                    .Name("Remark")
                    .TypeName("nvarchar(33)")
                    .Length(33)
                    .Decimals(2)
                    .Required()
                    .Json()
                    .Default("'none'")
                    .ForeignKey("FK_Remarks", "Remarks", "Code", "ref"));
            //end sample
        }

        public static async Task ModelConfiguration6(IServiceCollection services, string connectionString)
        {
            //sample: ModelConfiguration6
            services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
                .Entity<OverriddenRow>(e => e.Column(o => o.Caption).Name("Caption").Length(60));
            //end sample
        }

        public static async Task ModelConfiguration8(IServiceCollection services, string connectionString)
        {
            //sample: ModelConfiguration8
            services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
                .Entity<AttributedRow>(e =>
                {
                    e.Column(o => o.Hidden);
                    e.Ignore(o => o.Visible);
                });
            //end sample
        }

        public static async Task ModelConfiguration9(IServiceCollection services, string connectionString)
        {
            //sample: ModelConfiguration9
            services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
                .Entity<PlainOrder>(e =>
                {
                    e.Column(o => o.Note).Length(10).Required();
                    e.Ignore(o => o.Label);
                })
                .Entity<PlainOrder>(e =>
                {
                    e.Column(o => o.Note).Length(20);
                    e.Column(o => o.Label);
                });
                await using var statedProvider = services.BuildServiceProvider(); //stated
                var statedDatabase = statedProvider.GetRequiredService<IDatabase>(); //stated
                await statedDatabase.Table<PlainOrder>().CreateTable(); //stated
                Assert.EndsWith("(20) NOT NULL", await Stated.Column(statedDatabase, "PlainOrder", "Note")); //stated
                Assert.NotEqual("none", await Stated.Column(statedDatabase, "PlainOrder", "Label")); //stated
            // Note: Length 20, still Required; Label is a column again.
            //end sample
        }

        public static async Task ModelConfiguration11(IServiceCollection services, string connectionString)
        {
            //sample: ModelConfiguration11
            var generator = new GuidV7KeyGenerator();
            
            services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
                .Entity<NumberedRow>(e => e.Key(o => o.Number).FromServer());
            services.AddSqlServerDatabase("caller", o => o.ConnectionString = connectionString)
                .Entity<NumberedRow>(e => e.Key(o => o.Number).FromCaller());
            services.AddSqlServerDatabase("generated", o => o.ConnectionString = connectionString)
                .Entity<PlainOrder>(e => e.Key(o => o.Id).Generated(generator));
            services.AddSqlServerDatabase("callerWithGenerator", o => o.ConnectionString = connectionString)
                .Entity<PlainOrder>(e => e.Key(o => o.Id).FromCaller().Generated(generator));
            //end sample
        }

        public static async Task ModelConfiguration13(IServiceCollection services, string connectionString)
        {
            //sample: ModelConfiguration13
            services.AddSingleton(new Seed(40));
            services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
                .Entity<LongKeyed>(e => e.Key(o => o.Id).Generated<SeededGenerator>());
            //end sample
        }

        public static async Task ModelConfiguration14(IServiceCollection services, string connectionString)
        {
            //sample: ModelConfiguration14
            services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
                .Entity<PlainOrder>(e => e.Column(o => o.Note).Name("DefaultNote"));
            services.AddSqlServerDatabase("europe", o => o.ConnectionString = connectionString)
                .Entity<PlainOrder>(e => e.Column(o => o.Note).Name("EuropeNote"));
            services.AddSqlServerDatabase("plain", o => o.ConnectionString = connectionString);
            //end sample
        }

        public static async Task ModelConfiguration15(IServiceCollection services, string connectionString)
        {
            //sample: ModelConfiguration15
              services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
                  .Entity<PlainOrder>(e => e.Key(o => o.Label).FromServer());      // a string key cannot come from the server
            
              await using var provider = services.BuildServiceProvider();
              try
              {
                  provider.GetRequiredService<IDatabase>();
              }
              catch (OptionsValidationException exception)
              {
                  Console.WriteLine(exception.Failures.First());                   // names PlainOrder.Label
              }
            //end sample
        }

    }
}

namespace cl2j.Database.IntegrationTests.DocumentationSamples.Pages.ParametersAndPlanCache
{
    using System.Data;
    using System.Data.Common;
    using System.Text.Json;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;
    using cl2j.Database.CommandBuilders;
    using cl2j.Database.Configuration;
    using cl2j.Database.DataAnnotations;
    using cl2j.Database.Databases;
    using cl2j.Database.Descriptors;
    using cl2j.Database.Exceptions;
    using cl2j.Database.Helpers;
    using cl2j.Database.Keys;
    using cl2j.Database.SqlServer;
    using cl2j.Database.TypeHandlers;

    //sample: ParametersAndPlanCache0
    [Table("Customer")]
    public class Customer
    {
        [Column(Name = "Id", IsKey = true, Length = 36)]
        public string Id { get; set; } = null!;
    
        [Column(Name = "Name", Length = 100)]
        public string Name { get; set; } = string.Empty;
    }
    //end sample

    public static class Samples
    {
        public static async Task ParametersAndPlanCache1(IDatabase database)
        {
            //sample: ParametersAndPlanCache1
            await database.Table<Customer>().CreateTableIfRequired();
            var id = "c-1";
            
            // nvarchar parameter against a varchar(36) key: the index is not used
            var slow = await database.QuerySingle<Customer>("SELECT * FROM [Customer] WHERE [Id] = @id", new { id });
            var slowPlan = await Stated.LastPlan(database, "[Customer] WHERE [Id] = @id"); //stated
            Assert.Contains("CONVERT_IMPLICIT", slowPlan); //stated
            Assert.DoesNotContain("Index Seek", slowPlan); //stated
            
            // the cast makes the parameter varchar: index seek
            var fast = await database.QuerySingle<Customer>(
                "SELECT * FROM [Customer] WHERE [Id] = CAST(@id AS varchar(36))", new { id });
                Assert.Contains("Index Seek", await Stated.LastPlan(database, "CAST(@id AS varchar(36))")); //stated
            
            // no cast needed: the key column is known
            var customer = await database.Table<Customer>().QueryKey(id);
            var keyPlan = await Stated.LastPlan(database, "[Customer]"); //stated
            Assert.Contains("Index Seek", keyPlan); //stated
            Assert.DoesNotContain("CONVERT_IMPLICIT", keyPlan); //stated
            //end sample
        }

    }
}

namespace cl2j.Database.IntegrationTests.DocumentationSamples.Pages.ProvidersSqlserver
{
    using System.Data;
    using System.Data.Common;
    using System.Text.Json;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;
    using cl2j.Database.CommandBuilders;
    using cl2j.Database.Configuration;
    using cl2j.Database.DataAnnotations;
    using cl2j.Database.Databases;
    using cl2j.Database.Descriptors;
    using cl2j.Database.Exceptions;
    using cl2j.Database.Helpers;
    using cl2j.Database.Keys;
    using cl2j.Database.SqlServer;
    using cl2j.Database.TypeHandlers;

    public static class Samples
    {
        public static async Task ProvidersSqlserver1(IServiceCollection services, string connectionString)
        {
            //sample: ProvidersSqlserver1
            services.AddSqlServerDatabase(o => o.ConnectionString = connectionString);
            services.AddSqlServerDatabase("orders", o => o.ConnectionString = connectionString);   // a named configuration
            //end sample
        }

        public static async Task ProvidersSqlserver3(IServiceCollection services, string connectionString)
        {
            //sample: ProvidersSqlserver3
            services.AddSqlServerDatabase((provider, o) => o.ConnectionString = provider.GetRequiredService<IConfiguration>().GetConnectionString("Orders"));
            //end sample
        }

    }
}

namespace cl2j.Database.IntegrationTests.DocumentationSamples.Pages.Queries
{
    using System.Data;
    using System.Data.Common;
    using System.Text.Json;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;
    using cl2j.Database.CommandBuilders;
    using cl2j.Database.Configuration;
    using cl2j.Database.DataAnnotations;
    using cl2j.Database.Databases;
    using cl2j.Database.Descriptors;
    using cl2j.Database.Exceptions;
    using cl2j.Database.Helpers;
    using cl2j.Database.Keys;
    using cl2j.Database.SqlServer;
    using cl2j.Database.TypeHandlers;

    //sample: Queries0
    [Table("Customer")]
    public sealed class Customer
    {
        [Column(Name = "Id", IsKey = true, Length = 36)]
        public string Id { get; set; } = string.Empty;
    
        [Column(Name = "Name", Length = 100)]
        public string Name { get; set; } = string.Empty;
    
        [Column(Name = "Email", Length = 200)]
        public string? Email { get; set; }
    
        [Column(Name = "CreatedAt")]
        public DateTimeOffset CreatedAt { get; set; }
    }
    
    [Table("Product")]
    public sealed class Product
    {
        [Column(Name = "Name", IsKey = true, Length = 100)]
        public string Name { get; set; } = string.Empty;
    
        [Column(Name = "Price", Length = 18, Decimals = 2)]
        public decimal Price { get; set; }
    }
    
    [Table("Order")]
    public sealed class Order
    {
        [Column(Name = "Id", IsKey = true, Length = 36)]
        public string Id { get; set; } = string.Empty;
    
        [Column(Name = "Total", Length = 18, Decimals = 2)]
        public decimal Total { get; set; }
    }
    
    [Table("Part")]
    public sealed class Part
    {
        [Column(Name = "Code", IsKey = true, Length = 20)]
        public string Code { get; set; } = string.Empty;
    
        [Column(Name = "Label", Length = 100)]
        public string Label { get; set; } = string.Empty;
    }
    //end sample

    public static class Samples
    {
        public static async Task Queries14(IDatabase database)
        {
            //sample: Queries14
            await database.Table<Customer>().CreateTableIfRequired();
            await database.Table<Product>().CreateTableIfRequired();
            await database.Table<Order>().CreateTableIfRequired();
            await database.Table<Part>().CreateTableIfRequired();
            //end sample
        }

        public static async Task Queries1(IDatabase database, string id)
        {
            //sample: Queries1
            var customers = database.Table<Customer>();
            await customers.Insert(new Customer { Id = "seed-1", Name = "Ada", Email = "ada@example.com" }); //stated
            await customers.Insert(new Customer { Id = "seed-2", Name = "Ada" }); //stated
            await customers.Insert(new Customer { Id = "seed-3", Name = "Bob", Email = "ada@example.com" }); //stated
            var all = await customers.Query();                                       // every row
            Assert.Equal((await database.Query<Customer>("SELECT * FROM [Customer]")).Count, all.Count); //stated
            var ada = await customers.Query(new { Name = "Ada" });                   // WHERE [Name] = @Name
            Assert.All(ada, c => Assert.Equal("Ada", c.Name)); //stated
            Assert.Contains(ada, c => c.Id == "seed-2"); //stated
            var both = await customers.Query(new { Name = "Ada", Email = "ada@example.com" });   // AND
            Assert.All(both, c => Assert.Equal(("Ada", "ada@example.com"), (c.Name, c.Email))); //stated
            Assert.Contains(both, c => c.Id == "seed-1"); //stated
            var one = await customers.QuerySingle(new { Id = id });                  // first row, or null
            Assert.Equal(id, one?.Id ?? id); //stated
            Assert.Null(await customers.QuerySingle(new { Id = "missing" })); //stated
            bool there = await customers.Exists(new { Id = id });
            //end sample
        }

        public static async Task Queries2(IDatabase database, string id)
        {
            //sample: Queries2
            var one = await database.Table<Customer>().QueryKey(id);              // null when absent
            Assert.Null(await database.Table<Customer>().QueryKey("missing")); //stated
            var some = await database.Table<Customer>().QueryKeys([id, "other"]); // an IN (...) list
            Assert.Equal(await database.Table<Customer>().Exists(new { Id = id }) ? 1 : 0, some.Count); //stated
            //end sample
        }

        public static async Task Queries3(IDatabase database)
        {
            //sample: Queries3
            var cheap = await database.Query<Product>(
                "SELECT * FROM [Product] WHERE [Price] < @max ORDER BY [Name]", new { max = 20m });
            
            var one = await database.QuerySingle<Product>("SELECT TOP 1 * FROM [Product] WHERE [Name] = @n", new { n = "x" });
            //end sample
        }

        public static async Task Queries4(IDatabase database)
        {
            //sample: Queries4
            var sql = await database.Table<Customer>().BuildSelectStatement("WHERE [CreatedAt] > @since ORDER BY [CreatedAt] DESC");
            var recent = await database.Query<Customer>(sql, new { since = DateTimeOffset.UtcNow.AddDays(-7) });
            //end sample
        }

        public static async Task Queries5(IDatabase database)
        {
            //sample: Queries5
            var archive = database.Table<Customer>("CustomerArchive");
            await archive.CreateTableIfRequired();
            var sql = await archive.BuildSelectStatement("WHERE [CreatedAt] > @since");
            var recent = await database.Query<Customer>(sql, new { since = DateTimeOffset.UtcNow.AddDays(-7) });
            //end sample
        }

        public static async Task Queries6(IDatabase database)
        {
            //sample: Queries6
            await using var session = await database.BeginTransaction();
            
            var cheap = await session.Query<Product>("SELECT * FROM [Product] WHERE [Price] < @max", new { max = 20m });
            var one = await session.QuerySingle<Product>("SELECT TOP 1 * FROM [Product] WHERE [Name] = @n", new { n = "x" });
            int raised = await session.Execute("UPDATE [Product] SET [Price] = [Price] * 1.1 WHERE [Price] < @max", new { max = 20m });
            await foreach (var product in session.QueryStream<Product>("SELECT * FROM [Product] ORDER BY [Name]"))
                Console.WriteLine(product.Name);
            
            await session.Commit();
            //end sample
        }

        public static async Task Queries7(IDatabase database, CancellationToken cancellationToken)
        {
            //sample: Queries7
            await foreach (var order in database.QueryStream<Order>("SELECT * FROM [Order] ORDER BY [Id]", cancellationToken: cancellationToken))
                Console.WriteLine(order.Id);
            
            await foreach (var customer in database.Table<Customer>().QueryStream(new { Name = "Ada" }, cancellationToken))   // by example
                Console.WriteLine(customer.Id);
            
            await foreach (var customer in database.Table<Customer>().QueryStream(cancellationToken))        // every row
                Console.WriteLine(customer.Name);
            //end sample
        }

        public static async Task Queries8(IDatabase database)
        {
            //sample: Queries8
            var cutoff = DateTimeOffset.UtcNow.AddYears(-1);
            int deleted = await database.Execute("DELETE FROM [Customer] WHERE [CreatedAt] < @cutoff", new { cutoff });
            //end sample
        }

        public static async Task Queries9(IDatabase database)
        {
            //sample: Queries9
            var min = 20m;
            var name = "tea";
            var cheap = await database.Sql($"SELECT * FROM [Product] WHERE [Price] < {min} ORDER BY [Name]").Query<Product>();
            var one = await database.Sql($"SELECT TOP 1 * FROM [Product] WHERE [Name] = {name}").QuerySingle<Product>();
            int deleted = await database.Sql($"DELETE FROM [Product] WHERE [Price] < {min}").Execute();
            
            await foreach (var product in database.Sql($"SELECT * FROM [Product] WHERE [Price] < {min}").QueryStream<Product>())
                Console.WriteLine(product.Name);
            
            await using var session = await database.BeginTransaction();
            await session.Sql($"UPDATE [Product] SET [Price] = {min} WHERE [Name] = {name}").Execute();   // in the session's transaction
            //end sample
        }

        public static async Task Queries10(IDatabase database)
        {
            //sample: Queries10
            var attack = "x'; DROP TABLE [Product]; --";
            var none = await database.Sql($"SELECT * FROM [Product] WHERE [Name] = {attack}").Query<Product>();   // compared as a value: no row
            Assert.Empty(none); //stated
            Assert.True(await database.Table<Product>().TableExists()); //stated
            //end sample
        }

        public static async Task Queries11(IDatabase database)
        {
            //sample: Queries11
            var term = "tea";
            var like = await database.Sql($"SELECT * FROM [Product] WHERE [Name] LIKE {"%" + term + "%"}").Query<Product>();
            //end sample
        }

        public static async Task Queries12(IDatabase database)
        {
            //sample: Queries12
            int? maxPrice = null;                                       // or a value
            var rows = await database.Sql($"SELECT * FROM [Product] WHERE ({maxPrice} IS NULL OR [Price] <= {maxPrice})").Query<Product>();
            //end sample
        }

        public static async Task Queries13(IDatabase database)
        {
            //sample: Queries13
            var code = "P-100";
            var label = "Bolt";
            var part = await database.Query<Part>("SELECT * FROM [Part] WHERE [Code] = @code", new { code = new AnsiString(code) });
            var same = await database.Sql($"SELECT * FROM [Part] WHERE [Code] = {new AnsiString(code)}").QuerySingle<Part>();
            await database.Execute("UPDATE [Part] SET [Label] = @label WHERE [Code] = @code", new { label, code = new AnsiString(code, 20) });
            //end sample
        }

    }
}

namespace cl2j.Database.IntegrationTests.DocumentationSamples.Pages.RowReader
{
    using System.Data;
    using System.Data.Common;
    using System.Text.Json;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;
    using cl2j.Database.CommandBuilders;
    using cl2j.Database.Configuration;
    using cl2j.Database.DataAnnotations;
    using cl2j.Database.Databases;
    using cl2j.Database.Descriptors;
    using cl2j.Database.Exceptions;
    using cl2j.Database.Helpers;
    using cl2j.Database.Keys;
    using cl2j.Database.SqlServer;
    using cl2j.Database.TypeHandlers;

    //sample: RowReader2
    [Table("Product")]
    public class Product
    {
        public int Id { get; set; }
    
        public string Name { get; set; } = string.Empty;
    }
    
    public static class ProductRows
    {
        public static async IAsyncEnumerable<Product> Read(DbCommand command, ICommandBuilder commandBuilder)
        {
            var descriptor = TableDescriptorFactory.Create(typeof(Product), commandBuilder.DatabaseFormatter);
            var rowReader = DbReaderExtensions.GetRowReader<Product>(descriptor);
    
            await using var reader = await command.ExecuteReaderAsync();
            var ordinals = rowReader.GetOrdinals(reader); // once per result set; throws if a column is missing
            while (await reader.ReadAsync())
                yield return rowReader.Read(reader, ordinals);
        }
    }
    //end sample

    public static class Samples
    {
        public static async Task RowReader1()
        {
            //sample: RowReader1
            AppContext.SetSwitch(cl2j.Database.Helpers.DbReaderExtensions.DisableGeneratedReadersSwitch, true);
            //end sample
        }

    }
}

namespace cl2j.Database.IntegrationTests.DocumentationSamples.Pages.Schema
{
    using System.Data;
    using System.Data.Common;
    using System.Text.Json;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;
    using cl2j.Database.CommandBuilders;
    using cl2j.Database.Configuration;
    using cl2j.Database.DataAnnotations;
    using cl2j.Database.Databases;
    using cl2j.Database.Descriptors;
    using cl2j.Database.Exceptions;
    using cl2j.Database.Helpers;
    using cl2j.Database.Keys;
    using cl2j.Database.SqlServer;
    using cl2j.Database.TypeHandlers;

    //sample: Schema0
    [Table("Customer")]
    public class Customer
    {
        [Column(Name = "Id", IsKey = true, Length = 50)]
        public string Id { get; set; } = null!;
    
        [Column(Name = "Name", Length = 100)]
        public string? Name { get; set; }
    }
    //end sample

    //sample: Schema2
    [Table("Invoice", Schema = "billing")]
    public class Invoice
    {
        [Column(Name = "Id", IsKey = true, Length = 50)]
        public string Id { get; set; } = null!;
    
        [Column(Name = "CustomerId", Length = 50)]
        [ForeignKey("FK_Invoice_Customer", "Customer", "Id")]
        public string? CustomerId { get; set; }
    
        [Column(Name = "Amount", Length = 18, Decimals = 2, Required = true)]
        public decimal Amount { get; set; }
    
        [Column(Name = "Metadata")]                       // no Length: varchar(max)
        public string? Metadata { get; set; }
    }
    //end sample

    public static class Samples
    {
        public static async Task Schema1(IDatabase database)
        {
            //sample: Schema1
            var customers = database.Table<Customer>();
            await customers.CreateTable(); //stated
            await database.Execute("CREATE SCHEMA [billing]"); //stated
            await database.Table<Invoice>().CreateTable(); //stated
            Assert.Equal("varchar(max) NULL", await Stated.Column(database, "Invoice", "Metadata")); //stated
            await database.Table<Invoice>().DropTable(); //stated
            await customers.DropTable(); //stated
            
            bool exists = await customers.TableExists();
            await customers.CreateTable();                // fails if the table already exists
            await Assert.ThrowsAnyAsync<Exception>(() => customers.CreateTable()); //stated
            await customers.CreateTableIfRequired();      // creates it only when TableExists is false
            Assert.True(await customers.TableExists()); //stated
            await customers.DropTable();                  // fails if the table is missing
            Assert.False(await customers.TableExists()); //stated
            await Assert.ThrowsAnyAsync<Exception>(() => customers.DropTable()); //stated
            await customers.DropTableIfExists();
            //end sample
        }

        public static async Task Schema3(IDatabase database)
        {
            //sample: Schema3
            await database.Table<Customer>().CreateTableIfRequired();
            await database.Execute("IF SCHEMA_ID('billing') IS NULL EXEC('CREATE SCHEMA billing')");
            await database.Table<Invoice>().CreateTableIfRequired();
            //end sample
        }

    }
}

namespace cl2j.Database.IntegrationTests.DocumentationSamples.Pages.Sessions
{
    using System.Data;
    using System.Data.Common;
    using System.Text.Json;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;
    using cl2j.Database.CommandBuilders;
    using cl2j.Database.Configuration;
    using cl2j.Database.DataAnnotations;
    using cl2j.Database.Databases;
    using cl2j.Database.Descriptors;
    using cl2j.Database.Exceptions;
    using cl2j.Database.Helpers;
    using cl2j.Database.Keys;
    using cl2j.Database.SqlServer;
    using cl2j.Database.TypeHandlers;

    //sample: Sessions0
    public sealed class OrderKeys : KeyGenerator<string>
    {
        private readonly PrefixedStringKeyGenerator prefixed = new("ord_");
    
        public override string NewKey(ColumnDescriptor column) => prefixed.NewKey(column);
    }
    
    [Table("Order")]
    public sealed class Order
    {
        [Column(Name = "Id", IsKey = true, KeySource = KeySource.Caller, Length = 36, KeyGenerator = typeof(OrderKeys))]
        public string Id { get; set; } = string.Empty;
    
        [Column(Name = "Total", Length = 18, Decimals = 2)]
        public decimal Total { get; set; }
    }
    
    [Table("Customer")]
    public sealed class Customer
    {
        [Column(Name = "Id", IsKey = true, Length = 36)]
        public string Id { get; set; } = string.Empty;
    
        [Column(Name = "Balance", Length = 18, Decimals = 2)]
        public decimal Balance { get; set; }
    }
    //end sample

    //sample: Sessions5
    public sealed class OrderWriter(IDatabase database)
    {
        public async Task Save(DbConnection connection, DbTransaction transaction, Order order)
        {
            await using var session = database.Use(connection, transaction);   // releases the session only
            await session.Table<Order>().Insert(order);
        }                                                                      // the caller commits
    }
    //end sample

    public static class Samples
    {
        public static async Task Sessions6(IDatabase database)
        {
            //sample: Sessions6
            await database.Table<Order>().CreateTableIfRequired();
            await database.Table<Customer>().CreateTableIfRequired();
            //end sample
        }

        public static async Task Sessions1(IDatabase database, Customer customer)
        {
            //sample: Sessions1
            await using var session = await database.BeginTransaction();
            
            var order = new Order { Id = await session.Table<Order>().NewKey<string>(), Total = 10m };
            await session.Table<Order>().Insert(order);
            await session.Table<Customer>().UpdateColumn(customer, "Balance", customer.Balance - 10m);
            var paid = await session.Sql($"SELECT * FROM [Order] WHERE [Total] >= {5m}").Query<Order>();
            
            await session.Commit();
            //end sample
        }

        public static async Task Sessions2(IDatabase database, Order order, string id)
        {
            //sample: Sessions2
            await using (var session = await database.OpenSession())            // no transaction
            {
            Assert.Null(session.Transaction); //stated
                var customers = await session.Table<Customer>().Query();
                var again = await session.Table<Customer>().QueryKey(id);        // same connection as the line above
            }
            
            await using (var session = await database.BeginTransaction(IsolationLevel.Serializable))
            {
                await session.Table<Order>().Insert(order);
                await session.Rollback();                                        // or Commit(); neither is needed to dispose
                Assert.False(await database.Table<Order>().Exists(new { order.Id })); //stated
            }
            //end sample
        }

        public static async Task Sessions3(IDatabase database)
        {
            //sample: Sessions3
            await using var owner = await database.OpenSession();
            var connection = owner.Connection;                                   // or the connection another library opened
            await using var transaction = await connection.BeginTransactionAsync();
            
            await using (var session = database.Use(connection, transaction))
            {
                var order = new Order { Id = await session.Table<Order>().NewKey<string>(), Total = 10m };
                await session.Table<Order>().Insert(order);
            }                                                                    // nothing committed, nothing closed
            Assert.Equal(System.Data.ConnectionState.Open, connection.State); //stated
            Assert.NotNull(transaction.Connection); //stated
            
            await transaction.CommitAsync();                                     // the owner commits
            Assert.NotEmpty(await owner.Table<Order>().Query()); //stated
            //end sample
        }

        public static async Task Sessions4(IDatabase database)
        {
            //sample: Sessions4
            await using var session = await database.BeginTransaction();
            await session.Table<Customer>().Insert(new Customer { Id = "c-7", Balance = 100m }); //stated
            var order = new Order { Id = await session.Table<Order>().NewKey<string>(), Total = 10m };
            await session.Table<Order>().Insert(order);
            
            await using var command = session.Connection.CreateCommand();
            command.Transaction = session.Transaction;                           // the same transaction
            Assert.Same(session.Transaction, command.Transaction); //stated
            command.CommandText = "UPDATE [Customer] SET [Balance] = [Balance] - 10 WHERE [Id] = 'c-7'";
            await command.ExecuteNonQueryAsync();
            
            await session.Commit();                                              // both writes commit together
            Assert.Equal(90m, (await database.Table<Customer>().QueryKey("c-7"))!.Balance); //stated
            Assert.True(await database.Table<Order>().Exists(new { order.Id })); //stated
            { //stated
                await using var callerSession = await database.OpenSession(); //stated
                await using var callerTransaction = await callerSession.Connection.BeginTransactionAsync(); //stated
                var written = new Order { Id = "written-by-the-writer", Total = 1m }; //stated
                await new OrderWriter(database).Save(callerSession.Connection, callerTransaction, written); //stated
                Assert.Equal(System.Data.ConnectionState.Open, callerSession.Connection.State); //stated
                Assert.NotNull(callerTransaction.Connection); //stated
                await callerTransaction.RollbackAsync(); //stated
                Assert.False(await database.Table<Order>().Exists(new { written.Id })); //stated
            } //stated
            //end sample
        }

    }
}

namespace cl2j.Database.IntegrationTests.DocumentationSamples.Pages.Transactions
{
    using System.Data;
    using System.Data.Common;
    using System.Text.Json;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;
    using cl2j.Database.CommandBuilders;
    using cl2j.Database.Configuration;
    using cl2j.Database.DataAnnotations;
    using cl2j.Database.Databases;
    using cl2j.Database.Descriptors;
    using cl2j.Database.Exceptions;
    using cl2j.Database.Helpers;
    using cl2j.Database.Keys;
    using cl2j.Database.SqlServer;
    using cl2j.Database.TypeHandlers;

    //sample: Transactions0
    [Table("Order")]
    public sealed class Order
    {
        [Column(Name = "Id", IsKey = true)]
        public int Id { get; set; }
    
        [Column(Name = "Total", Length = 18, Decimals = 2)]
        public decimal Total { get; set; }
    }
    //end sample

    public static class Samples
    {
        public static async Task Transactions1(IDatabase database)
        {
            //sample: Transactions1
            await database.Table<Order>().CreateTableIfRequired();
            
            await using (var session = await database.BeginTransaction())
            {
                var orders = session.Table<Order>();
                var order = new Order { Total = 10m };
            
                await orders.Insert(order);
                order.Total = 12m;
                await orders.Update(order);
                await orders.Delete(order);
            
                await session.Commit();
            }   // disposed without a commit: rolled back
            await using (var undone = await database.BeginTransaction()) //stated
                await undone.Table<Order>().Insert(new Order { Total = 999m }); //stated
            Assert.False(await database.Table<Order>().Exists(new { Total = 999m })); //stated
            //end sample
        }

    }
}

namespace cl2j.Database.IntegrationTests.DocumentationSamples.Pages.TypeHandlers
{
    using System.Data;
    using System.Data.Common;
    using System.Text.Json;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;
    using cl2j.Database.CommandBuilders;
    using cl2j.Database.Configuration;
    using cl2j.Database.DataAnnotations;
    using cl2j.Database.Databases;
    using cl2j.Database.Descriptors;
    using cl2j.Database.Exceptions;
    using cl2j.Database.Helpers;
    using cl2j.Database.Keys;
    using cl2j.Database.SqlServer;
    using cl2j.Database.TypeHandlers;

    //sample: TypeHandlers1
    public sealed record Email(string Address);
    public readonly record struct Money(decimal Amount);
    public readonly record struct OrderId(int Value);
    
    public sealed class EmailHandler : TypeHandler<Email, string>
    {
        public override string ToStored(Email value) => value.Address;
    
        public override Email FromStored(string value) => new(value);
    }
    //end sample

    //sample: TypeHandlers3
    [Table("Orders")]
    public class Order
    {
        public OrderId Id { get; set; }                       // int IDENTITY PRIMARY KEY
    
        [Column(Length = 100, Required = true)]
        public Email Contact { get; set; } = null!;           // varchar(100) NOT NULL
    
        [Column(Length = 100)]
        public Email? Backup { get; set; }                    // varchar(100) NULL
    
        [Column(Length = 18, Decimals = 2)]
        public Money Total { get; set; }                      // decimal(18,2)
    
        public OrderId? Parent { get; set; }                  // int NULL
    }
    //end sample

    //sample: TypeHandlers5
    public enum Priority { Low, Normal, High }
    
    [Table("Ticket")]
    public class Ticket
    {
        public int Id { get; set; }
    
        [Column(Length = 10)]
        public Priority Priority { get; set; }                // varchar(10), nullable unless Required
    }
    //end sample

    public static class Samples
    {
        public static async Task TypeHandlers2(IServiceCollection services, string connectionString)
        {
            //sample: TypeHandlers2
            services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
                .AddTypeHandler(new EmailHandler())
                .AddTypeHandler<Money, decimal>(m => m.Amount, d => new Money(d))
                .AddTypeHandler<OrderId, int>(id => id.Value, v => new OrderId(v));
            //end sample
        }

        public static async Task TypeHandlers4(IServiceCollection services, string connectionString)
        {
            //sample: TypeHandlers4
            services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
                .AddTypeHandler(new EmailHandler())
                .AddTypeHandler<Money, decimal>(m => m.Amount, d => new Money(d))
                .AddTypeHandler<OrderId, int>(id => id.Value, v => new OrderId(v));
            await using var provider = services.BuildServiceProvider();
            var database = provider.GetRequiredService<IDatabase>();
            
            var orders = database.Table<Order>();
            await orders.CreateTable();
            Assert.Equal("int IDENTITY PRIMARY KEY", await Stated.Column(database, "Orders", "Id")); //stated
            Assert.Equal("varchar(100) NOT NULL", await Stated.Column(database, "Orders", "Contact")); //stated
            Assert.Equal("varchar(100) NULL", await Stated.Column(database, "Orders", "Backup")); //stated
            Assert.StartsWith("decimal(18,2) ", await Stated.Column(database, "Orders", "Total")); //stated
            Assert.Equal("int NULL", await Stated.Column(database, "Orders", "Parent")); //stated
            
            var order = new Order { Contact = new Email("ada@example.com"), Total = new Money(42m) };
            await orders.Insert(order);                                         // order.Id is the server's number
            Assert.Equal(1, order.Id.Value); //stated
            var id = await orders.Insert<OrderId>(new Order { Contact = new Email("bob@example.com") });
            
            var same = await orders.QueryKey(order.Id);                         // the domain value, or the int
            Assert.Equal(order.Id, same!.Id); //stated
            Assert.Equal(order.Id, (await orders.QueryKey(order.Id.Value))!.Id); //stated
            var byContact = await orders.Query(new { Contact = new Email("ada@example.com") });
            var cheap = await database.Query<Order>("SELECT * FROM [Orders] WHERE [Total] < @max", new { max = new Money(100m) });
            
            order.Total = new Money(50m);
            await orders.Update(order);
            await orders.UpdateColumn(order, nameof(Order.Backup), new Email("ada@example.org"));
            
            await orders.BulkInsert([new Order { Contact = new Email("cyd@example.com") }]);
            
            await foreach (var row in orders.QueryStream())
                Console.WriteLine(row.Contact.Address);
            
            await orders.DeleteKey(id!);
            //end sample
        }

        public static async Task TypeHandlers6(IServiceCollection services, string connectionString)
        {
            //sample: TypeHandlers6
            services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
                .AddTypeHandler<Priority, string>(p => p.ToString(), s => Enum.Parse<Priority>(s));
            await using var provider = services.BuildServiceProvider();
            
            var tickets = provider.GetRequiredService<IDatabase>().Table<Ticket>();
            await tickets.CreateTable();
            Assert.Equal("varchar(10) NULL", await Stated.Column(provider.GetRequiredService<IDatabase>(), "Ticket", "Priority")); //stated
            var ticket = new Ticket { Priority = Priority.High };
            await tickets.Insert(ticket);
            var stored = await tickets.QueryKey(ticket.Id);           // stored as the text "High"
            Assert.Equal("High", await Stated.Scalar(provider.GetRequiredService<IDatabase>(), "SELECT [Priority] FROM [Ticket]")); //stated
            //end sample
        }

        public static async Task TypeHandlers7(IServiceCollection services, string connectionString)
        {
            //sample: TypeHandlers7
            services.AddSqlServerDatabase("orders", o => o.ConnectionString = connectionString)
                .AddTypeHandler(new EmailHandler());
            services.AddSqlServerDatabase("archive", o => o.ConnectionString = connectionString)
                .AddTypeHandler<Email, string>(e => e.Address.ToLowerInvariant(), s => new Email(s));
            //end sample
        }

    }
}

namespace cl2j.Database.IntegrationTests.DocumentationSamples.Pages.TypeMapping
{
    using System.Data;
    using System.Data.Common;
    using System.Text.Json;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;
    using cl2j.Database.CommandBuilders;
    using cl2j.Database.Configuration;
    using cl2j.Database.DataAnnotations;
    using cl2j.Database.Databases;
    using cl2j.Database.Descriptors;
    using cl2j.Database.Exceptions;
    using cl2j.Database.Helpers;
    using cl2j.Database.Keys;
    using cl2j.Database.SqlServer;
    using cl2j.Database.TypeHandlers;

    //sample: TypeMapping1
    [Table("Person")]
    public class Person
    {
        public int Id { get; set; }
    
        [Column(Name = "Name", TypeName = "nvarchar(100)")]
        public string Name { get; set; } = null!;
    
        [Column(Name = "Initial", TypeName = "nchar(1)")]
        public char Initial { get; set; }
    }
    //end sample

    public static class Samples
    {
    }
}

namespace cl2j.Database.IntegrationTests.DocumentationSamples.Pages.ReadmeSqlServer
{
    using System.Data;
    using System.Data.Common;
    using System.Text.Json;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;
    using cl2j.Database.CommandBuilders;
    using cl2j.Database.Configuration;
    using cl2j.Database.DataAnnotations;
    using cl2j.Database.Databases;
    using cl2j.Database.Descriptors;
    using cl2j.Database.Exceptions;
    using cl2j.Database.Helpers;
    using cl2j.Database.Keys;
    using cl2j.Database.SqlServer;
    using cl2j.Database.TypeHandlers;

    public static class Samples
    {
        public static async Task ReadmeSqlServer1(IServiceCollection services, string connectionString)
        {
            //sample: ReadmeSqlServer1
            services.AddSqlServerDatabase(o => o.ConnectionString = connectionString);
            //end sample
        }

    }
}

//</generated pages>
