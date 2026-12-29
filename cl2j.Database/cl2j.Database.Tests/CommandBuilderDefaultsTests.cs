using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.Domain;
using cl2j.Database.Exceptions;
using cl2j.Database.TypeMatrix;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     <see cref="ICommandBuilder"/> gives a provider two optional members a default: how many
    ///     keys one query-by-keys statement may carry, and a hook to adjust a parameter. A builder
    ///     written straight against the interface, rather than on <c>RelationalCommandBuilder</c>,
    ///     gets exactly these.
    /// </summary>
    public class CommandBuilderDefaultsTests
    {
        /// <summary>Implements the interface and nothing else, so every default stays in place.</summary>
        private sealed class BareCommandBuilder : ICommandBuilder
        {
            public bool Support(DbConnection connection) => throw new NotSupportedException();

            public IDatabaseFormatter DatabaseFormatter => throw new NotSupportedException();

            public TextStatement GetTableExistsStatement(TableDescriptor table) => throw new NotSupportedException();

            public TextStatement GetDropTableStatement(TableDescriptor table) => throw new NotSupportedException();

            public TextStatement GetCreateTableStatement(TableDescriptor table) => throw new NotSupportedException();

            public TextStatement GetInsertStatement(TableDescriptor table) => throw new NotSupportedException();

            public TextStatement GetUpdateStatement(TableDescriptor table) => throw new NotSupportedException();

            public TextStatement GetUpdateColumnStatement(TableDescriptor table, string columnName) => throw new NotSupportedException();

            public TextStatement GetDeleteStatement(TableDescriptor table) => throw new NotSupportedException();

            public TextStatement GetQueryStatement(TableDescriptor table) => throw new NotSupportedException();

            public TextStatement Filtered { get; } = new() { Text = "SELECT of a filter" };

            public TextStatement GetQueryStatement(TableDescriptor table, Type paramType) => Filtered;

            public TextStatement GetQueryByKeyStatement(TableDescriptor table) => throw new NotSupportedException();

            public TextStatement GetQueryByKeysStatement(TableDescriptor table, IEnumerable<object> values) => throw new NotSupportedException();

            public Task BulkInsert<TIn>(DbConnection connection, IEnumerable<TIn> items, DatabaseOptions options, CancellationToken cancellationToken, DbTransaction? transaction = null) => throw new NotSupportedException();
        }

        private static List<MethodInfo> StatementMethods()
            => typeof(ICommandBuilder).GetMethods().Where(m => m.Name.StartsWith("Get", StringComparison.Ordinal) && m.Name.EndsWith("Statement", StringComparison.Ordinal)).ToList();

        //A table, or what an upsert is written from, which carries one.
        private static readonly Type[] TableParameters = [typeof(TableDescriptor), typeof(UpsertDescriptor)];

        [Fact]
        public void The_interface_asks_for_the_statements_of_a_table_never_of_a_type()
        {
            var statements = StatementMethods();

            Assert.Equal(14, statements.Count);
            Assert.All(statements, m => Assert.Contains(m.GetParameters()[0].ParameterType, TableParameters));
        }

        [Fact]
        public void The_base_class_answers_the_interface_with_its_own_public_virtual_members()
        {
            var map = typeof(RelationalCommandBuilder).GetInterfaceMap(typeof(ICommandBuilder));
            var statements = StatementMethods();
            var answers = map.InterfaceMethods.Zip(map.TargetMethods).Where(pair => statements.Contains(pair.First)).ToList();

            Assert.Equal(14, answers.Count);
            Assert.All(answers, pair =>
            {
                Assert.True(pair.Second.IsPublic, pair.Second.Name);
                Assert.True(pair.Second.IsVirtual, pair.Second.Name);
                Assert.Contains(pair.Second.GetParameters()[0].ParameterType, TableParameters);
            });
        }

        [Fact]
        public void The_default_is_the_library_wide_limit_of_keys_per_statement()
        {
            ICommandBuilder builder = new BareCommandBuilder();

            Assert.Equal(QueryKeyBatches.MaxKeysPerStatement, builder.MaxKeysPerStatement);
            Assert.Equal(2000, builder.MaxKeysPerStatement);
        }

        [Fact]
        public void The_default_statement_for_one_row_is_that_of_the_filter()
        {
            var bare = new BareCommandBuilder();
            ICommandBuilder builder = bare;

            var statement = builder.GetQuerySingleStatement(new TableDescriptor(), typeof(object));

            Assert.Same(bare.Filtered, statement);
        }

        [Fact]
        public void A_builder_written_for_7_0_refuses_an_upsert_by_its_name()
        {
            ICommandBuilder builder = new BareCommandBuilder();
            var upsert = UpsertDescriptor.Create(TableDescriptorFactory.Create(typeof(MxInt), new cl2j.Database.SqlServer.SqlServerCommandBuilder()), [nameof(MxInt.V)], null);

            foreach (var call in new Action[] { () => builder.GetUpsertStatement(upsert), () => builder.GetInsertIfNotExistsStatement(upsert) })
                Assert.Contains(nameof(BareCommandBuilder), Assert.Throws<NotSupportedException>(call).Message, StringComparison.Ordinal);
        }

        [Fact]
        public void The_default_hook_leaves_the_parameter_as_it_was()
        {
            ICommandBuilder builder = new BareCommandBuilder();
            var parameter = new TestDbParameter { ParameterName = "@p", Value = "x" };

            builder.PrepareParameter(parameter, column: null);

            Assert.Equal("@p", parameter.ParameterName);
            Assert.Equal("x", parameter.Value);
        }

        [Fact]
        public void A_command_builder_that_is_not_relational_cannot_take_conventions()
        {
            var services = new ServiceCollection();
            services.AddDatabaseProvider(
                    null,
                    o => o.ConnectionString = "Server=localhost",
                    () => new BareCommandBuilder(),
                    (_, _, _) => throw new NotSupportedException())
                .Conventions(c => c.TableName(t => t.Name));

            using var provider = services.BuildServiceProvider();

            var exception = Assert.Throws<DatabaseException>(() => provider.GetRequiredService<IDatabase>());

            Assert.Contains("Conventions are registered", exception.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void A_command_builder_that_is_not_relational_cannot_take_handlers()
        {
            var services = new ServiceCollection();
            services.AddDatabaseProvider(
                    null,
                    o => o.ConnectionString = "Server=localhost",
                    () => new BareCommandBuilder(),
                    (_, _, _) => throw new NotSupportedException())
                .AddTypeHandler(new EmailHandler());

            using var provider = services.BuildServiceProvider();

            var exception = Assert.Throws<DatabaseException>(() => provider.GetRequiredService<IDatabase>());

            Assert.Contains(nameof(RelationalCommandBuilder), exception.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void A_command_builder_that_is_not_relational_cannot_take_a_type_mapper()
        {
            var services = new ServiceCollection();
            services.AddDatabaseProvider(
                    "bare",
                    o => o.ConnectionString = "x",
                    () => new BareCommandBuilder(),
                    (_, _, _) => throw new NotSupportedException())
                .UseTypeMapper(ours => ours);
            using var provider = services.BuildServiceProvider();

            var exception = Assert.Throws<DatabaseException>(() => provider.GetRequiredKeyedService<ICommandBuilder>("bare"));

            Assert.Contains("the database 'bare'", exception.Message, StringComparison.Ordinal);
            Assert.Contains(nameof(RelationalCommandBuilder), exception.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void A_command_builder_that_is_not_relational_still_resolves_without_handlers()
        {
            var services = new ServiceCollection();
            services.AddDatabaseProvider(
                null,
                o => o.ConnectionString = "Server=localhost",
                () => new BareCommandBuilder(),
                (_, _, _) => throw new NotSupportedException());

            using var provider = services.BuildServiceProvider();

            Assert.IsType<BareCommandBuilder>(provider.GetRequiredService<ICommandBuilder>());
        }

        private sealed class TestDbParameter : DbParameter
        {
            public override System.Data.DbType DbType { get; set; }

            public override System.Data.ParameterDirection Direction { get; set; }

            public override bool IsNullable { get; set; }

            [AllowNull]
            public override string ParameterName { get; set; } = string.Empty;

            [AllowNull]
            public override string SourceColumn { get; set; } = string.Empty;

            [AllowNull]
            public override object Value { get; set; } = string.Empty;

            public override bool SourceColumnNullMapping { get; set; }

            public override int Size { get; set; }

            public override void ResetDbType() { }
        }
    }
}
