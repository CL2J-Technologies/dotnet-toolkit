using cl2j.Database.Configuration;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>The naming rules a convention can be written with.</summary>
    public class NamingConventionsTests
    {
        [Theory]
        [InlineData("CustomerId", "customer_id")]
        [InlineData("HTTPServer", "http_server")]
        [InlineData("Address2Line", "address2_line")]
        [InlineData("HTTP2Server", "http2_server")]
        [InlineData("Id", "id")]
        [InlineData("ID", "id")]
        [InlineData("CustomerID", "customer_id")]
        [InlineData("already_snake", "already_snake")]
        [InlineData("Customer_Id", "customer_id")]
        [InlineData("_Hidden", "_hidden")]
        [InlineData("A", "a")]
        [InlineData("a", "a")]
        [InlineData("ABc", "a_bc")]
        [InlineData("orderTotal", "order_total")]
        [InlineData("IOStream", "io_stream")]
        [InlineData("DéjàVu", "déjà_vu")]
        [InlineData("", "")]
        public void SnakeCase_separates_the_words_and_lowers_them(string name, string expected)
            => Assert.Equal(expected, NamingConventions.SnakeCase(name));

        [Fact]
        public void SnakeCase_does_not_depend_on_the_culture_of_the_thread()
        {
            var culture = Thread.CurrentThread.CurrentCulture;
            try
            {
                //Turkish lowers I to a dotless one.
                Thread.CurrentThread.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");
                Assert.Equal("id", NamingConventions.SnakeCase("ID"));
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = culture;
            }
        }

        [Fact]
        public void SnakeCase_of_null_is_refused()
            => Assert.Throws<ArgumentNullException>(() => NamingConventions.SnakeCase(null!));
    }
}
