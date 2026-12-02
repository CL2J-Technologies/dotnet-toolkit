using System.Data;
using System.Data.Common;
using System.Reflection;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Descriptors;
using cl2j.Database.Helpers;
using Xunit;

namespace cl2j.Database.Generators.Tests
{
    /// <summary>
    ///     A consumer assembly compiled with the generator, loaded next to the running cl2j.Database, and
    ///     read through both readers: what the generator wrote and what cl2j.Database builds at run time.
    ///     Loading it runs nothing in it, so these also prove that a generated reader is found when the
    ///     entity's assembly has not executed a line yet: an entity library read from an application.
    /// </summary>
    public class GeneratedReaderBehaviourTests
    {
        private static readonly Lazy<Assembly> Consumer = new(() => GeneratorHarness.Load(GeneratorHarness.RunClean("""
            using System;
            using cl2j.Database.DataAnnotations;

            namespace Consumer
            {
                public enum Level : byte { Low = 1, High = 2 }

                [Table("Everything")]
                public class Everything
                {
                    [Column(Key = KeyType.Key)]
                    public int Id { get; set; }

                    [Column(Name = "label", Required = true)]
                    public string Name { get; set; } = "";

                    public byte Small { get; set; }

                    [Column(Required = true)]
                    public float Rate { get; set; }

                    public DateTimeOffset? Seen { get; set; }

                    public DateOnly Day { get; set; }

                    public char Grade { get; set; }

                    public Level Level { get; set; }

                    public Level? MaybeLevel { get; set; }

                    [Column(Json = true)]
                    public int[]? Values { get; set; }

                    public decimal? Amount { get; set; }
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

        private static DataTable Rows()
        {
            var table = new DataTable();
            foreach (var (name, type) in new[] { ("Id", typeof(int)), ("label", typeof(string)), ("Small", typeof(short)), ("Rate", typeof(double)), ("Seen", typeof(DateTime)), ("Day", typeof(DateTime)), ("Grade", typeof(string)), ("Level", typeof(int)), ("MaybeLevel", typeof(int)), ("Values", typeof(string)), ("Amount", typeof(decimal)) })
                table.Columns.Add(name, type);
            table.Rows.Add(1, "full", (short)200, 1.5d, new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Unspecified), new DateTime(2026, 1, 2), "B", 2, 1, "[1,2]", 9.5m);
            table.Rows.Add(2, "empty", DBNull.Value, 0.25d, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value);
            return table;
        }

        [Fact]
        public void The_generated_reader_is_found_and_reads_like_the_runtime_one()
        {
            var type = Consumer.Value.GetType("Consumer.Everything")!;
            var method = typeof(GeneratedReaderBehaviourTests).GetMethod(nameof(ReadBoth), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(type);

            var (generated, runtime) = ((List<object?>, List<object?>))method.Invoke(null, null)!;

            Assert.Equal(2, generated.Count);
            for (var row = 0; row < generated.Count; ++row)
            {
                foreach (var property in type.GetProperties())
                {
                    var g = property.GetValue(generated[row]);
                    var r = property.GetValue(runtime[row]);
                    Assert.True(g is int[] a && r is int[] b ? a.SequenceEqual(b) : Equals(g, r), $"row {row}, {property.Name}: '{g}' generated, '{r}' at run time");
                }
            }

            Assert.Equal((byte)200, type.GetProperty("Small")!.GetValue(generated[0]));
            Assert.Equal(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), type.GetProperty("Seen")!.GetValue(generated[0]));
            Assert.Equal('B', type.GetProperty("Grade")!.GetValue(generated[0]));
            Assert.Null(type.GetProperty("Seen")!.GetValue(generated[1]));
        }

        [Fact]
        public void The_shape_the_generator_wrote_is_the_shape_cl2j_Database_computes()
        {
            var type = Consumer.Value.GetType("Consumer.Everything")!;
            var generatedClass = Consumer.Value.GetType("cl2j.Database.Generated.DbReader_Consumer_Everything")!;

            var written = (string)generatedClass.GetField("Shape", BindingFlags.NonPublic | BindingFlags.Static)!.GetRawConstantValue()!;

            Assert.Equal(RuntimeRowReader.Shape(TableDescriptorFactory.Create(type, new Formatter())), written);
        }

        private static (List<object?> Generated, List<object?> Runtime) ReadBoth<T>()
        {
            var descriptor = TableDescriptorFactory.Create(typeof(T), new Formatter());

            var generated = DbReaderExtensions.GetRowReader<T>(descriptor);
            Assert.True(generated.IsGenerated);
            var runtime = RuntimeRowReader.Create<T>(descriptor);

            return (ReadAll(generated), ReadAll(runtime));
        }

        private static List<object?> ReadAll<T>(DbRowReader<T> reader)
        {
            using DbDataReader data = Rows().CreateDataReader();
            var ordinals = reader.GetOrdinals(data);
            var rows = new List<object?>();
            while (data.Read())
                rows.Add(reader.Read(data, ordinals));
            return rows;
        }
    }
}
