using cl2j.Database.Databases;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     One of the tables a test class creates and drops as a group: the table operations of its
    ///     type, so that a list of tables can be walked.
    /// </summary>
    public abstract class TestTable
    {
        public static TestTable Of<T>() => new Typed<T>();

        /// <summary>The type the table is described by.</summary>
        public abstract Type RowType { get; }

        public abstract Task Create(IDatabaseSession session, CancellationToken cancellationToken);

        public abstract Task DropIfExists(IDatabaseSession session, CancellationToken cancellationToken);

        private sealed class Typed<T> : TestTable
        {
            public override Type RowType => typeof(T);

            public override Task Create(IDatabaseSession session, CancellationToken cancellationToken)
                => session.Table<T>().CreateTable(cancellationToken);

            public override Task DropIfExists(IDatabaseSession session, CancellationToken cancellationToken)
                => session.Table<T>().DropTableIfExists(cancellationToken);
        }
    }
}
