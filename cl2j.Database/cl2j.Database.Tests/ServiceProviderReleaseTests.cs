using System.Runtime.CompilerServices;
using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Descriptors;
using cl2j.Database.Keys;
using cl2j.Database.SqlServer;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     The descriptor cache is static and holds every command builder it has served, so a builder
    ///     that held its container would keep every container ever built alive (a test suite builds
    ///     many). The builder of a database made through dependency injection keeps no reference to
    ///     its container: the key generators code names are resolved from it when the database is
    ///     created and kept, and a generator an attribute names is never taken from it.
    /// </summary>
    public class ServiceProviderReleaseTests
    {
        [Fact]
        public void A_container_that_is_released_is_collected_while_its_command_builder_lives_on()
        {
            var (builder, container) = BuildAndRelease();

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            Assert.False(container.TryGetTarget(out _), "The container is still alive.");

            //The builder lives on, in the descriptor cache and here, with the generator it resolved
            //from the container; an attribute generator is made with its parameterless constructor.
            var configured = TableDescriptorFactory.Create(typeof(SpGeneratedRow), builder).Keys.Single().KeyGenerator;
            var attribute = TableDescriptorFactory.Create(typeof(SpGeneratedLaterRow), builder).Keys.Single().KeyGenerator;
            Assert.Equal(1, Assert.IsType<SpLongGenerator>(configured).Number);
            Assert.Equal(0, Assert.IsType<SpLongGenerator>(attribute).Number);
        }

        //Apart, and never inlined, so that no local of the test reaches the container.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static (RelationalCommandBuilder Builder, WeakReference<ServiceProvider> Container) BuildAndRelease()
        {
            var services = new ServiceCollection();
            services.AddSqlServerDatabase(o => o.ConnectionString = "Server=localhost;Database=Test")
                .Entity<SpGeneratedRow>(e => e.Key(o => o.Id).Generated<SpLongGenerator>());
            services.AddSingleton(_ => new SpLongGenerator(1));
            var provider = services.BuildServiceProvider();
            var builder = (RelationalCommandBuilder)provider.GetRequiredService<ICommandBuilder>();

            //Puts the builder in the static descriptor cache, with the generator of the container.
            Assert.Equal(1, Assert.IsType<SpLongGenerator>(TableDescriptorFactory.Create(typeof(SpGeneratedRow), builder).Keys.Single().KeyGenerator).Number);

            provider.Dispose();
            return (builder, new WeakReference<ServiceProvider>(provider));
        }

        public sealed class SpLongGenerator : KeyGenerator<long>
        {
            public SpLongGenerator() { }

            //1 for the instance the container holds; 0 for one made with the parameterless constructor.
            public SpLongGenerator(int number)
            {
                Number = number;
            }

            public int Number { get; }

            public override long NewKey(ColumnDescriptor column) => 0;
        }

        [Table("SpGenerated")]
        public sealed class SpGeneratedRow
        {
            public long Id { get; set; }
        }

        [Table("SpGeneratedLater")]
        private sealed class SpGeneratedLaterRow
        {
            [Column(KeyGenerator = typeof(SpLongGenerator))]
            public long Id { get; set; }
        }
    }
}
