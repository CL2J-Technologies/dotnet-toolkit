using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace cl2j.Database.Databases
{
    /// <summary>
    ///     Checks one registered configuration of <see cref="DatabaseOptions"/>. It runs when the
    ///     host starts (the registration asks for validation on start), so a missing or invalid
    ///     value stops the application there rather than at the first query.
    /// </summary>
    /// <param name="name">
    ///     The name of the configuration this validator is for. Options of any other name are
    ///     skipped: <see cref="DatabaseOptions"/> is shared by every database in the container, and
    ///     each registration validates only its own.
    /// </param>
    internal sealed class DatabaseOptionsValidator(string name) : IValidateOptions<DatabaseOptions>
    {
        public ValidateOptionsResult Validate(string? optionsName, DatabaseOptions options)
        {
            if (!string.Equals(optionsName ?? Options.DefaultName, name, StringComparison.Ordinal))
                return ValidateOptionsResult.Skip;

            var label = name.Length == 0 ? nameof(DatabaseOptions) : $"{nameof(DatabaseOptions)} '{name}'";
            var failures = new List<string>();

            if (string.IsNullOrWhiteSpace(options.ConnectionString))
                failures.Add($"{label}: {nameof(DatabaseOptions.ConnectionString)} is required.");

            if (!Enum.IsDefined(options.TraceLevel))
                failures.Add($"{label}: {nameof(DatabaseOptions.TraceLevel)} '{(int)options.TraceLevel}' is not a {nameof(LogLevel)}.");

            if (!Enum.IsDefined(options.ExceptionLevel))
                failures.Add($"{label}: {nameof(DatabaseOptions.ExceptionLevel)} '{(int)options.ExceptionLevel}' is not a {nameof(LogLevel)}.");

            if (options.BulkInsertTimeout is { } timeout && timeout < TimeSpan.Zero)
                failures.Add($"{label}: {nameof(DatabaseOptions.BulkInsertTimeout)} must not be negative.");

            return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
        }
    }
}
