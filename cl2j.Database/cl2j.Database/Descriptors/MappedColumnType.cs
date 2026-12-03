using System.Runtime.ExceptionServices;
using cl2j.Database.TypeHandlers;

namespace cl2j.Database.Descriptors
{
    /// <summary>
    ///     The column type of a column whose database has a type mapper of its own: asked once, when
    ///     something first needs it, and kept, the failure included.
    /// </summary>
    internal sealed class MappedColumnType(TypeMapper mapper, ColumnDescriptor column)
    {
        private readonly Lock gate = new();
        private Answer? answer;
        private bool asking;

        /// <summary>
        ///     What the provider answered for the column when nobody declared it, noted while the
        ///     mapper is being asked: a mapper that hands it on has named nothing.
        /// </summary>
        public string? ProviderType { get; set; }

        /// <summary>The column type the mapper named; <c>null</c> when it named none or failed.</summary>
        public string? Named => Get().Named;

        /// <summary>What the mapper answered, for <c>CREATE TABLE</c>: its failure is thrown here.</summary>
        public string? ForCreateTable()
        {
            var known = Get();
            known.Failure?.Throw();
            return known.Type;
        }

        private Answer Get()
        {
            if (Volatile.Read(ref answer) is { } known)
                return known;

            lock (gate)
            {
                if (answer is not null)
                    return answer;
                //The mapper is asking for the declared type it is in the middle of answering.
                if (asking)
                    return Answer.None;

                asking = true;
                ProviderType = null;
                try
                {
                    var type = mapper.GetColumnType(column);
                    var named = string.IsNullOrEmpty(type) || type == ProviderType ? null : type;
                    answer = new Answer(type, named, null);
                }
                //Reading a declared type must not fail: only CREATE TABLE needs the column type, and
                //it is given the exception.
                catch (Exception ex)
                {
                    answer = new Answer(null, null, ExceptionDispatchInfo.Capture(ex));
                }
                finally
                {
                    asking = false;
                }

                return answer;
            }
        }

        private sealed record Answer(string? Type, string? Named, ExceptionDispatchInfo? Failure)
        {
            public static readonly Answer None = new(null, null, null);
        }
    }
}
