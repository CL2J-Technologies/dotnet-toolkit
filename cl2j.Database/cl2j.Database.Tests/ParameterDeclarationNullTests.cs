using System.Data;
using cl2j.Database.Descriptors;
using cl2j.Database.Helpers;
using Microsoft.Data.SqlClient;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     The nulls <see cref="ParameterDeclaration"/> cannot take a type for from a value: with no
    ///     column to read the property from, with a byte array, and with a reference type the
    ///     provider can only infer from a value.
    /// </summary>
    public class ParameterDeclarationNullTests
    {
        private static ColumnDescriptor Column(object shape, string name)
        {
            var formatter = TestProviders.SqlServerBuilder().DatabaseFormatter;
            return TableDescriptorFactory.Create(shape.GetType(), formatter).Columns.Single(c => c.Name == name);
        }

        [Fact]
        public void A_null_with_no_column_is_left_to_the_provider()
        {
            var parameter = (SqlParameter)ParameterDeclaration.Bind(new SqlCommand(), "p", null, null);

            Assert.Equal(DBNull.Value, parameter.Value);
            Assert.Equal(DbType.String, parameter.DbType);
        }

        //A type of our own that no provider infers a type from, and that has no type handler.
        public readonly struct Opaque
        {
        }

        [Fact]
        public void A_null_of_a_stored_type_the_provider_cannot_infer_and_no_handler_declares_is_refused()
        {
            //The probe asks the provider to infer a type from a default value. SqlClient refuses one it
            //knows nothing of, and with no handler to declare the parameter instead, that refusal is
            //the caller's to read: it is not swallowed into a parameter of the provider's default type.
            var shape = new { Thing = (Opaque?)null };

            Assert.Throws<ArgumentException>(() => ParameterDeclaration.Bind(new SqlCommand(), "Thing", Column(shape, "Thing"), shape.Thing));
        }

        [Fact]
        public void A_null_byte_array_is_declared_binary()
        {
            var shape = new { Payload = (byte[]?)null };

            var parameter = (SqlParameter)ParameterDeclaration.Bind(new SqlCommand(), "Payload", Column(shape, "Payload"), shape.Payload);

            Assert.Equal(DbType.Binary, parameter.DbType);
            Assert.Equal(DBNull.Value, parameter.Value);
        }

        [Fact]
        public void A_null_of_a_reference_type_the_provider_cannot_infer_keeps_the_providers_default()
        {
            var shape = new { Tags = (List<string>?)null };

            var parameter = (SqlParameter)ParameterDeclaration.Bind(new SqlCommand(), "Tags", Column(shape, "Tags"), shape.Tags);

            Assert.Equal(DBNull.Value, parameter.Value);
            Assert.Equal(DbType.String, parameter.DbType);
        }
    }
}
