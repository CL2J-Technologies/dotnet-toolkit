using cl2j.Database.DataAnnotations;
using Xunit;
using cl2j.Database.Keys;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     Defects that are filed and not fixed here, and that reach a server. Each test states
    ///     the behaviour the issue asks for and is skipped until the issue is closed; remove the
    ///     <c>Skip</c> with the fix.
    ///
    ///     <para>
    ///     No hooks: the <c>DateOnly</c> test asks for the same value back on every provider.
    ///     </para>
    /// </summary>
    public abstract class KnownDefectTestsBase(IDatabaseFixture fixture)
    {
        [Fact]
        public async Task A_DateOnly_survives_the_write_read_cycle()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<DateOnlyRow>().DropTableIfExists(CancellationToken.None);
            await session.Table<DateOnlyRow>().CreateTable();
            try
            {
                var id = await session.Table<DateOnlyRow>().NewKey();
                await session.Table<DateOnlyRow>().Insert(new DateOnlyRow { Id = id, Day = new DateOnly(2026, 9, 27) });

                //The insert succeeds, and an empty table would hide the failure below: it takes a
                //row coming back to throw.
                var read = await session.Table<DateOnlyRow>().QueryKey(id);

                Assert.Equal(new DateOnly(2026, 9, 27), read!.Day);
            }
            finally
            {
                await session.Table<DateOnlyRow>().DropTableIfExists(CancellationToken.None);
            }
        }

    }

    /// <summary>
    ///     A <see cref="DateOnly"/> mapped to a <c>date</c> column. See issue #46.
    /// </summary>
    [Table("DateOnlyShapes")]
    public sealed class DateOnlyRow
    {
        [Column(Name = "Id", IsKey = true, KeySource = KeySource.Caller, Length = 50, KeyGenerator = typeof(StringKeys))]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "Day")]
        public DateOnly Day { get; set; }
    }
}
