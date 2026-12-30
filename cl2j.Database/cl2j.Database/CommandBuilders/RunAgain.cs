namespace cl2j.Database.CommandBuilders
{
    /// <summary>Whether an upsert the server ended, having written nothing, may be run again.</summary>
    internal enum RunAgain
    {
        /// <summary>The error reaches the caller.</summary>
        Never,

        /// <summary>A duplicate: the row may be there now, so one more run finds it, and no further one would.</summary>
        Once,

        /// <summary>A deadlock: the other call goes on, so another run can pass.</summary>
        Again
    }
}
