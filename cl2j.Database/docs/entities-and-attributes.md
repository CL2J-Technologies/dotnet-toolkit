# Entities and attributes

A table is a class. The library reads it with reflection once per database, and caches the
description.

<!-- compiled: EntitiesAndAttributes1 -->
```cs
using cl2j.Database.DataAnnotations;

[Table("Sample", Schema = "dbo")]
public class Sample
{
    [Column(IsKey = true)]
    public int Id { get; set; }

    [Column(Length = 100, Required = true)]
    public string Name { get; set; } = null!;

    [Column(Length = 500)]                           // optional: Required is false
    public string? Note { get; set; }

    [Column(Length = 18, Decimals = 2)]
    public decimal Price { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    [Column(Json = true)]                            // serialized to an nvarchar(max) column
    public List<string> Tags { get; set; } = [];

    [Ignore]
    public string DisplayName => Name.ToUpperInvariant();
}
```

## Attributes

| Attribute | Properties |
|---|---|
| `[Table(name)]` | `Name`, `Schema` of the default table; a view or `MapTable` can name [another](extending.md#another-table). Without the attribute the table name is the class name. The schema is optional; see [Schema](schema.md). |
| `[Column]` | `Name`, `TypeName`, `Length`, `Decimals`, `IsKey`, `KeySource`, `KeyGenerator`, `Required`, `Json`, `Default` |
| `[ForeignKey(name, referenceTable, referenceField, referenceSchema)]` | A constraint emitted by `CreateTable`. `referenceSchema` is optional. See [Schema](schema.md#foreign-keys). |
| `[Ignore]` | The property is not a column. |

`[Column]` properties:

| Property | Meaning |
|---|---|
| `Name` | The column name. Defaults to the property name. |
| `TypeName` | A raw provider type (`"nvarchar(100)"`, `"money"`, ...). It replaces the mapping. See [Type mapping](type-mapping.md). |
| `Length` | `string`: the `varchar` length (none means `max`). `byte[]`: the `varbinary` length. `decimal`: the precision, **required**. `Json`: a bound on the text column. |
| `Decimals` | The scale of a `decimal`. |
| `IsKey` | The column is a key, or a part of a composite key. See [Keys](keys.md#is-it-a-key). |
| `Required` | `NOT NULL` in the DDL, and a strict read: a `NULL` in a required column throws. |
| `Json` | The property is serialized as JSON text. See [JSON columns](json-columns.md). |
| `Default` | A raw SQL expression appended to the DDL as `DEFAULT <value>`. See [Edge cases](edge-cases.md#default-is-ddl-only). |
| `KeySource` | Who supplies the value of the key: `Server`, `Generator` or `Caller`. Setting it makes the column a key. See [Keys](keys.md#who-supplies-the-value). |
| `KeyGenerator` | The type of the key generator that makes the values of the key, of any type. Setting it makes the column a key. The type is made with its public parameterless constructor, once per database and generator type, and is never taken from the service provider: a generator that needs services is named in code, with `Entity<T>().Key(...).Generated<TGenerator>()`. See [Key generators](keys.md#key-generators). |

The table, the keys and the column settings can also be given in code, per database, for a class that
cannot carry these attributes or to override them: see [Model configuration](model-configuration.md).

## Rules for an entity

- **A class with a public parameterless constructor** (or a struct). It may be `public` or `internal`,
  nested or not.
- **Properties, not fields.** Only public instance properties with a getter are columns, inherited ones
  included. A field carrying `[Column]` is not mapped.
- **Every mapped property needs a public setter** (`init` works). The reader builds the object with an
  object initializer, so a get-only property that is not marked `[Ignore]` makes the first read throw a
  `DatabaseException` that names the type and the property (`X.Y has no public setter ... Mark it [Ignore] ... or give
  it a setter`). `Insert` still writes such a property.
  Put `[Ignore]` on computed or get-only properties.
- **Column order follows the property order** of the type, and the `SELECT` the library builds lists the
  columns by name.
- **Names are optional.** The table is named after the class and a column after its property. Give a name when
  it differs, or to keep it when the property is renamed or a [naming convention](model-configuration.md#conventions)
  is set.
- **Nullability comes from `Required`, not from C#.** `string` and `string?` declare the same
  column. `int Count` without `Required` is a nullable `int` column; a `NULL` reads back as `0`. Add `Required = true` to get `NOT NULL`. Enums are the exception:
  a non-nullable enum property is always declared `NOT NULL`; `Kind?` gives a nullable `int` column.
  See [Type mapping](type-mapping.md).
- **A key is found by convention if you declare none:** a property named `Id` becomes the
  key. See [Keys](keys.md#is-it-a-key).

## Mapping to columns the library did not create

Any class can be a read model: raw SQL can select from any table or view, and columns are matched **by
name**, not by position (extra columns in the result are ignored; a column the class needs but the `SELECT`
leaves out fails with an error that names it). The column type has to be the property's own type: see
[Type mapping](type-mapping.md#reading-tables-the-library-did-not-create). See also [Queries](queries.md).
