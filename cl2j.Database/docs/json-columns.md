# JSON columns

`[Column(Json = true)]` stores a property as JSON text and reads it back.

<!-- compiled: JsonColumns1 -->
```cs
public class Settings
{
    public string? Theme { get; set; }
    public List<string> Tags { get; set; } = [];
}

[Table("Profile")]
public class Profile
{
    [Column(Name = "Id", IsKey = true)]
    public int Id { get; set; }

    [Column(Name = "Settings", Json = true)]
    public Settings? Settings { get; set; }
}
```

- **Column type:** SQL Server `nvarchar(max)` (`nvarchar(Length)` with a `Length`); MySQL `json`; PostgreSQL `jsonb`. MySQL and PostgreSQL give a `Length` as `varchar(Length)`.
- **Insert and BulkInsert** serialize with `System.Text.Json`; reading uses the default
  `JsonSerializer.Deserialize` options. A class or a list of strings is the usual payload.
- **`null`:** `Insert` writes the text `null`, `BulkInsert` writes SQL `NULL`. Both read back as `null`
  (`KeyAndJsonFixTests`).

## Write options

The write side serializes with `UnsafeRelaxedJsonEscaping` (non-ASCII
characters are not `\u`-escaped), and **every property is written**, including `0`, `false` and `null`.
A value that equals its type's default is stored as such, so it reads back as it was set, even when the
property's initializer is something else:

<!-- compiled: JsonColumns2 -->
```cs
public class Retry { public int Count { get; set; } = 3; }

[Table("Job")]
public class Job
{
    [Column(Name = "Id", IsKey = true)]
    public int Id { get; set; }

    [Column(Name = "Retry", Json = true)]
    public Retry Retry { get; set; } = new();
}
```

<!-- compiled: JsonColumns3 -->
```cs
var jobs = database.Table<Job>();
await jobs.CreateTableIfRequired();

var job = new Job { Retry = new Retry { Count = 0 } };    // stored as {"Count":0}
await jobs.Insert(job);

var again = await jobs.QueryKey(job.Id);                  // again!.Retry.Count == 0, not the initializer's 3
```

Tested for `Insert`, `Update` and `BulkInsert` on every provider (`DefectFixTests`).

These options are the library's own, and not a setting: no member of the public API changes them, for the process
or for one column. A type that must be stored in another shape carries `System.Text.Json` attributes on its
properties (for example `[JsonPropertyName]`), which the write side honours (`StoredValuesTests`).

> **Migration note (6.6.0).** Before 6.6.0 the write side skipped properties holding their type's default, so
> `Count = 0` was stored as `{}` and read back as the initializer's value. That was silent data loss. Rows
> written before 6.6.0 are not changed: a property that was skipped is still missing from the stored text, and
> still reads back as the initializer's value. Only new writes (and rewrites by `Update`) are complete.

## Unicode

JSON is Unicode text, so the column is too. On SQL Server it is `nvarchar(max)` (`nvarchar(Length)` with a
`Length`), and non-Latin text round-trips on `Insert` and `BulkInsert`:

```
["café", "Привет", "日本"]   ->   café / Привет / 日本
```

MySQL (`json`, utf8mb4) and PostgreSQL (`jsonb`) were already Unicode. The shared suite checks the same payload
on all three providers (`DefectFixTests`), and `SqlServerFormatterTests` pins the DDL text.

> **Migration note (6.6.0).** Before 6.6.0 a SQL Server JSON column was created as `varchar`, which replaced every
> character outside the collation by `?`. The type only changes for tables that `CreateTable` creates from now on.
> An existing column keeps its type, and text already stored as `?` cannot be recovered. To switch an existing
> column over, so that new writes keep their Unicode:
>
> ```sql
> ALTER TABLE [Profile] ALTER COLUMN [Settings] nvarchar(max) NULL;  -- add NOT NULL if the column had it
> ```
>
> Use `nvarchar(n)` if the column is bounded by `Length = n`. The statement rewrites the column's data, which can
> take a while on a large table.

## Querying inside JSON

The library treats the column as opaque text. To filter on a value inside it, use SQL (`JSON_VALUE`,
`OPENJSON`) with `Query<T>(sql, param)`; query by example cannot compare a JSON property.
