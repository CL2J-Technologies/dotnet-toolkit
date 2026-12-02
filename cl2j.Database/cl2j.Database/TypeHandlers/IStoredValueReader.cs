using System.Data.Common;

namespace cl2j.Database.TypeHandlers
{
    /// <summary>
    ///     What a handler of <typeparamref name="T"/> offers a row reader, which knows the type of the
    ///     property but not the type it is stored as. The stored value is read without being boxed.
    /// </summary>
    internal interface IStoredValueReader<T>
    {
        T ReadStored(DbDataReader reader, int ordinal);
    }
}
