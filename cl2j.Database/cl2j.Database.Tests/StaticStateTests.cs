using System.Data.Common;
using System.Reflection;
using System.Runtime.CompilerServices;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.Helpers;
using cl2j.Database.MySql;
using cl2j.Database.PostgreSql;
using cl2j.Database.SqlServer;
using cl2j.Database.TypeHandlers;
using Microsoft.Extensions.Logging;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     No configuration of the library is process-wide (issues #165 and #201): no static field
    ///     holds a command builder, database options, a logger or a connection, alone or in a
    ///     collection, and no cache keeps a command builder alive. An operation can then only get
    ///     them from the database it runs on.
    /// </summary>
    public class StaticStateTests
    {
        private static readonly Type[] Configuration =
        [
            typeof(ICommandBuilder), typeof(IDatabaseFormatter), typeof(IDatabase), typeof(IDatabaseSession),
            typeof(DatabaseOptions), typeof(ILogger), typeof(ILoggerFactory), typeof(DbConnection),
            typeof(DatabaseContext), typeof(OperationContext),
        ];

        //Static fields of those types that are not configuration.
        private static readonly string[] NotConfiguration =
        [
            //The connections a bulk insert is writing on at this moment, so that a second command on
            //one of them is refused. An entry lives as long as the write, and holds nothing else.
            "BulkWriteGuard.Writing",
        ];

        [Fact]
        public void No_static_field_of_the_library_holds_the_configuration_of_a_database()
        {
            Assembly[] libraries =
            [
                typeof(BaseDatabase).Assembly,
                typeof(SqlServerDatabase).Assembly,
                typeof(MySqlDatabase).Assembly,
                typeof(PostgreSqlDatabase).Assembly,
            ];

            var found = libraries
                .SelectMany(a => a.GetTypes())
                .SelectMany(t => t.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                .Where(f => Holds(f.FieldType))
                .Select(f => $"{f.DeclaringType!.Name}.{f.Name}")
                .Except(NotConfiguration)
                .Order(StringComparer.Ordinal)
                .ToList();

            Assert.Empty(found);
        }

        //What is cached for a builder, a descriptor or a row reader, must not be what keeps it alive.
        [Fact]
        public void A_cached_descriptor_does_not_keep_its_command_builder_alive()
        {
            var builder = DescribeWithANewBuilder();

            Collect();

            Assert.False(builder.IsAlive);
        }

        [Fact]
        public void A_cached_row_reader_with_a_handler_does_not_keep_its_command_builder_alive()
        {
            var builder = ReadWithANewBuilder();

            Collect();

            Assert.False(builder.IsAlive);
        }

        [Fact]
        public void A_cached_statement_does_not_keep_its_command_builder_alive()
        {
            var builder = BuildAStatementWithANewBuilder();

            Collect();

            Assert.False(builder.IsAlive);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static WeakReference BuildAStatementWithANewBuilder()
        {
            var builder = new TestProviderCommandBuilder();
            Assert.NotNull(new ViewStatements(typeof(Parcel), null).For(builder).Insert);
            return new WeakReference(builder);
        }

        //Apart from the tests, so that nothing of theirs still refers to the builder.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static WeakReference DescribeWithANewBuilder()
        {
            var builder = new TestProviderCommandBuilder();
            TableDescriptorFactory.Create(typeof(Parcel), builder);
            return new WeakReference(builder);
        }

        //The type mapper of this builder answers with a handler, so the reader is cached for the
        //descriptor, and the descriptor refers to the mapper, which refers to the builder.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static WeakReference ReadWithANewBuilder()
        {
            var builder = new LabellingCommandBuilder();
            var descriptor = TableDescriptorFactory.Create(typeof(Labelled), builder);
            Assert.True(descriptor.HasTypeHandler);
            Assert.NotNull(DbReaderExtensions.GetRowReader<Labelled>(descriptor));
            return new WeakReference(builder);
        }

        private static void Collect()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        internal sealed record Label(string Text);

        internal sealed class Labelled
        {
            public int Id { get; set; }

            public Label Name { get; set; } = new("");
        }

        private sealed class LabelHandler : TypeHandler<Label, string>
        {
            public override string ToStored(Label value) => value.Text;

            public override Label FromStored(string value) => new(value);
        }

        private sealed class LabelMapper(TypeMapper builtIn) : DelegatingTypeMapper(builtIn)
        {
            public override TypeHandler? GetHandler(ColumnDescriptor column)
                => column.Property.PropertyType == typeof(Label) ? new LabelHandler() : base.GetHandler(column);
        }

        private sealed class LabellingCommandBuilder : TestProviderCommandBuilder
        {
            protected override TypeMapper CreateTypeMapper(TypeMapper builtIn) => new LabelMapper(builtIn);
        }

        //A delegate does not hold what its parameters name, as the cached lambdas of the compiler.
        //A weak table does not hold its key: what it holds is its value. One keyed by a connection is
        //still a map from connections, which only the exclusion above may be.
        private static bool Holds(Type type)
        {
            if (typeof(Delegate).IsAssignableFrom(type))
                return false;
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ConditionalWeakTable<,>))
            {
                var arguments = type.GetGenericArguments();
                return typeof(DbConnection).IsAssignableFrom(arguments[0]) || Holds(arguments[1]);
            }

            if (Configuration.Any(c => c.IsAssignableFrom(type)))
                return true;
            if (type.HasElementType)
                return Holds(type.GetElementType()!);

            return type.IsGenericType && type.GetGenericArguments().Any(Holds);
        }
    }
}
