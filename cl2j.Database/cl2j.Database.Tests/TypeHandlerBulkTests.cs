using System.Data;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Descriptors;
using cl2j.Database.Domain;
using cl2j.Database.Helpers;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     The rows a bulk insert sends are made of stored types: every provider writes from them.
    /// </summary>
    public class TypeHandlerBulkTests
    {
        private static DataTable Rows(ICommandBuilder builder, params Contact[] items)
        {
            var table = TableDescriptorFactory.Create(typeof(Contact), builder.DatabaseFormatter);
            return DataTableHelpers.CreateDataTable(items, "Contacts", table.Columns);
        }

        private static object Cell(DataTable table, string column) => table.Rows[0][column];

        [Theory]
        [InlineData("Id", typeof(int))]
        [InlineData("Email", typeof(string))]
        [InlineData("Backup", typeof(string))]
        [InlineData("Total", typeof(decimal))]
        [InlineData("Discount", typeof(decimal))]
        [InlineData("Priority", typeof(string))]
        [InlineData("Previous", typeof(string))]
        [InlineData("Parent", typeof(int))]
        public void A_column_of_the_table_is_of_the_stored_type(string column, Type expected)
        {
            var table = Rows(TypeHandlerHarness.SqlServer());

            Assert.Equal(expected, table.Columns[column]!.DataType);
        }

        [Fact]
        public void A_row_holds_the_stored_values()
        {
            var table = Rows(TypeHandlerHarness.SqlServer(), new Contact
            {
                Id = new OrderId(3),
                Email = new Email("a@b.c"),
                Backup = new Email("d@e.f"),
                Total = new Money(45.5m),
                Discount = new Money(0.25m),
                Priority = Priority.High,
                Previous = Priority.Low,
                Parent = new OrderId(2),
            });

            Assert.Equal(3, Cell(table, "Id"));
            Assert.Equal("a@b.c", Cell(table, "Email"));
            Assert.Equal("d@e.f", Cell(table, "Backup"));
            Assert.Equal(45.5m, Cell(table, "Total"));
            Assert.Equal(0.25m, Cell(table, "Discount"));
            Assert.Equal("High", Cell(table, "Priority"));
            Assert.Equal("Low", Cell(table, "Previous"));
            Assert.Equal(2, Cell(table, "Parent"));
        }

        [Fact]
        public void A_null_property_is_a_database_null()
        {
            var table = Rows(TypeHandlerHarness.SqlServer(), new Contact { Email = null! });

            foreach (var column in new[] { "Email", "Backup", "Discount", "Previous", "Parent" })
                Assert.Equal(DBNull.Value, Cell(table, column));
        }

        [Fact]
        public void A_handler_returning_null_writes_a_database_null()
        {
            var builder = TypeHandlerHarness.SqlServer(b => b
                .AddTypeHandler<Email, string>(_ => null!, a => new Email(a))
                .AddTypeHandler(new MoneyHandler())
                .AddTypeHandler(new OrderIdHandler())
                .AddTypeHandler(new PriorityAsTextHandler()));

            var table = Rows(builder, new Contact { Email = new Email("dropped") });

            Assert.Equal(DBNull.Value, Cell(table, "Email"));
        }
    }
}
