using System.Reflection;
using cl2j.Database.Descriptors;
using cl2j.Database.Helpers;
using Xunit;

namespace cl2j.Database.Generators.Tests
{
    /// <summary>
    ///     The generator reads a key the way cl2j.Database does: strictly when it has no key
    ///     generator. The shapes of 6.7 entities are what they were, and an entity declared with
    ///     <c>IsKey</c>, <c>KeySource</c> or <c>KeyGenerator</c> gets the shape the run time
    ///     computes, so its generated reader is used.
    /// </summary>
    public class KeyModelShapeTests
    {
        private static readonly Lazy<Assembly> Consumer = new(() => GeneratorHarness.Load(GeneratorHarness.RunClean("""
            using System;
            using cl2j.Database.DataAnnotations;
            using cl2j.Database.Keys;

            namespace Consumer
            {
                [Table("PlainKey")]
                public class PlainKey
                {
                    [Column(IsKey = true)]
                    public int Id { get; set; }
                }


                [Table("ConventionKey")]
                public class ConventionKey
                {
                    public int Id { get; set; }

                    [Column(Required = true)]
                    public string Name { get; set; } = "";
                }

                [Table("ServerKey")]
                public class ServerKey
                {
                    [Column(KeySource = KeySource.Server)]
                    public long Id { get; set; }
                }

                [Table("CallerKey")]
                public class CallerKey
                {
                    [Column(KeySource = KeySource.Caller)]
                    public int Id { get; set; }
                }

                [Table("CallerGeneratedKey")]
                public class CallerGeneratedKey
                {
                    [Column(KeySource = KeySource.Caller, KeyGenerator = typeof(GuidV7KeyGenerator))]
                    public Guid Id { get; set; }
                }

                [Table("GeneratedKey")]
                public class GeneratedKey
                {
                    [Column(KeyGenerator = typeof(GuidV7KeyGenerator))]
                    public Guid Id { get; set; }

                    //A key is declared, so this is not one by convention.
                    public int Other { get; set; }
                }

                [Table("DeclaredKey")]
                public class DeclaredKey
                {
                    [Column(IsKey = true, Length = 20)]
                    public string Code { get; set; } = "";

                    //A key is declared, so this is not one by convention.
                    public int Id { get; set; }
                }

                [Table("MixedKey")]
                public class MixedKey
                {
                    [Column(KeySource = KeySource.Generator, KeyGenerator = typeof(GuidV7KeyGenerator))]
                    public Guid Batch { get; set; }

                    [Column(KeySource = KeySource.Caller, Length = 20)]
                    public string Code { get; set; } = "";

                    public int Id { get; set; }
                }
            }
            """)));

        private sealed class Formatter : IDatabaseFormatter
        {
            public string FormatTableName(string table, string? schema = null) => table;

            public string FormatColumnName(string name) => name;

            public string GetColumnDataType(ColumnDescriptor column) => throw new NotSupportedException();

            public string GetColumnKeyType(ColumnDescriptor column) => throw new NotSupportedException();

            public string FormatParameterName(string name) => "@" + name;
        }

        private static string Written(string type)
        {
            var generated = Consumer.Value.GetType($"cl2j.Database.Generated.DbReader_Consumer_{type}")!;
            return (string)generated.GetField("Shape", BindingFlags.NonPublic | BindingFlags.Static)!.GetRawConstantValue()!;
        }

        private static string Computed(string type)
            => RuntimeRowReader.Shape(TableDescriptorFactory.Create(Consumer.Value.GetType($"Consumer.{type}")!, new Formatter()));

        [Theory]
        [InlineData("PlainKey", "1|Id=Id:S")]
        [InlineData("ConventionKey", "1|Id=Id:S|Name=Name:S")]
        public void The_shape_of_a_67_entity_is_unchanged(string type, string shape)
        {
            Assert.Equal(shape, Written(type));
            Assert.Equal(shape, Computed(type));
        }

        [Theory]
        [InlineData("ServerKey", "1|Id=Id:S")]
        [InlineData("CallerKey", "1|Id=Id:S")]
        [InlineData("CallerGeneratedKey", "1|Id=Id:O")]
        [InlineData("GeneratedKey", "1|Id=Id:O|Other=Other:O")]
        [InlineData("MixedKey", "1|Batch=Batch:O|Code=Code:S|Id=Id:O")]
        [InlineData("DeclaredKey", "1|Code=Code:S|Id=Id:O")]
        public void A_key_declared_with_a_source_or_a_generator_has_the_shape_the_run_time_computes(string type, string shape)
        {
            Assert.Equal(shape, Written(type));
            Assert.Equal(shape, Computed(type));
        }
    }
}
