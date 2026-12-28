using cl2j.Database.CommandBuilders;
using Microsoft.Extensions.Logging;

namespace cl2j.Database.Databases
{
    /// <summary>
    ///     The configuration of one database: the command builder, the options and the logger it was
    ///     built with, which its operations, its table views and its sessions run with.
    /// </summary>
    internal sealed record DatabaseContext(ICommandBuilder CommandBuilder, DatabaseOptions Options, ILogger Logger);
}
