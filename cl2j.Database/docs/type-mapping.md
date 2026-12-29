# Type mapping (SQL Server)

Eighteen types are exercised end to end, each as a plain, a `Required` and a nullable property, through
`Insert`, `BulkInsert`, `Query` by example and a `NULL` round trip (`TypeMatrixTests`, `TypeMappingTests`,
`TypeEdgeValueTests`, `WideValueTests`).

| C# type | SQL Server column | Keeps | Does not keep |
|---|---|---|---|
| `bool` | `bit` | | |
| `byte` | `tinyint` | 0 to 255 | |
| `short`, `int`, `long` | `smallint`, `int`, `bigint` | the full range of each | |
| `float` | `real` | its own digits | `NaN` and infinity are refused (SQL Server has neither) |
| `double` | `float` | every digit | `NaN` and infinity are refused |
| `decimal` | `decimal(Length, Decimals)` | up to 38 digits, `Length` is **required** | more decimals than `Decimals` are **rounded** by the server; more digits than `Length` are refused |
| `Guid` | `uniqueidentifier` | | |
| `string` | `varchar(Length)` / `varchar(max)` | an empty string and `null` stay apart | **characters outside the collation** (see below) |
| `byte[]` | `varbinary(Length)` / `varbinary(max)` | an empty array and `null` stay apart | |
| `DateTime` | `datetime2` | ticks, to the 100 ns of `datetime2(7)` | **`Kind`**: reads back `Unspecified` |
| `DateTimeOffset` | `datetimeoffset` | instant and offset, extreme offsets included | |
| `DateOnly` | `date` | | |
| `TimeOnly` | `time` | | |
| `TimeSpan` | `time` | up to just under 24 hours | a day or more, or a negative value, is **refused** (it throws; it is not truncated) |
| `char` | `char(1)` | | a character outside the collation (see below) |
| enum | `int`, `NOT NULL` | the numeric value, including a value that is not defined in the enum | |
| `Json = true` | `nvarchar(max)` (`nvarchar(Length)`) | see [JSON columns](json-columns.md); Unicode intact | |

Nullable value types (`int?`, `DateTime?`) are unwrapped: the column type is that of the underlying type, and
the column allows `NULL`. A non-nullable enum property is `NOT NULL`; `Kind?` gives a nullable `int`
column.

## Strings are `varchar`, not `nvarchar`

On SQL Server, `string` and `char` columns are non-Unicode. A character that the code page of the column collation
(Windows-1252 by default) does not hold is stored as `?` or a look-alike, **with no error**. French accents are held
by the default code page. Other alphabets, emoji and some accented letters are not: `ādmin` is stored as `admin`.

On a key, or on a column you [`match`](insert-update-delete.md#upsert-and-insertifnotexists) on, the value you
gave then no longer finds the row it wrote: `QueryKey` returns null. A second `Upsert` or `InsertIfNotExists` of the
same value throws a duplicate key error when a unique index covers the column, and adds another row when none does.

**The rule: a key or a `match` column whose values come from people is declared `TypeName = "nvarchar(n)"`.** A code
or an identifier in ASCII stays `varchar`. An accented value that the code page holds is found on a `varchar` key,
but the [column is converted and its index can be scanned](edge-cases.md#querying).

Declare a Unicode column so:

<!-- compiled: TypeMapping1 -->
```cs
[Table("Person")]
public class Person
{
    public int Id { get; set; }

    [Column(Name = "Name", TypeName = "nvarchar(100)")]
    public string Name { get; set; } = null!;

    [Column(Name = "Initial", TypeName = "nchar(1)")]
    public char Initial { get; set; }
}
```

Parameters follow the column: with `TypeName = "nvarchar(...)"` the value is sent as `nvarchar`, so nothing
is lost on the way in. See [Parameters and the plan cache](parameters-and-plan-cache.md).

## `TypeName` overrides everything

`[Column(TypeName = "...")]` is used as the SQL type verbatim (`"money"`, `"nvarchar(max)"`,
`"datetime"`). The library does not parse it, apart from the string and date rules in
[Parameters and the plan cache](parameters-and-plan-cache.md). It wins over a type handler and a type
mapper. Any C# type with no mapping must use it, or have a [type handler](#types-of-your-own):

```
No column type for 'X' on 'Y'. Declare one with [Column(TypeName = "...")], or register a handler for the type with AddTypeHandler.
```

## Types of your own

A property of a type that is not in the table above, such as `Email` or `OrderId`, can be stored through
a [type handler](type-handlers.md): the column, its parameters and its reads are those of the handler's
stored type. A handler can also be registered for a type of the table above, to
[replace how it is stored](extending.md#replace-how-a-built-in-type-is-stored) on one database, and
[Extending cl2j.Database](extending.md) lists the other ways to change the mapping. The tables above
are what the mapper of each provider answers: a database can
[extend](extending.md#extend-the-type-mapping) or [replace](extending.md#replace-the-type-mapping) it
with `UseTypeMapper`.

## Reading tables the library did not create

The generated reader uses typed getters, so **the column type has to be the property's own type**. Only the
combinations below are covered by tests (`TypeKeyAndForeignTableTests`):

| Column | Property | |
|---|---|---|
| `nvarchar` | `string` | reads, Unicode intact |
| `datetime`, `smalldatetime`, `datetime2` | `DateTime` | reads |
| `money`, `numeric` | `decimal` | reads |
| `bit` | `bool` / `bool?` | reads; a `NULL` bit gives `null` |
| `int` | enum | reads |
| `tinyint` | `int` or an enum | **throws `InvalidCastException`** |
| a narrower integer | a wider integer | **does not widen**: throws |

Choose the property type to match the column (`byte` for `tinyint`, `short` for `smallint`), or `CAST` in
the `SELECT`.

## Null handling on read

- A `Required` property reads a `NULL` as an error (`SqlNullValueException`).
- An optional property maps `NULL` to the type default: `0`, `false`, `null` (`int?` and reference types keep
  `null`).
- `Required = false` on an `int` therefore cannot tell `NULL` from `0` when you read it back; use `int?`.
