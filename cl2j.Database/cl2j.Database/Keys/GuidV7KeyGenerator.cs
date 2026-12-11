using cl2j.Database.Descriptors;

namespace cl2j.Database.Keys
{
    /// <summary>
    ///     Version 7 Guids (<see cref="Guid.CreateVersion7()"/>): their first bytes are the time they
    ///     were made, to the millisecond.
    ///
    ///     <para>
    ///     PostgreSQL (<c>uuid</c>) and MySQL (<c>char(36)</c>) sort them in that order, so rows
    ///     inserted one after the other land next to each other in the primary key's index. SQL Server
    ///     does not: it sorts a <c>uniqueidentifier</c> by its last bytes, the random part, so these
    ///     keys fragment a clustered primary key there as random Guids do. For a clustered key on SQL
    ///     Server, prefer an <c>int</c> or <c>long</c> identity, or a Guid the server supplies from a
    ///     sequential default.
    ///     </para>
    /// </summary>
    public sealed class GuidV7KeyGenerator : KeyGenerator<Guid>
    {
        /// <inheritdoc/>
        public override Guid NewKey(ColumnDescriptor column) => Guid.CreateVersion7();
    }
}
