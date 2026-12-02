namespace cl2j.Database.TypeHandlers
{
    /// <summary>The handler <c>AddTypeHandler</c> builds from two functions.</summary>
    internal sealed class DelegateTypeHandler<T, TStored>(Func<T, TStored> toStored, Func<TStored, T> fromStored) : TypeHandler<T, TStored>
    {
        public override TStored ToStored(T value) => toStored(value);

        public override T FromStored(TStored value) => fromStored(value);
    }
}
