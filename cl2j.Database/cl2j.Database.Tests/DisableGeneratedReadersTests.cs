using System.Data;
using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Descriptors;
using cl2j.Database.Helpers;
using Microsoft.Data.SqlClient;
using Xunit;

namespace cl2j.Database.Tests
{
    [CollectionDefinition(nameof(RunsAlone), DisableParallelization = true)]
    public sealed class RunsAlone;

    /// <summary>
    ///     The switch is process-wide, so this runs alone: a reader resolved by another test while it is
    ///     on would be the run-time one, cached for the rest of the run.
    /// </summary>
    [Collection(nameof(RunsAlone))]
    public class DisableGeneratedReadersTests
    {
        [Fact]
        public async Task The_switch_makes_a_generated_entity_use_the_runtime_reader()
        {
            TestProviders.RegisterSqlServer();
            var formatter = CommandBuilderFactory.GetCommandBuilder(new SqlConnection()).DatabaseFormatter;
            var descriptor = TableDescriptorFactory.Create(typeof(SwitchedRow), formatter);

            AppContext.SetSwitch(DbReaderExtensions.DisableGeneratedReadersSwitch, true);
            try
            {
                Assert.False(DbReaderExtensions.GetRowReader<SwitchedRow>(descriptor).IsGenerated);

                var table = new DataTable();
                table.Columns.Add("Id", typeof(int));
                table.Columns.Add("Label", typeof(string));
                table.Rows.Add(1, "switched");
                var rows = await table.CreateDataReader().Read<SwitchedRow>(descriptor);

                Assert.Equal("switched", Assert.Single(rows).Label);
            }
            finally
            {
                AppContext.SetSwitch(DbReaderExtensions.DisableGeneratedReadersSwitch, false);
            }
        }
    }

    [Table("Switched")]
    public sealed class SwitchedRow
    {
        public int Id { get; set; }

        [Column(Length = 20)]
        public string? Label { get; set; }
    }
}
