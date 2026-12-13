# cl2j.Database 7.0, phase 4 (conventions) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Rules that apply to every class of one database, so that a model with a consistent naming scheme or key rule needs no attribute and no `Entity<T>` per class. `CustomerId` maps to `customer_id`, a property named `Code` can be every table's key, and a string column gets a length, with no change for a database that sets no convention.

**Architecture:** Conventions are one more source of the `TableDescriptor`, read in `TableDescriptorFactory.InternalCreate` after per-class code and attributes. They are recorded per database at registration, like `Entity<T>`, and reach the command builder of that database through `WithMapping`. A name a convention gives behaves everywhere exactly as the same name given by `[Column(Name)]` or `[Table]` would: statements, parameters, reads, bulk insert, DDL. A descriptor whose column names a convention changed reads through the run-time reader, like a type configured in code.

**Tech Stack:** .NET 10, xUnit v3, the shared integration suite on SQL Server, MySQL and PostgreSQL in containers.

**Spec:** `docs/superpowers/specs/2026-12-10-database-7-design.md`, section 6.5 (phase 4 of section 8).

**Issues:** #157 (Task 1, naming), #214 (Task 2, key and string length). Tasks 3 and 4 cover both.

## Global Constraints

- English everywhere. No application or customer name in code, comments, commits or PRs. No comparison with other libraries in public text.
- Purely additive. The only allowed edit to an existing test is regenerating `PublicApi/*.api.txt` (this phase only adds lines). Changing or removing any other existing assertion is not allowed: stop and report to the orchestrator.
- A database with no convention behaves exactly as today, and its types keep the generated reader. The read path of a type no convention changes must not gain any work per call (the decision is made once, when the descriptor is built).
- Test first, red seen and reported; 100% of changed lines covered; coverage floors stay at 100%.
- Builds and tests in WSL; exit 134 "Internal CLR error" is not a verdict, check `Passed!` per project. Never disable Smart App Control. Use the Microsoft coverage collector.
- Performance notes (spec section 3): where two ways differ, the docs say so with what proves it. No figure that was not measured; the run-time reader cost may be cited from the 6.7.0 measurements the spec quotes.
- One PR into `release/7.0.0` for the whole phase, `Refs #157, #214` in the PR body.

## Decisions taken for this phase (spec section 9 left them to the builder)

1. **Entry point.** `public static IDatabaseBuilder Conventions(this IDatabaseBuilder builder, Action<ConventionsBuilder> configure)` in `DatabaseExtensions`, beside `Entity<T>`, per database (default or named). Several calls for one database add up; the last one wins for a setting. A null argument throws `ArgumentNullException`.
2. **`public sealed class ConventionsBuilder`** (namespace `cl2j.Database.Configuration`, internal constructor), each method returning the builder:
   - `TableName(Func<Type, string> name)`: the table of a type that neither `MapTable`, `Entity<T>().Table` nor a `[Table]` with a name names. The schema is what it is today (none).
   - `ColumnName(Func<PropertyInfo, string> name)`: the column of a property that neither `Entity<T>().Column(...).Name` nor `[Column(Name)]` names.
   - `Key(Func<PropertyInfo, bool> isKey)`: replaces the built-in `Id` rule on this database. Used only when neither code nor attributes declare a key for the type. The mapped properties it matches make the key, a composite one when several, in declaration order; each gets the default source of its type, as a key found by the `Id` rule does.
   - `DefaultStringLength(int length)`: the length of a column stored as a `string`, not JSON, with no `TypeName`, that declares no length (0). It then behaves exactly as `[Column(Length = n)]` would (DDL, and parameters if a provider sizes them from the length). `length` below 1 throws `ArgumentOutOfRangeException`.
3. **`public static class NamingConventions`** with `public static string SnakeCase(string name)`: `CustomerId` → `customer_id`, `HTTPServer` → `http_server`, `Address2Line` → `address2_line`, `Id` → `id`, `already_snake` unchanged. An underscore goes before an upper-case letter that follows a lower-case letter or a digit, or that follows an upper-case letter and precedes a lower-case one; the result is lower-cased with the invariant culture. Table-driven tests pin each case. Usage: `c.ColumnName(p => NamingConventions.SnakeCase(p.Name)).TableName(t => NamingConventions.SnakeCase(t.Name))`.
4. **Precedence, most specific wins:** per-class code (and `MapTable`), then attributes, then conventions, then defaults. A convention never replaces a name, key or length given explicitly.
5. **The built-in `Id` rule compares the name before any convention** (the code's name, else the attribute's, else the property's), so a naming convention that makes `Id` into `id` does not drop the key. On a database with a `Key` convention the `Id` rule does not apply.
6. **Reads.** A descriptor where a convention changed at least one column name reads through the run-time reader (the `IsConfiguredInCode` path of `DbReaderExtensions.GetRowReader`, or a flag beside it). A convention that changed only the table name, the key or a length leaves the generated reader in use: they do not change what a read maps.
7. **Foreign keys.** The table a convention names is the type's own table on that database (`DeclaredName` is that name), so a `[ForeignKey]` is not renamed there. The table, column and constraint names a `[ForeignKey]` gives are written as given: a convention does not touch them.
8. **Errors.** A convention that returns null or a blank name, or throws, gives a `DatabaseException` naming the type (and the property for a column), with the convention's exception as inner exception. Types configured with `Entity<T>` are checked at host start by the existing `EntityModelValidator`; other types fail when their descriptor is first built. The docs say so.

## Review Focus

1. Equivalence: any place that still reads `property.Name`, `GetColumnName()` or `GetTableMetaData()` directly instead of the descriptor, so a convention name is missed (raw SQL reads into `T`, bulk insert mappings, `RETURNING`/identity read-back, `BuildSelectStatement` with a `WHERE` fragment, parameter names).
2. Precedence: a convention that overrides an explicit name, key or length.
3. The generated reader: used for a type whose column names a convention changed (wrong column read), or dropped for a type no convention changed (a silent slowdown).
4. Isolation: a convention of one named database leaking into another, or into the default one (descriptors are cached per `(Type, formatter)`, and a builder instance cannot serve two databases since phase 3).
5. `SnakeCase` edge cases: acronyms, digits, leading upper-case, single letter, an empty string (throws or returns empty: decide, document, test).

---

### Task 1: Naming conventions (#157)

**Files:**
- Create: `cl2j.Database/cl2j.Database/Configuration/ConventionsBuilder.cs`, `Configuration/Conventions.cs` (internal record of what was set), `Configuration/NamingConventions.cs`
- Modify: `DatabaseExtensions.cs` (`Conventions`, registration, `WithMapping`), `RelationalCommandBuilder.cs` (holds the conventions of its database), `Descriptors/TableDescriptorFactory.cs`, `Descriptors/DescriptorsHelpers.cs` (`Id` rule on the name before conventions), `Helpers/DbReaderExtensions.cs` if the reader flag changes
- Test: `cl2j.Database.Tests/ConventionsTests.cs`, `cl2j.Database.Tests/NamingConventionsTests.cs`, `PublicApi/cl2j.Database.api.txt`

**Steps:**
- [ ] Red, unit: `NamingConventions.SnakeCase` table of cases (decision 3 and review focus 5).
- [ ] Red, unit: a descriptor built on a database with `TableName` and `ColumnName` conventions has the converted names (`Name`, `NameFormatted`, parameter names); a `[Table]` name, a `[Column(Name)]`, an `Entity<T>` `Name`/`Table` and a `MapTable` each win over the convention; the default database and a second named database without conventions are unchanged.
- [ ] Red, unit: `Id` stays the key under a snake_case convention; the run-time reader is chosen when a column name changed and the generated one when only the table name changed (assert through `DbRowReader<T>.IsGenerated`).
- [ ] Red, unit: decision 8, a convention returning null, blank, or throwing, for a table and for a column; an `Entity<T>` type with a failing convention stops the host at start (`OptionsValidationException`).
- [ ] Implement. Regenerate the API inventory and check the diff only adds the new members.
- [ ] Commit: `feat(database): table and column naming conventions per database`.

### Task 2: Key and string length conventions (#214)

**Files:**
- Modify: `ConventionsBuilder.cs`, `Conventions.cs`, `TableDescriptorFactory.cs`, `DescriptorsHelpers.cs` (`GetKeys` takes the key rule)
- Test: `cl2j.Database.Tests/ConventionsTests.cs`, `PublicApi/cl2j.Database.api.txt`

**Steps:**
- [ ] Red, unit: `Key(p => p.Name == "Code")` makes `Code` the key of a type without key declarations, and its source is the default of its type; two matches make a composite key in declaration order; a key declared by an attribute or in code wins and the convention is not consulted; an ignored property is never matched; with the convention set, a property named `Id` is not a key unless the convention matches it.
- [ ] Red, unit: `DefaultStringLength(80)` gives a string column with no length a length of 80 in the descriptor and in the `CREATE TABLE` of each provider; an explicit `Length`, a `TypeName`, a JSON column and a non-string column are untouched; a type handler storing a string gets it, one storing another type does not; `0` and negative throw.
- [ ] Implement. Regenerate the API inventory.
- [ ] Commit: `feat(database): key and string length conventions per database`.

### Task 3: Shared integration suite on the three providers

**Files:**
- Create: `cl2j.Database.IntegrationTests.Shared/ConventionsTestsBase.cs` and one binding class per provider (SQL Server, MySQL, PostgreSQL)

**Steps:**
- [ ] Red, per provider, on a database registered with snake_case table and column names, a `Key` convention and a default string length, using entities with no cl2j attribute: `CREATE TABLE`, then insert (key read back for a server key), get by key, update, delete, list, `BuildSelectStatement` with a `WHERE` fragment, bulk insert, and a raw SQL query on a session reading the snake_case columns into `T`. Check the stored names through the provider's catalog (`INFORMATION_SCHEMA.COLUMNS`), not only through the library.
- [ ] Red, per provider: the same entity type on the default database (no convention) and on a named database (snake_case) in one host, each reading and writing its own table.
- [ ] Red, per provider: equivalence, a type named by conventions and a twin named by attributes produce the same SQL and read the same rows.
- [ ] Make them pass. Whatever fails here points at review focus 1: fix it in the library and add the unit test that pins it.
- [ ] Commit: `test(database): conventions on the three providers`.

### Task 4: Documentation

**Files:**
- Modify: `docs/extending.md` (or the `cl2j.Database/docs` page where `Entity<T>` is documented: one section, linked from the other), `cl2j.Database/README.md`, the `DocumentationSamplesTests` of a provider integration project

**Steps:**
- [ ] A "Conventions" section: the four rules, `NamingConventions.SnakeCase`, the precedence, the `Id` rule, foreign keys (decision 7), when errors surface (decision 8), and the performance note: a type whose column names a convention changes reads through the run-time reader, with the cost the spec quotes from the 6.7.0 measurements; a convention that changes only table names, keys or lengths costs nothing per read.
- [ ] Every example is compiled and run by a `DocumentationSamplesTests` test.
- [ ] README: one line and a link.
- [ ] Commit: `docs(database): conventions`.

### Finish

- [ ] WSL: every test project `Passed!`, CI-style build with 0 warnings, coverage floors at 100%.
- [ ] Open the PR into `release/7.0.0` with `Refs #157, #214`, the red runs seen before each fix, the API inventory diff, and anything decided beyond this plan. Move #157 and #214 to In Progress. Do not merge.
