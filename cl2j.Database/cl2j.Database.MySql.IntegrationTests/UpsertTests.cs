using cl2j.Database.DataAnnotations;
using cl2j.Database.Exceptions;
using cl2j.Database.IntegrationTests;
using MySqlConnector;
using Xunit;

namespace cl2j.Database.MySql.IntegrationTests
{
    /// <summary>MySQL's run of the shared <see cref="UpsertTestsBase"/>.</summary>
    [Collection(MySqlTestGroup.Name)]
    public class UpsertTests(MySqlFixture fixture) : UpsertTestsBase(fixture)
    {
        protected override bool OtherMatch => false;

        protected override Type OtherIndexError => typeof(DatabaseException);

        [Fact]
        public async Task A_match_other_than_the_primary_key_is_refused_and_writes_nothing()
        {
            var table = Database.Table<UpsDevice>();
            var device = new UpsDevice { DeviceId = "phone", Owner = "owner", Slot = 1, CreatedBy = "ann" };

            var upsert = await Assert.ThrowsAsync<NotSupportedException>(() => table.Upsert(device, x => x.DeviceId, cancellationToken: Cancel));
            var insert = await Assert.ThrowsAsync<NotSupportedException>(() => table.InsertIfNotExists(device, x => new { x.Owner, x.Slot }, Cancel));

            Assert.Contains("primary key", upsert.Message, StringComparison.Ordinal);
            Assert.Contains("primary key", insert.Message, StringComparison.Ordinal);
            Assert.Empty(await table.Query(Cancel));
        }

        [Fact]
        public async Task A_value_another_unique_index_holds_is_reported_with_the_table_and_the_error_of_the_server()
        {
            var table = Database.Table<UpsDevice>();
            await table.Insert(new UpsDevice { DeviceId = "phone", Owner = "owner", Slot = 1, CreatedBy = "ann" }, Cancel);
            var other = new UpsDevice { DeviceId = "phone", Owner = "owner", Slot = 2, CreatedBy = "bob" };

            var error = await Assert.ThrowsAsync<DatabaseException>(() => table.Upsert(other, Cancel));

            Assert.Contains("UpsDevices", error.Message, StringComparison.Ordinal);
            Assert.Contains("unique index", error.Message, StringComparison.Ordinal);
            Assert.Equal(1242, Assert.IsType<MySqlException>(error.InnerException).Number);
            var insert = await Assert.ThrowsAsync<DatabaseException>(() => table.InsertIfNotExists(new UpsDevice { DeviceId = "tablet", Owner = "owner", Slot = 1, CreatedBy = "bob" }, Cancel));
            Assert.Equal(1242, Assert.IsType<MySqlException>(insert.InnerException).Number);
        }

        //The row of the key is found, and the update meets the value another row holds.
        [Fact]
        public async Task A_row_found_that_takes_the_value_of_another_is_reported_the_same_way()
        {
            var table = Database.Table<UpsDevice>();
            var phone = new UpsDevice { DeviceId = "phone", Owner = "owner", Slot = 1, CreatedBy = "ann" };
            await table.Insert(phone, Cancel);
            await table.Insert(new UpsDevice { DeviceId = "tablet", Owner = "owner", Slot = 2, CreatedBy = "ann" }, Cancel);
            phone.Slot = 2;

            var error = await Assert.ThrowsAsync<DatabaseException>(() => table.Upsert(phone, Cancel));

            Assert.Contains("UpsDevices", error.Message, StringComparison.Ordinal);
            Assert.Contains("unique index", error.Message, StringComparison.Ordinal);
            Assert.Equal(1062, Assert.IsType<MySqlException>(error.InnerException).Number);
        }

        //The server answers "no row added" through LAST_INSERT_ID, which the insert itself sets for a
        //column it numbers. This one is no key, and the row is still reported as added.
        [Fact]
        public async Task A_row_added_is_reported_when_a_column_outside_the_key_is_numbered_by_the_server()
        {
            await Execute("DROP TABLE IF EXISTS `UpsNumbered`");
            await Execute("CREATE TABLE `UpsNumbered` (`Id` varchar(40) NOT NULL PRIMARY KEY, `Sequence` int NOT NULL AUTO_INCREMENT UNIQUE)");
            try
            {
                var table = Database.Table<UpsNumbered>();

                Assert.True(await table.InsertIfNotExists(new UpsNumbered { Id = "a" }, Cancel));
                Assert.False(await table.InsertIfNotExists(new UpsNumbered { Id = "a" }, Cancel));
                Assert.True(await table.InsertIfNotExists(new UpsNumbered { Id = "b" }, Cancel));
            }
            finally
            {
                await Execute("DROP TABLE IF EXISTS `UpsNumbered`");
            }
        }

        [Table("UpsNumbered")]
        private sealed class UpsNumbered
        {
            [Column(IsKey = true, KeySource = cl2j.Database.Keys.KeySource.Caller, Length = 40)]
            public string Id { get; set; } = string.Empty;
        }
    }
}
