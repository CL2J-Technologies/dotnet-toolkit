namespace cl2j.Database.Configuration
{
    //The conventions of one database, one registration per database that has any.
    internal sealed record ConventionsRegistration(string? Name, ModelConventions Conventions);
}
