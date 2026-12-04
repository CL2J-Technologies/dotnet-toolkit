using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using cl2j.Database.Domain;
using cl2j.Database.SqlServer;
using Microsoft.Extensions.DependencyInjection;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     Command builders that carry type handlers, built the way an application gets them: through
    ///     dependency injection.
    /// </summary>
    internal static class TypeHandlerHarness
    {
        private const string ConnectionString = "Server=localhost;Database=Test";

        /// <summary>A SQL Server command builder with the handler of every domain type.</summary>
        public static ICommandBuilder SqlServer() => SqlServer(AddDomainHandlers);

        public static ICommandBuilder SqlServer(Action<IDatabaseBuilder> register, IIdentifierGenerator? identifierGenerator = null)
        {
            var services = new ServiceCollection();
            register(services.AddSqlServerDatabase(o => o.ConnectionString = ConnectionString, identifierGenerator));

            using var provider = services.BuildServiceProvider();
            return provider.GetRequiredService<ICommandBuilder>();
        }

        public static void AddDomainHandlers(IDatabaseBuilder builder)
            => builder
                .AddTypeHandler(new EmailHandler())
                .AddTypeHandler(new MoneyHandler())
                .AddTypeHandler(new OrderIdHandler())
                .AddTypeHandler(new BigOrderIdHandler())
                .AddTypeHandler(new CustomerIdHandler())
                .AddTypeHandler(new DocumentIdHandler())
                .AddTypeHandler(new PriorityAsTextHandler());
    }
}
