using cl2j.Database.Databases;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     <c>Update</c>, <c>Delete</c> and <c>DeleteKey</c> of a table return the number of rows the
    ///     server reports it affected, as an <c>int</c>, like <c>IDatabase.Execute</c> and the session's.
    /// </summary>
    public class TableRowCountTests
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        private static Parcel NewParcel() => new() { Id = 3, Label = "a" };

        public static TheoryData<string, bool> Cases()
        {
            var cases = new TheoryData<string, bool>();
            foreach (var operation in new[] { "Update", "Delete", "DeleteKey" })
                foreach (var onSession in new[] { false, true })
                    cases.Add(operation, onSession);
            return cases;
        }

        [Theory]
        [MemberData(nameof(Cases))]
        public async Task The_row_count_of_the_server_is_returned(string operation, bool onSession)
        {
            var database = new RecordingDatabase(new TestProviderCommandBuilder()) { Configure = c => c.RowsAffected = 7 };
            await using var session = database.Use(database.Open());
            var table = onSession ? session.Table<Parcel>() : database.Table<Parcel>();

            int affected = operation switch
            {
                "Update" => await table.Update(NewParcel(), Token),
                "Delete" => await table.Delete(NewParcel(), Token),
                _ => await table.DeleteKey(3, Token),
            };

            Assert.Equal(7, affected);
        }
    }
}
