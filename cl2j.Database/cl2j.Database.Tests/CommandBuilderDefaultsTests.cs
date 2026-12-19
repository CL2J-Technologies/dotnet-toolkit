using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.Domain;
using cl2j.Database.Exceptions;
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

            public IIdentifierGenerator IdentifierGenerator => throw new NotSupportedException();

            public TextStatement GetTableExistsStatement(Type type) => throw new NotSupportedException();

            public TextStatement GetDropTableStatement(Type type) => throw new NotSupportedException();

            public TextStatement GetCreateTableStatement(Type type) => throw new NotSupportedException();

            public TextStatement GetInsertStatement(Type type) => throw new NotSupportedException();

            public TextStatement GetUpdateStatement(Type type) => throw new NotSupportedException();

            public TextStatement GetUpdateColumnStatement(Type type, string columnName) => throw new NotSupportedException();

            public TextStatement GetDeleteStatement(Type type) => throw new NotSupportedException();

            public TextStatement GetQueryStatement(Type type) => throw new NotSupportedException();

            public TextStatement GetQueryStatement(Type type, Type paramType) => throw new NotSupportedException();

            public TextStatement GetQueryByKeyStatement(Type type) => throw new NotSupportedException();

            public TextStatement GetQueryByKeysStatement(Type type, IEnumerable<object> values) => throw new NotSupportedException();

            public Task BulkInsert<TIn>(DbConnection connection, IEnumerable<TIn> items, DatabaseOptions options, CancellationToken cancellationToken, DbTransaction? transaction = null) => throw new NotSupportedException();
        }

        [Fact]
        public void The_default_is_the_library_wide_limit_of_keys_per_statement()
        {
            ICommandBuilder builder = new BareCommandBuilder();

            Assert.Equal(QueryKeyBatches.MaxKeysPerStatement, builder.MaxKeysPerStatement);
            Assert.Equal(2000, builder.MaxKeysPerStatement);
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
