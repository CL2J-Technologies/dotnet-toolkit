using cl2j.Database.Descriptors;
using cl2j.Database.Keys;

namespace cl2j.Database
{
    /// <summary>
    ///     A key generator of the tests, named on <c>[Column(KeyGenerator = typeof(...))]</c>: the
    ///     prefix and 32 hexadecimal digits, which is what an entity declared with a prefix gets.
    /// </summary>
    public abstract class PrefixedTestKeys(string prefix) : KeyGenerator<string>
    {
        private readonly PrefixedStringKeyGenerator generator = new(prefix);

        /// <inheritdoc/>
        public override string NewKey(ColumnDescriptor column) => generator.NewKey(column);
    }

    /// <summary>A string key of 32 hexadecimal digits, without a prefix.</summary>
    public sealed class StringKeys() : PrefixedTestKeys(string.Empty);

    /// <summary>Keys that start with <c>a-</c>.</summary>
    public sealed class DashKeys() : PrefixedTestKeys("a-");

    /// <summary>Keys that start with <c>tkt_</c>.</summary>
    public sealed class TktKeys() : PrefixedTestKeys("tkt_");

    /// <summary>Keys that start with <c>ord_</c>.</summary>
    public sealed class OrdKeys() : PrefixedTestKeys("ord_");

    /// <summary>Keys that start with <c>prf_</c>.</summary>
    public sealed class PrfKeys() : PrefixedTestKeys("prf_");

    /// <summary>Keys that start with <c>inv_</c>.</summary>
    public sealed class InvKeys() : PrefixedTestKeys("inv_");

    /// <summary>Keys that start with <c>par_</c>.</summary>
    public sealed class ParKeys() : PrefixedTestKeys("par_");

    /// <summary>Keys that start with <c>chd_</c>.</summary>
    public sealed class ChdKeys() : PrefixedTestKeys("chd_");

    /// <summary>Keys that start with <c>gkb_</c>.</summary>
    public sealed class GkbKeys() : PrefixedTestKeys("gkb_");

    /// <summary>Keys that start with <c>sg_</c>.</summary>
    public sealed class SgKeys() : PrefixedTestKeys("sg_");

    /// <summary>Keys that start with <c>tg_</c>.</summary>
    public sealed class TgKeys() : PrefixedTestKeys("tg_");

    /// <summary>Keys that start with <c>fac_</c>.</summary>
    public sealed class FacKeys() : PrefixedTestKeys("fac_");

    /// <summary>Keys that start with <c>ksg_</c>.</summary>
    public sealed class KsGeneratedKeys() : PrefixedTestKeys("ksg_");

    /// <summary>Keys that start with <c>ksc_</c>.</summary>
    public sealed class KsCallerKeys() : PrefixedTestKeys("ksc_");

    /// <summary>The key <c>g1</c>, always, for a test that needs to know the value.</summary>
    public sealed class FixedKeys : KeyGenerator<string>
    {
        /// <inheritdoc/>
        public override string NewKey(ColumnDescriptor column) => "g1";
    }
}
