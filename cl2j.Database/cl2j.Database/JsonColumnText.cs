using System.Text.Encodings.Web;
using System.Text.Json;

namespace cl2j.Database
{
    /// <summary>
    ///     The JSON serialization the library stores a <c>Json</c> column with.
    /// </summary>
    internal static class JsonColumnText
    {
        //No DefaultIgnoreCondition: every property is written. WhenWritingDefault used to skip a
        //value equal to its type's default, so Count = 0 on a class whose initializer is 3 was
        //stored as {} and read back as 3, silently.
        internal static readonly JsonSerializerOptions JsonSerializeOptions = new()
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        internal static string ToJsonString<T>(T value)
        {
            return JsonSerializer.Serialize(value, JsonSerializeOptions);
        }
    }
}
