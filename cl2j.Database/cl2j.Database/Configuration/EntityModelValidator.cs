using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using cl2j.Database.Exceptions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace cl2j.Database.Configuration
{
    /// <summary>
    ///     Checks the model <c>Entity&lt;T&gt;</c> describes on one database, with the validation of its
    ///     <see cref="DatabaseOptions"/>: the registration of the database asks for that validation on
    ///     start, so an invalid model stops the host there, beside an invalid option, rather than on
    ///     the first query. Creating the command builder of the database builds the descriptor of
    ///     every configured type, which is the check.
    /// </summary>
    /// <param name="database">The name of the database; <c>null</c> for the default one.</param>
    /// <param name="services">The container of the database.</param>
    internal sealed class EntityModelValidator(string? database, IServiceProvider services) : IValidateOptions<DatabaseOptions>
    {
        public ValidateOptionsResult Validate(string? name, DatabaseOptions options)
        {
            if (!string.Equals(name ?? Options.DefaultName, database ?? Options.DefaultName, StringComparison.Ordinal))
                return ValidateOptionsResult.Skip;

            try
            {
                _ = database is null
                    ? services.GetRequiredService<ICommandBuilder>()
                    : services.GetRequiredKeyedService<ICommandBuilder>(database);
                return ValidateOptionsResult.Success;
            }
            //An invalid model, and a table named both by MapTable and in code.
            catch (Exception exception) when (exception is DatabaseException or InvalidOperationException)
            {
                return ValidateOptionsResult.Fail(exception.Message);
            }
        }
    }
}
