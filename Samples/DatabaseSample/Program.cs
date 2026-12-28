using System.Diagnostics;
using cl2j.Database;
using cl2j.Database.Databases;
using cl2j.Database.SqlServer;
using DatabaseSample;
using DatabaseSample.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

var services = new ServiceCollection();
services.AddLogging(builder =>
{
    builder.AddDebug().SetMinimumLevel(LogLevel.Trace);
    builder.AddConsole().SetMinimumLevel(LogLevel.Trace);
});
services.AddSqlServerDatabase(o => o.ConnectionString = "Data Source=.;Initial Catalog=DatabaseSample;Integrated Security=True;MultipleActiveResultSets=False;Connection Timeout=15;encrypt=true;trustServerCertificate=true");
var serviceProvider = services.BuildServiceProvider();
var logger = serviceProvider.GetRequiredService<ILogger<Program>>();

//A session of the registered database: one connection, with that database's options, logger and command builder.
var database = serviceProvider.GetRequiredService<IDatabase>();
await using var session = await database.OpenSession();

var executePrepare = true;
if (executePrepare)
{
    await session.Table<Product>().DropTableIfExists();
    await session.Table<Category>().DropTableIfExists();

    await session.Table<Category>().CreateTableIfRequired();
    await session.Table<Product>().CreateTableIfRequired();
    Console.WriteLine($"Dropped and created tables: Category, Product");

    var generatedCategories = DataGenerator.GenerateCategories();
    await session.Table<Category>().BulkInsert(generatedCategories);
    var categories = await session.Table<Category>().Query();
    Console.WriteLine($"Inserted {generatedCategories.Count} Categories");

    var generatedProducts = DataGenerator.GenerateProducts(categories);
    await session.Table<Product>().BulkInsert(generatedProducts);
    Console.WriteLine($"Inserted {generatedProducts.Count} Products");

    await session.Table<Client>().DropTableIfExists();
    await session.Table<Client>().CreateTableIfRequired();
    Console.WriteLine($"Dropped and created tables: Clients");

    var generatedClients = DataGenerator.GenerateClients(1_000_000);
    await session.Table<Client>().BulkInsert(generatedClients);
    Console.WriteLine($"BulkInsert {generatedClients.Count} Clients");
}

//Query from SQL
var clients = await session.Query<Client>("SELECT [Id], [Name], [Balance], [Active], [CreatedOn] FROM [Client]");
Console.WriteLine($"{clients.Count} clients");

var products = await session.Query<Product>("SELECT * FROM [Product] ORDER BY Id ASC");
Console.WriteLine($"{products.Count} products");

var product = await session.QuerySingle<Product>("SELECT * FROM [Product] WHERE [Id]=10");
Debug.Assert(product is not null);
Console.WriteLine($"Product {product.Id} retreived");

product = await session.QuerySingle<Product>("SELECT * FROM [Product] WHERE [Id]=@Id", new { Id = 10 });
Debug.Assert(product is not null);
Console.WriteLine($"Product {product.Id} retreived");

//Update a record
if (product is not null)
{
    product.Price = 1;
    await session.Table<Product>().Update(product);
    Console.WriteLine($"Updated product {product.Id}");

    product = await session.QuerySingle<Product>("SELECT * FROM [Product] WHERE [Id]=10");
    Debug.Assert(product?.Price == 1, "Price not changed --> {sw.ElapsedMilliseconds}ms");
}

//Delete a record
if (product is not null)
{
    await session.Table<Product>().Delete(product);
    product = await session.QuerySingle<Product>("SELECT * FROM [Product] WHERE [Id]=10");
    Console.WriteLine($"Deleted product 10");
    Debug.Assert(product is null, "Product 10 not deleted --> {sw.ElapsedMilliseconds}ms");

    await session.Table<Product>().DeleteKey(13);
    Console.WriteLine($"Deleted product 13");
    product = await session.QuerySingle<Product>("SELECT * FROM [Product] WHERE [Id]=13");
    Debug.Assert(product is null, "Product 13 not deleted --> {sw.ElapsedMilliseconds}ms");
}

//Execute a command
var res = await session.Execute("UPDATE [Product] SET Price=@Price WHERE [Id]=@Id", new { Id = 14, Price = 10000 });
Debug.Assert(res == 1);
Console.WriteLine($"Updated product 14");

