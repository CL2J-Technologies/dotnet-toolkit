using cl2j.Database.DataAnnotations;
using cl2j.Database.Descriptors;
using cl2j.Database.Helpers;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     What a bulk insert writes for each property of an item: the one rule every provider's
    ///     reader is made of.
    /// </summary>
    public class StoredValuesTests
    {
        public sealed class Payload
        {
            public string Text { get; set; } = string.Empty;
        }

        [Table("StoredValuesRow")]
        public sealed class StoredRow
        {
            [Column(Name = "Name", Length = 20)]
            public string Name { get; set; } = string.Empty;

            [Column(Name = "Quantity")]
            public int? Quantity { get; set; }

            [Column(Name = "Body", Json = true)]
            public Payload? Body { get; set; }

            [Column(Name = "CreatedAt")]
            public DateTimeOffset CreatedAt { get; set; }

            [Column(Name = "SeenAt", Default = "SYSDATETIMEOFFSET()")]
            public DateTimeOffset SeenAt { get; set; }

            [Column(Name = "MaybeAt")]
            public DateTimeOffset? MaybeAt { get; set; }
        }

        private static object Stored(StoredRow item, string column)
        {
            var formatter = TestProviders.SqlServerBuilder().DatabaseFormatter;
            var descriptor = TableDescriptorFactory.Create(typeof(StoredRow), formatter).Columns.Single(c => c.Name == column);
            return StoredValues.Of(item, descriptor);
        }

        [Fact]
        public void A_null_value_becomes_DBNull()
        {
            var item = new StoredRow { Name = "a", Quantity = null, Body = null };

            Assert.Equal(DBNull.Value, Stored(item, "Quantity"));
            Assert.Equal(DBNull.Value, Stored(item, "Body"));
        }

        [Fact]
        public void A_value_is_kept_as_it_is()
        {
            var item = new StoredRow { Name = "widget", Quantity = 7 };

            Assert.Equal("widget", Stored(item, "Name"));
            Assert.Equal(7, Stored(item, "Quantity"));
        }

        [Fact]
        public void A_json_value_is_serialised_to_text()
        {
            var stored = Stored(new StoredRow { Body = new Payload { Text = "hi" } }, "Body");

            Assert.Equal(ConnectionExtensions.ToJsonString(new Payload { Text = "hi" }), stored);
            Assert.Contains("hi", (string)stored, StringComparison.Ordinal);
        }

        public sealed class Renamed
        {
            [System.Text.Json.Serialization.JsonPropertyName("note")]
            public string Text { get; set; } = string.Empty;
        }

        [Fact]
        public void A_json_value_is_written_with_the_system_text_json_attributes_of_its_type()
        {
            //The write options are fixed, so a type reshapes what it stores with its own attributes.
            Assert.Equal("{\"note\":\"hi\"}", ConnectionExtensions.ToJsonString(new Renamed { Text = "hi" }));
        }
        [Fact]
        public void A_DateTimeOffset_without_a_default_keeps_the_value_it_has()
        {
            //Every value used to be stamped with the current time, which replaced what the caller
            //had set.
            var old = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.FromHours(2));

            var stored = (DateTimeOffset)Stored(new StoredRow { CreatedAt = old }, "CreatedAt");

            Assert.Equal(old, stored);
            Assert.Equal(TimeSpan.FromHours(2), stored.Offset);
        }

        [Fact]
        public void A_null_DateTimeOffset_is_stored_as_null_not_as_the_current_time()
        {
            //As Insert does: a property that can be null and is, is NULL. Only a DateTimeOffset?
            //can be null, and it is not of the type a current time was once made for.
            Assert.Equal(DBNull.Value, Stored(new StoredRow { MaybeAt = null }, "MaybeAt"));
        }

        [Fact]
        public void A_DateTimeOffset_with_a_default_keeps_the_value_it_has()
        {
            var seen = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

            Assert.Equal(seen, (DateTimeOffset)Stored(new StoredRow { SeenAt = seen }, "SeenAt"));
        }
    }
}
