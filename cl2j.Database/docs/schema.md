# Schema

The library creates and drops tables from your classes. It is a convenience for tests, tools and simple
applications, **not a migration system**.

```cs
await using var connection = await database.CreateConnection();

bool exists = await connection.TableExists<Customer>();
await connection.CreateTable<Customer>();              // fails if the table already exists
await connection.CreateTableIfRequired<Customer>();    // creates it only when TableExists is false
await connection.DropTable<Customer>();                // fails if the table is missing
await connection.DropTableIfExists<Customer>();
```

Each also has a `Type`-based overload taking a `CancellationToken` and an optional `DbTransaction`:
`connection.CreateTable(typeof(Customer), cancellationToken, transaction)`.

The same operations work on another table than the class declares, through a view:
`connection.Table<Customer>("CustomerArchive").CreateTable()`. A table mapped with `MapTable` is
followed by the operations above. See [Another table](extending.md#another-table).

- `TableExists` asks `INFORMATION_SCHEMA.TABLES` for the table name and schema (`dbo` when none is given).
  Errors (lost connection, timeout, no permission) propagate: they are never reported as "does not exist".
  (`ExistenceTests`.)
- `DropTable` on a missing table throws; use `DropTableIfExists`.
- **`CreateTable` does not create the schema**, wherever its name comes from (`[Table]`, a view,
  `MapTable`). A `[Table(Schema = "billing")]` fails with
  `The specified schema name "billing" either does not exist...` until you run `CREATE SCHEMA billing`
  yourself.
- Nothing is altered or compared for an existing table. A changed class does not change its table.

## What `CreateTable` generates

For this entity:

```cs
[Table("Invoice", Schema = "billing")]
public class Invoice
{
    [Column(Name = "Id", Key = KeyType.Key, Length = 50)]
    public string Id { get; set; } = null!;

    [Column(Name = "CustomerId", Length = 50)]
    [ForeignKey("FK_Invoice_Customer", "Customer", "Id")]
    public string? CustomerId { get; set; }

    [Column(Name = "Amount", Length = 18, Decimals = 2, Required = true)]
    public decimal Amount { get; set; }

    [Column(Name = "Metadata")]                       // no Length: varchar(max)
    public string? Metadata { get; set; }
}
```

it emits (`StatementGenerationTests.Create_table_declares_columns_constraints_and_the_foreign_key`):

```sql
CREATE TABLE [billing].[Invoice]
([Id] varchar(50) NOT NULL, CONSTRAINT [PK_Invoice] PRIMARY KEY CLUSTERED([Id] ASC),
 [CustomerId] varchar(50), CONSTRAINT [FK_Invoice_Customer] FOREIGN KEY ([CustomerId]) REFERENCES [Customer]([Id]),
 [Amount] decimal(18,2) NOT NULL, [Metadata] varchar(max))
```

- Column types: see [Type mapping](type-mapping.md). `TypeName` overrides it.
- `NOT NULL` comes from `Required = true`, from a key, or from an enum. A C# nullable annotation is not
  read.
- `Default` is appended as `DEFAULT <expression>` (raw SQL, e.g. `Default = "SYSUTCDATETIME()"`).
  See [Edge cases](edge-cases.md#default-is-ddl-only): the library's own `Insert` never relies on it.
- Names are quoted for the server (`[...]` on SQL Server, with a `]` in the name doubled). Quoting keeps a name
  from being read as SQL, not from choosing a table: see [Another table](extending.md#another-table). A column
  name also names a parameter, which is not quoted, so keep column names plain.

## Foreign keys

`[ForeignKey(name, referenceTable, referenceField, referenceSchema)]` on a property adds a named
`FOREIGN KEY` constraint to `CreateTable`. `referenceSchema` is optional.

- The referenced table must exist first: create tables in dependency order, drop them in reverse.
- The referencing column must have the same type and length as the referenced one (a server rule): a
  `varchar(50)` column cannot reference a `varchar(36)` key.
- In a table with another name than the declared one (a view or `MapTable`), the constraint still references
  the table of the attribute, and is named after the attribute's name and a hash of the table's, within 63
  bytes: a server takes a constraint name once.
- A referenced table given without a schema is looked for as the server does it: SQL Server and PostgreSQL in
  the default schema, MySQL in the database of the table being created.
- The constraint text is proven by unit tests (`StatementGenerationTests`, `DescriptorTests`), and the three
  servers create and enforce it (`TableViewTestsBase`). The library does not read or follow foreign keys in
  queries: there are no joins or navigation properties.

## Not generated

Indexes (other than the primary key), unique constraints, check constraints and computed columns. Create those
with `Execute("CREATE INDEX ...")` after `CreateTable`.
