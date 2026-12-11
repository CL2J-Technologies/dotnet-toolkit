using cl2j.Database.Descriptors;

namespace cl2j.Database.Keys
{
    /// <summary>
    ///     Version 7 Guids (<see cref="Guid.CreateVersion7()"/>): ordered by the time they were made,
    ///     so rows inserted one after the other land next to each other in the primary key's index.
    /// </summary>
    public sealed class GuidV7KeyGenerator : KeyGenerator<Guid>
    {
        /// <inheritdoc/>
        public override Guid NewKey(ColumnDescriptor column) => Guid.CreateVersion7();
    }
}
