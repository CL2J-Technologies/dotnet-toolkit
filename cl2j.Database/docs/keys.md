# Keys

A key column answers two separate questions:

1. **Is it a key?** One column, or several for a composite key.
2. **Who supplies its value?** The **server** (an identity or a column default), a **key generator**
   run by the library before the insert, or the **caller**, who sets it on the entity.

The second answer is the column's `KeySource`. It is declared with `[Column(KeySource = ...)]`, by
naming a `KeyGenerator`, or [in code](model-configuration.md#keys); when nothing declares it, it
follows from the type of the key. The types live in `cl2j.Database.Keys`.

Coming from 6.x, where a key was declared differently: [Migrating to 7.0](migrating-to-7.md#4-keys).

## Is it a key

A column is a key when it declares one of:

- `[Column(IsKey = true)]`;
- `[Column(KeySource = ...)]` or `[Column(KeyGenerator = typeof(...))]`: either one alone makes the
  column a key;
- `Key(x => x.Id)` in an [`Entity<T>` configuration](model-configuration.md#keys).

If no column declares a key, a property named `Id` is the key (the `Id` convention). A `KeySource` or a
`KeyGenerator` on another column is a declaration, so it turns the convention off. Several key columns
make one composite primary key ([Composite keys](#composite-keys)).

Proven by `KeyModelTests.A_key_source_or_a_generator_alone_makes_a_key_and_turns_off_the_Id_convention`.

## Who supplies the value

| `KeySource` | `CREATE TABLE` (SQL Server) | `Insert` / `BulkInsert` |
|---|---|---|
| `Server` | `int IDENTITY(1,1) PRIMARY KEY`, `bigint IDENTITY(1,1) PRIMARY KEY`, `uniqueidentifier DEFAULT NEWID() PRIMARY KEY` | Left out: the server fills it in. `Insert` writes an `int` or `long` identity back onto the entity; a `Guid` default is not read back. |
| `Generator` | `NOT NULL` + `CONSTRAINT [PK_Table] PRIMARY KEY ([Id])` | Set from the column's generator on every row, **replacing** a value set before, then sent. |
| `Caller` | `NOT NULL` + `CONSTRAINT [PK_Table] PRIMARY KEY ([Id])` | Sent as set on the entity. A generator, when the column has one, only serves [`NewKey`](#newkey). |

`KeySource.Default` (the value when nothing is set) means "decide from the rest of the declaration":
see [Defaults by type](#defaults-by-type).

<!-- compiled: Keys1 -->
```cs
[Table("ServerLong")]
public sealed class ServerLongRow
{
    [Column(KeySource = KeySource.Server)]
    public long Id { get; set; }

    [Column(Length = 50)]
    public string Label { get; set; } = string.Empty;
}

[Table("CallerInt")]
public sealed class CallerIntRow
{
    [Column(KeySource = KeySource.Caller)]
    public int Id { get; set; }

    [Column(Length = 20)]
    public string Label { get; set; } = string.Empty;
}
```

<!-- compiled: Keys2 -->
```cs
await database.Table<ServerLongRow>().CreateTable();
var first = new ServerLongRow { Label = "first" };
await database.Table<ServerLongRow>().Insert(first);       // first.Id is the server's number

await database.Table<CallerIntRow>().CreateTable();
await database.Table<CallerIntRow>().Insert(new CallerIntRow { Id = 7, Label = "seven" });   // sent as set, zero included
```

The statements of the caller key are `INSERT INTO [CallerInt] ([Id],[Label]) VALUES (@Id,@Label)` and
`[Id] int NOT NULL, CONSTRAINT [PK_CallerInt] PRIMARY KEY ([Id])`.

Proven by `KeyModelTests.Insert_leaves_out_server_keys_only` and
`KeyModelTests.Create_table_declares_a_key_by_its_source_and_type`; against a server,
`KeyModelTestsBase.A_long_server_key_is_read_back_after_insert` and
`KeyModelTestsBase.An_int_key_declared_supplied_by_the_caller_is_inserted_as_set` (every provider).

A key marked `Required = true` is still `NOT NULL` once: `[Id] int NOT NULL` for a key the caller or a
generator supplies, and `[Id] int IDENTITY(1,1) PRIMARY KEY NOT NULL` for one the server supplies
(`RequiredKeyDdlTests`, and `RequiredKeyTestsBase` on every provider).

`Server` is refused, with a `DatabaseException` naming the type and the property, on a key that is not
a single `int`, `long` or `Guid` (a [provider can change](#key-rules-a-provider-can-change) these types),
on a part of a composite key, and together with a `KeyGenerator`
(`KeyModelTests.A_server_key_of_another_kind_is_refused_and_named`).

## Defaults by type

When a key declares no source (`IsKey = true` alone, the `Id` convention, `Key(x => x.Id)` in code
alone, or `KeySource.Default`):

| The key | Source |
|---|---|
| names a `KeyGenerator` | `Generator` |
| a single key stored as `int`, `long` or `Guid` | `Server` |
| a single key of any other type (`string`, ...) | `Caller` |
| a part of a composite key, without a generator | `Caller` |

"Stored as" is the stored type of the property's [type handler](type-handlers.md#keys) when it has one:
a typed id stored as an `int` is an identity.

A key read from the database is read strictly, as a required column is: a `NULL` in it throws. The exception
is a key that names a generator, which is read as an optional column.

Proven by `KeyModelTests.A_plain_key_is_supplied_by_the_server_when_it_is_a_single_int_long_or_guid`,
`KeyModelTests.Every_part_of_a_composite_plain_key_is_supplied_by_the_caller`,
`KeyModelTests.A_key_that_names_a_generator_is_generated_by_it` and
`KeyModelTests.A_key_is_read_strictly_unless_it_has_a_generator`.

## Key rules a provider can change

`int`, `long` and `Guid`, and reading back all of them but `Guid`, are the rules of the three providers. A
[derived provider](providers/implementing-a-provider.md#a-related-engine-derive-a-provider), or one of your
own, changes them with two members of its command builder:

| Member | Question it answers | Default |
|---|---|---|
| `protected virtual bool IsServerSuppliedType(Type storedType)` | Can the server supply a key stored as this type? | `int`, `long`, `Guid` |
| `public virtual bool HasIdentityReadBack(ColumnDescriptor column)` | Is the value the server gave this key read back after an `Insert`? | yes, unless the key is stored as a `Guid` or a `string` |

For example, a builder for SQL Server that numbers a `short` key too, since `smallint` can be an identity
(the same override is in [`DerivedMySqlCommandBuilder`](../cl2j.Database.Testing.DerivedMySql/DerivedMySqlCommandBuilder.cs)
for MySQL):

<!-- compiled: Keys3 -->
```cs
[Table("ShortKey")]
public sealed class ShortKeyRow
{
    public short Id { get; set; }

    [Column(Length = 20)]
    public string Label { get; set; } = string.Empty;
}

public sealed class ShortKeyBuilder : SqlServerCommandBuilder
{
    protected override bool IsServerSuppliedType(Type storedType)
        => storedType == typeof(short) || base.IsServerSuppliedType(storedType);
}
```

<!-- compiled: Keys4 -->
```cs
services.AddSqlServerDatabase(o => o.ConnectionString = connectionString, _ => new ShortKeyBuilder());
await using var provider = services.BuildServiceProvider();

var rows = provider.GetRequiredService<IDatabase>().Table<ShortKeyRow>();
await rows.CreateTable();
var row = new ShortKeyRow { Label = "short" };
await rows.Insert(row);                 // the key is left out, the server numbers it, row.Id is read back
```

`BulkInsert` leaves such a key out too, and `CreateTable` declares it as the provider declares an identity.

- **`IsServerSuppliedType` decides two things**: the default source of a single key (`Server` for such a type,
  `Caller` for another), and whether `KeySource.Server` or `FromServer()` is accepted on it. A provider that
  answers no for `long` refuses a `long` key declared `Server`.
- It is given the stored type as it is: `Nullable<T>` for a nullable property (the built-in rule names `int`,
  `long` and `Guid`, not their nullable forms). It is asked once for each entity type and database, so its
  answer must not change. A part of a composite key never comes from the server.
- **The declaration in `CREATE TABLE`** of a server key follows its stored type: a `Guid` or a `string` takes
  the provider's Guid key declaration (a column default), any other its identity declaration. A provider whose
  type needs something else overrides `GetColumnKeyType`.
- **A type read back needs a statement that returns it.** `HasIdentityReadBack` answers no for a key stored as a
  `Guid` or a `string`: both take a column default, which no "last identity" function reports, so `Insert`
  leaves the property as it was. It answers yes for every other server key. A provider whose server can return
  such a value (`RETURNING`, say) answers yes and returns it from `GetIdentityRetrieval`. SQL Server's
  `GetIdentityRetrieval` casts to `int` or `bigint` only.
- A provider that writes its own insert statement asks `HasIdentityReadBack`: the library uses it to write the
  value on the entity.

`KeyRuleOverrideTests` covers both members, on a test provider without a server, and `ServerStringKeyTests` a
`string` key on MySQL.

## Key generators

A key generator makes the values of one key column, of any type. It is synchronous, and `Insert` and
`BulkInsert` call it once per row. Two are built in:

| Generator | Values |
|---|---|
| `GuidV7KeyGenerator` | `Guid` version 7: its first bytes are the time it was made, to the millisecond. |
| `PrefixedStringKeyGenerator(prefix, ordering)` | `prefix` + the 32 hexadecimal digits of a `Guid` (`Guid.ToString("N")`): the prefix length plus 32 characters, which must fit the column's `Length`. `KeyOrdering.TimeOrdered` (the default) uses a version 7 `Guid`, `KeyOrdering.Random` a random one, as 6.x did. See [A prefixed string key](#a-prefixed-string-key). |

**Performance: version 7 keys and the primary key's index.** Whether rows inserted one after the
other land next to each other in the primary key's index depends on how the server sorts the column,
not on the generator:

- **PostgreSQL** (`uuid`) and **MySQL** (`char(36)`) sort a version 7 key in the order it was made
  (to the millisecond), so new rows go to the end of the index.
- **SQL Server** sorts a `uniqueidentifier` by its last bytes first, which are the random part of a
  version 7 `Guid`. Its keys land anywhere in the index, as random `Guid`s do, and fragment a clustered
  primary key (the one `CreateTable` declares). For a clustered key there, prefer an `int` or `long`
  identity (`KeySource.Server`), or a `Guid` the server supplies from a sequential default
  (`NEWSEQUENTIALID()`) in a table you create yourself: `CreateTable` declares `NEWID()`, which is
  random too.

No benchmark of this library measures the difference; the effect is the server's own, so this note gives no
figure.

Name one on the column:

<!-- compiled: Keys5 -->
```cs
[Table("GuidKey")]
public sealed class GuidKeyRow
{
    [Column(KeyGenerator = typeof(GuidV7KeyGenerator))]
    public Guid Id { get; set; }

    [Column(Length = 50)]
    public string Label { get; set; } = string.Empty;
}
```

<!-- compiled: Keys6 -->
```cs
await database.Table<GuidKeyRow>().CreateTable();
var row = new GuidKeyRow { Label = "guid" };
await database.Table<GuidKeyRow>().Insert(row);        // row.Id.Version == 7
```

Proven by `KeyModelTestsBase.A_Guid_v7_key_generated_by_the_application_is_inserted_and_found` and
`KeyModelTestsBase.BulkInsert_generates_one_key_per_row` (every provider).

### A generator of your own

Derive from `KeyGenerator<TKey>`. One with a public parameterless constructor can be named on the
attribute, as `GuidV7KeyGenerator` is above. One that needs services, or a value only the container
knows, is named in code, with
[`Entity<T>().Key(...).Generated<TGenerator>()`](model-configuration.md#key-generators-from-the-container),
which resolves it from the service provider of the database:

<!-- compiled: Keys7 -->
```cs
/// <summary>
///     Increasing values from a start the container gives it: it has no parameterless constructor,
///     so only code can name it, with <c>Generated&lt;TGenerator&gt;()</c>.
/// </summary>
public sealed class IncreasingLongKeyGenerator(long start) : KeyGenerator<long>
{
    private long last = start;

    public override long NewKey(ColumnDescriptor column) => Interlocked.Increment(ref last);
}

[Table("LongKey")]
public sealed class LongKeyRow
{
    // Its generator is named in code, on the database.
    public long Id { get; set; }

    [Column(Length = 50)]
    public string Label { get; set; } = string.Empty;
}
```

<!-- compiled: Keys8 -->
```cs
services.AddSingleton(new IncreasingLongKeyGenerator(1000));         // the start only the container knows
services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
    .Entity<LongKeyRow>(e => e.Key(o => o.Id).Generated<IncreasingLongKeyGenerator>());
await using var provider = services.BuildServiceProvider();

var rows = provider.GetRequiredService<IDatabase>().Table<LongKeyRow>();
await rows.CreateTable();
var row = new LongKeyRow { Label = "first" };
await rows.Insert(row);                 // row.Id is 1001, the next row gets 1002
```

Proven by `KeyModelTestsBase.A_long_key_from_a_custom_generator_is_inserted_and_found` (every provider).

The rules:

- **Where the instance comes from.** A generator named by an attribute is always made with its public
  parameterless constructor; it is never taken from the service provider, even when one is registered
  there. A generator type without that constructor is refused with a `DatabaseException` naming the
  entity, the property and the generator. In code, `Generated(instance)` uses the instance as it is, and
  `Generated<TGenerator>()` takes the one registered in the service provider of the database, else makes
  one with its services (`ActivatorUtilities`), when the database is created. A generator it cannot
  make is a `DatabaseException` naming the type, the property and the generator.
- **One instance per database and generator type, per route.** A generator type an attribute names
  (`[Column(KeyGenerator = typeof(G))]`) is made once per database, and every entity of that database
  that names it on an attribute shares that instance. A type given in code with `Generated<TGenerator>()`
  is resolved once per database, and every entity configured that way shares it; `Generated(instance)`
  uses that instance. The two routes do not share: naming one type both ways on one database gives two
  instances, so a generator whose values must be unique across entities (a counter, for example) should
  be supplied through one route only. Every operation on the instance, from several threads at once,
  goes through it: **it must be thread-safe**. A generator an attribute names is made on its first use on the
  database, exactly once even when several threads first use it at once. One code names with
  `Generated<TGenerator>()` is resolved when the database is created and kept by the database, which
  holds no reference to the service provider, so it is still used after the provider is disposed.
  Another database has instances of its own.
- **Its constructor must not read the `DatabaseOptions` of its own database.** A generator code names
  with `Generated<TGenerator>()` is made while those options are validated at start, and reading them
  there re-enters that validation.
- **Its key type** (`TKey`) must be the type of the property, or the type the property's type handler
  stores ([Typed ids](#typed-ids)). Anything else is refused with a `DatabaseException` naming the
  property and the generator, when the table is first described: at host start for an entity
  [configured in code](model-configuration.md#when-the-model-is-checked), else at its first use.
- **The declaration is checked** at the same moment.
  `KeySource = Generator` without a `KeyGenerator`, a `KeyGenerator` that is not an `IKeyGenerator`, and
  an undefined `KeySource` value are refused with a `DatabaseException` naming the property.

Proven by `KeyGeneratorInstanceTests` (one instance per database and generator type, from an attribute
or from code; never from the service provider for an attribute; a type without a parameterless
constructor refused; resolved once when the database is created and kept after the provider is
disposed; two databases, two instances),
`KeyModelTests.A_generator_the_service_provider_does_not_have_is_made_with_its_parameterless_constructor`,
`KeyModelTests.A_generator_that_cannot_serve_the_key_is_refused_and_named`,
`KeyModelTests.A_key_source_that_is_not_defined_is_refused`,
`EntityConfigurationTests.A_generator_type_that_is_not_registered_is_made_with_the_services_of_the_database`
and `EntityConfigurationTests.A_generator_type_that_cannot_be_made_fails_when_the_database_is_created`.

### A prefixed string key

A string key that is a prefix plus 32 hexadecimal digits is declared three ways, and they make the same keys:
`KeyPrefix` on `[Column]`, `Prefixed` on the key of an entity configured in code, and a
`PrefixedStringKeyGenerator` given to `Generated`. `KeyPrefix` makes the column a generated key. `KeyOrdering`
says how the digits are made:

| `KeyOrdering` | The digits | Sort order | Any part of a key is unique |
|---|---|---|---|
| `TimeOrdered` (the default) | A version 7 `Guid`: the first of them are the time the key was made, to the millisecond. | The order the keys were made. | No: the first digits are shared by the keys of the same millisecond. |
| `Random` | A random `Guid`, the keys 6.x made. | None. | Yes. |

> **Warning: with `TimeOrdered`, the start of a key is not unique.** The first digits after the prefix are the
> time, so keys made close together share them. An application that shows the first digits of a key as a short
> reference gets duplicates. Keep the whole key as the reference, give the short one a column of its own, or use
> `KeyOrdering.Random`, where every digit is random.

<!-- compiled: KeysPrefix1 -->
```cs
[Table("PrefixedInvoice")]
public sealed class PrefixedInvoice
{
    // The digits after the prefix are in the order the keys were made.
    [Column(Name = "Id", KeyPrefix = "inv_", Length = 36)]
    public string Id { get; set; } = null!;

    [Column(Name = "Total", Length = 18, Decimals = 2)]
    public decimal Total { get; set; }
}

[Table("PrefixedReceipt")]
public sealed class PrefixedReceipt
{
    // Random digits, as 6.x made them.
    [Column(Name = "Id", KeyPrefix = "rcp_", KeyOrdering = KeyOrdering.Random, Length = 36)]
    public string Id { get; set; } = null!;

    [Column(Name = "Total", Length = 18, Decimals = 2)]
    public decimal Total { get; set; }
}
```

The same in code, on the registration. It replaces the whole key declaration of the property's attribute:

<!-- compiled: KeysPrefix2 -->
```cs
services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
    .Entity<PrefixedInvoice>(e => e.Key(x => x.Id).Prefixed("inv_"))
    .Entity<PrefixedReceipt>(e => e.Key(x => x.Id).Prefixed("rcp_", KeyOrdering.Random));
```

The prefix and the 32 digits have to fit the `Length` of the column, which is checked when the table is described,
whichever way the prefix is declared. `KeyPrefix` cannot be declared with `KeyGenerator`, with
`KeySource.Server` or on a key that is not a string, and `KeyOrdering` needs a `KeyPrefix`. With
`KeySource.Caller`, the prefix only serves `NewKey`. A prefix chosen at run time, or another shape of key, is a
generator of your own, which can wrap the built-in one and which the attribute can name:

<!-- compiled: Keys9 -->
```cs
public sealed class OrderKeys : KeyGenerator<string>
{
    private readonly PrefixedStringKeyGenerator prefixed = new("ord_");

    public override string NewKey(ColumnDescriptor column) => prefixed.NewKey(column);
}

[Table("PrefixedOrder")]
public sealed class PrefixedOrder
{
    [Column(Name = "Id", IsKey = true, KeyGenerator = typeof(OrderKeys), Length = 36)]
    public string Id { get; set; } = null!;

    [Column(Name = "Total", Length = 18, Decimals = 2)]
    public decimal Total { get; set; }
}
```

<!-- compiled: Keys10 -->
```cs
await database.Table<PrefixedOrder>().CreateTable();
var order = new PrefixedOrder { Total = 10m };
await database.Table<PrefixedOrder>().Insert(order);
// order.Id == "ord_" + 32 hexadecimal characters, e.g. "ord_018f4c3a9b0d7c2e8a1f5d6b7c8e9f01"
```

- The key is the prefix length **plus 32 characters**. That total has to fit `Length` (`"ord_"` + 32 = 36).
- A prefix makes an identifier in a log attributable to its table.
- With `TimeOrdered`, the digits are those of a version 7 `Guid`: the first part is the time the key was made, so
  keys sort in the order they were made. See the note on the primary key's index above, and the warning that the
  start of such a key is not unique.
- **A generated key is always overwritten.** A value you set before `Insert` or `BulkInsert` is replaced. Use a
  caller key with a generator when you need to choose or know the key yourself.

### A caller key with a generator

`KeySource = Caller` with a `KeyGenerator`: `Insert` and `BulkInsert` send the value as set, and the
generator only serves [`NewKey`](#newkey), so you can know the key before the insert.

<!-- compiled: Keys11 -->
```cs
[Table("CallerWithGenerator")]
public sealed class CallerWithGeneratorRow
{
    [Column(KeySource = KeySource.Caller, KeyGenerator = typeof(GuidV7KeyGenerator))]
    public Guid Id { get; set; }

    [Column(Length = 20)]
    public string Label { get; set; } = string.Empty;
}
```

<!-- compiled: Keys12 -->
```cs
await database.Table<CallerWithGeneratorRow>().CreateTable();
var row = new CallerWithGeneratorRow { Id = await database.Table<CallerWithGeneratorRow>().NewKey<Guid>(), Label = "known" };
await database.Table<CallerWithGeneratorRow>().Insert(row);       // the key was known before the insert
```

Proven by `KeyModelTests.Insert_sends_a_caller_key_as_set_even_when_it_has_a_generator` and
`KeyModelTests.BulkInsert_sends_a_caller_key_as_set`.

## Typed ids

A key of a type of your own goes through its [type handler](type-handlers.md). Its generator may make
the stored type, which the handler turns into the property's type, or the property's type itself:

<!-- compiled: Keys13 -->
```cs
public readonly record struct CustomerId(Guid Value);

public sealed class CustomerIdHandler : TypeHandler<CustomerId, Guid>
{
    public override Guid ToStored(CustomerId value) => value.Value;

    public override CustomerId FromStored(Guid value) => new(value);
}

[Table("TypedKey")]
public sealed class TypedKeyRow
{
    // The generator makes a Guid, which the handler turns into the CustomerId it stores.
    [Column(KeyGenerator = typeof(GuidV7KeyGenerator))]
    public CustomerId Id { get; set; }

    [Column(Length = 50)]
    public string Label { get; set; } = string.Empty;
}
```

The handler is registered on the database (`AddTypeHandler(new CustomerIdHandler())`). Without it, a `Guid`
generator does not fit a `CustomerId` and the type is refused. Proven by
`KeyModelTestsBase.A_typed_id_generated_through_its_type_handler_round_trips` (every provider),
`KeyModelTests.A_generator_may_make_the_type_a_type_handler_stores_the_key_as` and
`KeyModelTests.A_generator_may_make_the_type_of_the_property_itself`.

## Composite keys

Mark every column of the key. Each part resolves its source on its own, so a composite key may mix a
generated part and a caller part:

<!-- compiled: Keys14 -->
```cs
[Table("Composite")]
public sealed class CompositeRow
{
    [Column(KeyGenerator = typeof(GuidV7KeyGenerator))]
    public Guid Batch { get; set; }

    [Column(KeySource = KeySource.Caller, Length = 20)]
    public string Code { get; set; } = string.Empty;

    [Column(Length = 50)]
    public string Label { get; set; } = string.Empty;
}

[Table("OrderLine")]
public class OrderLine
{
    [Column(Name = "OrderId", IsKey = true)] public int OrderId { get; set; }
    [Column(Name = "LineNo", IsKey = true)] public int LineNo { get; set; }
    [Column(Name = "Sku", Length = 20)] public string? Sku { get; set; }
}
```

<!-- compiled: Keys15 -->
```cs
await database.Table<CompositeRow>().CreateTable();
var first = new CompositeRow { Code = "shared", Label = "first" };
await database.Table<CompositeRow>().Insert(first);      // first.Batch is generated, Code is sent as set

await database.Table<OrderLine>().CreateTable();
await database.Table<OrderLine>().Insert(new OrderLine { OrderId = 1, LineNo = 2, Sku = "A-1" });
var line = await database.Table<OrderLine>().QuerySingle(new { OrderId = 1, LineNo = 2 });
```

- `CreateTable` emits **one** table-level `CONSTRAINT [PK_OrderLine] PRIMARY KEY ([OrderId], [LineNo])`, and
  every key column is `NOT NULL`.
- **No part comes from the server**, whatever its type: none is an identity or has a `NEWID()` default.
  A part without a generator is supplied by the caller: `Insert` and `BulkInsert` send it, so an `int` or
  `Guid` you leave at its default is written as that default. A part with a generator is generated.
- `Update` and `Delete(entity)` filter on every key column with `AND`; `UpdateColumn` works on a row of such a
  table. A duplicate key is refused by the server.
- `QueryKey`, `QueryKeys` and `DeleteKey` take one key value, so they throw for a composite key. Query by
  example instead, as above.
- A table with a single key column is unchanged.

Proven by `KeyModelTestsBase.A_composite_key_mixing_a_generated_part_and_a_caller_part_round_trips`
(every provider), `KeyModelTests.Each_part_of_a_composite_key_resolves_on_its_own`, `DefectFixTests` (every
provider) and the DDL text tests (`KeyDeclarationTests`, `PostgreSqlStatementTests`,
`MySqlCompositeKeyStatementTests`).

## NewKey

`NewKey<TKey>()` on the view of a table returns a new value from the key generator of `T`:

<!-- compiled: Keys16 -->
```cs
var guid = await database.Table<GuidKeyRow>().NewKey<Guid>();

// Nothing is reserved: the key is the caller's to use, here on a row it inserts itself.
await database.Table<CallerWithGeneratorRow>().Insert(new CallerWithGeneratorRow { Id = guid, Label = "from NewKey" });
```

Proven by `KeyModelTestsBase.NewKey_of_TKey_returns_a_value_from_the_key_generator` (every provider).

- It needs **exactly one** key column with a generator, whatever its source (`Generator`, or `Caller`
  with a generator). With none it throws an `InvalidOperationException` saying the type has no key
  generator; with several, one that names them.
- `TKey` is the generator's type, or for a [typed id](#typed-ids) the property's type: a `CustomerId`
  key made from a `Guid` generator answers both `NewKey<CustomerId>()` and `NewKey<Guid>()`. Any other
  `TKey` throws an `InvalidOperationException` naming both types.
- `NewKey()`, without a type argument, returns a `string`: it serves a string generator, and on a generator
  of another type it throws an `InvalidOperationException` that points to `NewKey<TKey>`.
- It reserves nothing. On a `Generator` key, `Insert` still replaces the property; use a `Caller` key
  with a generator when you need to know the key before the insert.
- It needs no connection: on a database registered through dependency injection, the key is made in
  memory from the database's command builder and no connection is opened
  (`ConnectionFreeNewKeyTests.NewKey_of_TKey_on_a_database_opens_no_connection`).
- A generator that returns `null` is refused with a `DatabaseException` naming the generator and the
  key, by `NewKey`, `Insert` and `BulkInsert` alike (`NullKeyGeneratorTests`).

Proven by `KeyModelTests.NewKey_of_TKey_refuses_a_type_with_no_key_generator`,
`KeyModelTests.NewKey_of_TKey_refuses_a_type_with_two_key_generators`,
`KeyModelTests.NewKey_of_TKey_refuses_a_type_the_key_is_not`,
`KeyModelTests.NewKey_of_TKey_gives_a_typed_id_or_the_value_it_is_stored_as` and
`KeyModelTests.NewKey_of_a_string_names_NewKey_of_TKey_for_a_key_of_another_type`.

## Keys in code

A class that cannot carry attributes declares its keys with `Entity<T>`:

<!-- compiled: Keys17 -->
```cs
services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
    .Entity<CompositeRow>(e => e.Key(o => o.Batch).Generated(new GuidV7KeyGenerator()));
```

`FromServer()`, `FromCaller()`, `Generated(instance)` and `Generated<TGenerator>()` are the code forms
of `KeySource` and `KeyGenerator`, with the same rules. See [Model configuration](model-configuration.md#keys).

## Getting an identity back

`Insert` writes the `IDENTITY` value onto the entity's `int` or `long` key. `Insert<TOut>` also returns it
(`long` works the same):

<!-- compiled: Keys18 -->
```cs
var counter = new ServerLongRow { Label = "a" };
await database.Table<ServerLongRow>().Insert(counter);              // counter.Id is the server's number

var id = await database.Table<ServerLongRow>().Insert<long>(new ServerLongRow { Label = "b" });
```

- `BulkInsert` does not read identities back: the entities keep the value they had.
- A `Guid` key filled by the server default is not read back either; query the row by a non-key column.

## Reading and deleting by key

<!-- compiled: Keys19 -->
```cs
var one = await database.Table<PrefixedOrder>().QueryKey("ord_missing");                 // null when it is not there
var some = await database.Table<PrefixedOrder>().QueryKeys(["ord_a", "ord_b"]);         // IN (...) list
await database.Table<PrefixedOrder>().DeleteKey("ord_missing");
if (one is not null)
    await database.Table<PrefixedOrder>().Delete(one);                                  // by the key value(s) of the instance
```

- `QueryKey`, `QueryKeys` and `DeleteKey` need **exactly one** key column; otherwise they throw a
  `DatabaseException` (`Must have exactly one key, found N`).
- `QueryKeys` takes `IEnumerable<object>`: a `string[]` passes as it is, a `List<int>` needs `.Cast<object>()`.
- `QueryKeys` sends the keys as parameters, in batches of 2000. An empty list runs no statement and
  returns an empty list.
- Key values are always parameters, never part of the SQL text.
- On a `varchar` key column, `QueryKey` binds a key of ASCII characters as `varchar`, so the index stays usable. A key
  holding any other character is sent as `nvarchar`: it reaches the server whole, and the column's collation says what
  it equals. See
  [Parameters and the plan cache](parameters-and-plan-cache.md).
- On SQL Server, a `varchar` column stores what its code page holds: the server converts any other
  character when the row is written, and the value given then no longer finds it. Declare such a key `TypeName = "nvarchar(n)"`.

## Limits

- **An entity with no key** can be created and inserted into, but `Update` and `Delete` produce invalid SQL
  (`Incorrect syntax near 'WHERE'`) and `QueryKey` throws.
- **A string key needs a `Length`.** `CreateTable` throws a `DatabaseException` naming the property (`A string key needs
  a Length: [Column(Length = 50)]`) instead of creating a `varchar(max)` key the server refuses, on every provider.
  A `TypeName` is accepted in place of a `Length`.
- **A single key is stored as `int`, `long`, `Guid` or `string`** for `CreateTable`, unless the server supplies
  it under a [provider's own rule](#key-rules-a-provider-can-change); another type is refused
  with `Unsupported key type '...'` (`KeyModelTests.A_key_of_a_type_no_provider_declares_is_still_refused`).
  The parts of a composite key may be of any type.
