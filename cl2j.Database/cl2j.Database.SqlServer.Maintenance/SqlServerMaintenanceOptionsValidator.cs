using Microsoft.Extensions.Options;

namespace cl2j.Database.SqlServer.Maintenance
{
    //One validator per registration: the options type is shared by every maintenance of the
    //container, and each name checks only its own. No message holds a value of a string option.
    internal sealed class SqlServerMaintenanceOptionsValidator(string name) : IValidateOptions<SqlServerMaintenanceOptions>
    {
        //Timers, LOCK_TIMEOUT and MAX_DURATION stop a little above this.
        private static readonly TimeSpan Longest = TimeSpan.FromDays(24);

        public ValidateOptionsResult Validate(string? optionsName, SqlServerMaintenanceOptions options)
        {
            if (!string.Equals(optionsName ?? Options.DefaultName, name, StringComparison.Ordinal))
                return ValidateOptionsResult.Skip;

            var label = name.Length == 0 ? nameof(SqlServerMaintenanceOptions) : $"{nameof(SqlServerMaintenanceOptions)} '{name}'";
            var failures = new List<string>();

            void Require(bool valid, string property, string rule)
            {
                if (!valid)
                    failures.Add($"{label}: {property} {rule}.");
            }

            void Positive(long value, string property) => Require(value > 0, property, "must be above zero");

            void Percentage(int value, string property) => Require(value is >= 1 and <= 100, property, "must be a percentage from 1 to 100");

            Require(!string.IsNullOrWhiteSpace(options.ConnectionString), nameof(options.ConnectionString), "is required");
            Require(options.TimeBudget > TimeSpan.Zero && options.TimeBudget <= Longest, nameof(options.TimeBudget), "must be above zero and at most 24 days");
            Positive(options.StatisticsMinModifications, nameof(options.StatisticsMinModifications));
            Percentage(options.StatisticsMinModifiedPercent, nameof(options.StatisticsMinModifiedPercent));
            Positive(options.StatisticsFullScanMaxSizeMB, nameof(options.StatisticsFullScanMaxSizeMB));
            Positive(options.IndexMinPages, nameof(options.IndexMinPages));
            Percentage(options.IndexMinFullnessPercent, nameof(options.IndexMinFullnessPercent));
            Percentage(options.IndexFillFactor, nameof(options.IndexFillFactor));
            Require(options.IndexMinFullnessPercent < options.IndexFillFactor, nameof(options.IndexMinFullnessPercent),
                $"must be below {nameof(options.IndexFillFactor)}, or a rebuilt index is due again");
            Positive(options.IndexMaxSizeMB, nameof(options.IndexMaxSizeMB));
            Positive(options.IndexRebuildMBPerMinute, nameof(options.IndexRebuildMBPerMinute));
            Require(options.IndexLockWait >= TimeSpan.Zero && options.IndexLockWait <= Longest, nameof(options.IndexLockWait), "must be from zero to 24 days");

            return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
        }
    }
}
