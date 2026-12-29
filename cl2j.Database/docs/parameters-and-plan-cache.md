# Parameters and the plan cache

Every value goes to SQL Server as a **parameter**; none is ever concatenated into the statement text
(`NoInlinedValuesTests`). That is what protects you from SQL injection.

How a parameter is **declared** matters as well. `SqlClient` infers a type and a length from each value, and
a different length produces a different parameter signature, which means another cached plan. The library
declares parameters from the entity's column instead of from the value, so the plan cache stays small and the
index stays usable.

| Value | Declared as | Why |
|---|---|---|
| `string` | `nvarchar(4000)`, or `nvarchar(max)` above 4000 characters | One signature whatever the length. |
| `string` of ASCII characters bound to a **key** column (a key of any source), in the statements the library builds from an entity | `varchar(8000)`, or `varchar(max)` above 8000 characters | An `nvarchar` parameter against a `varchar` key column converts the column and defeats the index (the plan shows `CONVERT_IMPLICIT` on the column, which `ParameterTypingPlanTests` checks; the query scans instead of seeking, so its cost grows with the table). Not applied when the column's `TypeName` is `nvarchar`/`nchar`/`ntext`, nor to a string that holds a character outside ASCII, which stays `nvarchar`. |
| `string` of ASCII characters compared by a filter of a table view with a column declared `varchar`, `char` or `text` (by `TypeName`, the type handler or the type mapper), key or not | `varchar(8000)`, or `varchar(max)` above 8000 characters | The same index problem. **Filters only**: an `Insert` or `Update` of a column that is no key stays `nvarchar`, so nothing stored is lost. Not applied when the declaration names a `COLLATE`. |
| `DateTime` | `datetime2` | The default `datetime` loses precision and range. Not applied when `TypeName` names another type. |
| `decimal` of scale 18 or less and magnitude below 10^10 | `decimal(38,18)` | One signature for every amount. Any other value keeps the provider's own declaration, so it is never truncated. |
| a `null` | the type of the property | A bare `NULL` has no type, so a null would otherwise get its own plan. |

Proven by `ParameterDeclarationPlanTests`, `ParameterTypingPlanTests`, `ParameterDeclarationTests`,
`ParameterDeclarationNullTests` and `ParameterTypingTests`: the first two count the distinct plans the server
actually caches. What a value reaches is tested on the three servers by `KeyCharacterTestsBase`.

## Effect on your code

- Nothing to configure; this is the default behaviour.
- A raw `Query<T>(sql, new { ... })` gets the same declarations from the **property types** of the anonymous
  object: a `string` is `nvarchar`, a `DateTime` is `datetime2`.

## Lists of keys

`QueryKeys` writes one parameter per key, so each number of keys would be another statement, with a plan of its own.
On SQL Server, since 7.1, the library rounds the list up by repeating its last key, which changes no row:

| Keys asked for | Parameters sent |
|---|---|
| 1 to 16 | the same number |
| 17 to 2,000 | rounded up to one of eight lengths between a power of two and the next: 18, 20 … 32, 36, 40 … 64, 72 … |

That is at most 72 statements for a table, and at most an eighth more parameters than keys. The number never goes
above `MaxKeysPerStatement`, and longer lists are cut in several statements as before.

The first call for a number of keys no longer compiles a plan when another number of the same step already did. A call
that reuses a plan may cost a little more when it was rounded up, so an application that always asks for the same number
of keys gains nothing.

PostgreSQL and MySQL send the keys as given: rounding gained nothing there when measured.
`QueryKeysPlanTests` counts the plans the server keeps.

## Filters, raw SQL and `varchar` columns

A filter of a table view (`Table<T>().Query(new { ... })`, `QuerySingle`, `QueryStream`, `Exists`) binds each
value as the column of `T` it names. A `string` of ASCII characters is sent as `varchar` when that column is a key that
is not declared Unicode, or is declared `varchar`, `char` or `text`. The keys of `QueryKey`, `QueryKeys`, `DeleteKey`,
`Update` and `Delete` are sent as `varchar` in the same way. A column that is no key and has no `TypeName` is compared
with an `nvarchar` parameter, although SQL Server creates a `string` property as `varchar`: declare its `TypeName` to have its filters
seek an index.

Values **written** follow a narrower rule: `Insert` and `Update` send a column that is no key as `nvarchar`, even one
declared `varchar`, and the server converts it. A column can have a collation the class does not name (a UTF-8 one, or
another code page), while a `varchar` parameter is encoded in the code page of the database: what that page does not
hold would be stored as `?`.

**Since 7.1, a value outside ASCII is sent as `nvarchar`**, for a key as for a filter. A `varchar` parameter holds only what the
code page of the database does, which the library does not know; every code page holds ASCII. The server then compares
the value whole, by converting the column: with the collation of the SQL Server the tests run on
(`SQL_Latin1_General_CP1_CI_AS`), that lookup scans the index instead of seeking it
(`A_key_lookup_outside_ascii_converts_the_column_and_scans`). A key or a filtered column whose values are often accented
is better declared `nvarchar`, which is sought for every value. In `QueryKeys`, each key is typed by its own value.

Raw SQL is **not** bound from a column: nothing says which column a parameter of your own statement is compared with,
and the same name may refer to an `nvarchar` one. A `string` is sent as `nvarchar`, so you decide, in SQL, by casting
to the column's own type and length, or in the parameter, by sending an [`AnsiString`](queries.md#ansistring-a-varchar-parameter).

On SQL Server, comparing a `varchar` column with an `nvarchar` parameter converts the column, so the index seek
becomes a scan. It is invisible on small tables; on a million-row table a single-row lookup measured about 34,000
logical reads instead of 3.

<!-- compiled: ParametersAndPlanCache0 -->
```csharp
[Table("Customer")]
public class Customer
{
    [Column(Name = "Id", IsKey = true, Length = 36)]
    public string Id { get; set; } = null!;

    [Column(Name = "Name", Length = 100)]
    public string Name { get; set; } = string.Empty;
}
```

<!-- compiled: ParametersAndPlanCache1 -->
```csharp
await database.Table<Customer>().CreateTableIfRequired();
var id = "c-1";

// nvarchar parameter against a varchar(36) key: the index is not used
var slow = await database.QuerySingle<Customer>("SELECT * FROM [Customer] WHERE [Id] = @id", new { id });

// the cast makes the parameter varchar: index seek
var fast = await database.QuerySingle<Customer>(
    "SELECT * FROM [Customer] WHERE [Id] = CAST(@id AS varchar(36))", new { id });

// no cast needed: the key column is known
var customer = await database.Table<Customer>().QueryKey(id);
```

Explained in [#43](https://github.com/CL2J-Technologies/dotnet-toolkit/issues/43). Alternatively, declare the key
column `nvarchar` with `TypeName`.
