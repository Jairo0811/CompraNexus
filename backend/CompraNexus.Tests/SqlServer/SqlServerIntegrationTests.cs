using CompraNexus.Api.Contracts;
using CompraNexus.Api.Controllers;
using CompraNexus.Api.Data;
using CompraNexus.Api.Domain;
using CompraNexus.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CompraNexus.Tests.SqlServer;

// Estas pruebas SÍ usan SQL Server real (base temporal). No prueban el servicio contable externo.
public class SqlServerIntegrationTests : SqlServerTestBase
{
    private const string BatchIndexName = "IX_AccountingBatches_PurchaseOrderId";

    private static AccountingGateway Gateway(CompraNexusDbContext db) =>
        new(new HttpClient(), new ConfigurationBuilder().Build(), db);

    private static PurchaseOrdersController Orders(CompraNexusDbContext db) => new(db, Gateway(db));

    private static PurchaseOrderInput Input(Seed s, string number, string status, params (int Quantity, decimal Cost)[] lines) => new()
    {
        Number = number, Status = status, DepartmentId = s.DepartmentId, EmployeeId = s.EmployeeId, SupplierId = s.SupplierId,
        Lines = lines.Select(l => new PurchaseOrderLineInput { ArticleId = s.ArticleId, Quantity = l.Quantity, UnitCost = l.Cost }).ToList()
    };

    private static Task<int> UniqueBatchIndexCount(CompraNexusDbContext db) =>
        db.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*) AS [Value] FROM sys.indexes WHERE name = N'" + BatchIndexName +
            "' AND is_unique = 1 AND object_id = OBJECT_ID(N'dbo.AccountingBatches')").SingleAsync();

    [SqlServerFact]
    public async Task Schema_CreatesUniqueIndexOnAccountingBatches()
    {
        await using var db = NewDb();
        Assert.Equal(1, await UniqueBatchIndexCount(db));
    }

    [SqlServerFact]
    public async Task UniqueIndex_RejectsSecondBatchForSameOrder()
    {
        await using var db = NewDb();
        var order = await AddOrderAsync(db, await SeedAsync(db), "OC-IDX", OrderRules.Received, 2, 75.25m);
        var res = await Gateway(db).SendOrderAsync(order.Id, CancellationToken.None);
        Assert.Equal(AccountingStatus.Pending, res.Batch.Status);

        // Contexto nuevo: el DbContext original ya rastrea la relación uno-a-uno
        // y arrojaría una excepción de EF Core antes de alcanzar el índice SQL.
        await using var duplicateContext = NewDb();
        duplicateContext.AccountingBatches.Add(new AccountingBatch
        {
            PurchaseOrderId = order.Id, Description = "duplicado", EntryDate = order.OrderDate,
            TotalDebit = 150.50m, TotalCredit = 150.50m, Status = AccountingStatus.Pending
        });
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => duplicateContext.SaveChangesAsync());
        Assert.Equal(2601, Assert.IsType<Microsoft.Data.SqlClient.SqlException>(error.InnerException).Number);
    }

    [SqlServerFact]
    public async Task SchemaPatch_RejectsLegacyAccountingTableBeforeWritingAnyChanges()
    {
        // Esta base es temporal y exclusiva del test. Nunca se usa la base real.
        await using var db = NewDb();
        await db.Database.ExecuteSqlRawAsync("DROP TABLE dbo.AccountingEntries");
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE dbo.AccountingEntries (
                Id int IDENTITY(1,1) NOT NULL PRIMARY KEY,
                PurchaseOrderId int NOT NULL,
                Status nvarchar(20) NOT NULL,
                Amount decimal(18,2) NOT NULL
            );
            INSERT INTO dbo.AccountingEntries (PurchaseOrderId, Status, Amount)
            VALUES (123, N'Pendiente', 475.25);
            """);

        // La revisión previa debe detenerse antes de ejecutar lotes aditivos.
        var exception = await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(
            () => SchemaPatches.ApplyAsync(db, NullLogger.Instance));
        Assert.Equal(SchemaPatches.LegacySchemaErrorNumber, exception.Number);
        var remaining = await db.Database.SqlQueryRaw<decimal>(
            "SELECT SUM(Amount) AS [Value] FROM dbo.AccountingEntries").SingleAsync();
        Assert.Equal(475.25m, remaining);
        var legacyColumns = await db.Database.SqlQueryRaw<int>(
            "SELECT CASE WHEN COL_LENGTH(N'dbo.AccountingEntries', N'AccountingBatchId') IS NULL THEN 1 ELSE 0 END AS [Value]")
            .SingleAsync();
        Assert.Equal(1, legacyColumns);
    }

    private static async Task CreateLegacyAccountingTableAsync(CompraNexusDbContext db)
    {
        // Only this disposable per-test database is ever modified.
        await db.Database.ExecuteSqlRawAsync("DROP TABLE dbo.AccountingEntries");
        // EnsureCreated builds the NEW model, so remove the empty batch table as
        // well to reproduce the actual second-partial legacy state (no batches).
        await db.Database.ExecuteSqlRawAsync("DROP TABLE dbo.AccountingBatches");
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE dbo.AccountingEntries
            (
                Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_AccountingEntries PRIMARY KEY,
                PurchaseOrderId int NOT NULL,
                JournalId uniqueidentifier NOT NULL,
                Description nvarchar(255) NOT NULL,
                InventoryTypeId nvarchar(40) NOT NULL,
                Account nvarchar(40) NOT NULL,
                Movement nvarchar(2) NOT NULL,
                EntryDate date NOT NULL,
                Amount decimal(18,2) NOT NULL,
                Status nvarchar(20) NOT NULL,
                Attempts int NOT NULL,
                Response nvarchar(2000) NULL,
                CONSTRAINT FK_AccountingEntries_PurchaseOrders_PurchaseOrderId
                    FOREIGN KEY (PurchaseOrderId) REFERENCES dbo.PurchaseOrders(Id)
            );
            """);
    }

    private static string EmptyLegacyUpgradeSql() =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "SqlMigrations", "002-upgrade-empty-accounting-entries.sql"));

    [SqlServerFact]
    public async Task EmptyLegacyAccountingUpgrade_ArchivesEmptyTableAndKeepsAllPurchases()
    {
        await using var db = NewDb();
        var seed = await SeedAsync(db);
        var order = await AddOrderAsync(db, seed, "OC-KEEP-LEGACY", OrderRules.Draft, 2, 100m);
        var beforeSuppliers = await db.Suppliers.CountAsync();
        var beforeArticles = await db.Articles.CountAsync();
        var beforeOrders = await db.PurchaseOrders.CountAsync();

        await CreateLegacyAccountingTableAsync(db);
        await db.Database.ExecuteSqlRawAsync(EmptyLegacyUpgradeSql());

        Assert.Equal(1, await db.Database.SqlQueryRaw<int>(
            "SELECT CASE WHEN OBJECT_ID(N'dbo.AccountingEntries_Legacy_2026', N'U') IS NOT NULL THEN 1 ELSE 0 END AS [Value]").SingleAsync());
        Assert.Equal(0, await db.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*) AS [Value] FROM dbo.AccountingEntries_Legacy_2026").SingleAsync());
        Assert.Equal(0, await db.Database.SqlQueryRaw<int>(
            "SELECT CASE WHEN OBJECT_ID(N'dbo.AccountingEntries', N'U') IS NOT NULL THEN 1 ELSE 0 END AS [Value]").SingleAsync());

        await SchemaPatches.ApplyAsync(db, NullLogger.Instance);
        Assert.Equal(1, await db.Database.SqlQueryRaw<int>(
            "SELECT CASE WHEN COL_LENGTH(N'dbo.AccountingEntries', N'AccountingBatchId') IS NOT NULL THEN 1 ELSE 0 END AS [Value]").SingleAsync());
        Assert.Equal(1, await db.Database.SqlQueryRaw<int>(
            "SELECT CASE WHEN OBJECT_ID(N'dbo.AccountingBatches', N'U') IS NOT NULL THEN 1 ELSE 0 END AS [Value]").SingleAsync());

        // Check both directions: business records unchanged, new accounting usable.
        Assert.Equal(beforeSuppliers, await db.Suppliers.CountAsync());
        Assert.Equal(beforeArticles, await db.Articles.CountAsync());
        Assert.Equal(beforeOrders, await db.PurchaseOrders.CountAsync());
        Assert.Equal(order.Number, (await db.PurchaseOrders.SingleAsync()).Number);
        Assert.Equal(0, await db.AccountingEntries.CountAsync());
        Assert.Equal(0, await db.AccountingBatches.CountAsync());

        // Idempotent re-execution on the same database, with new schema present.
        await db.Database.ExecuteSqlRawAsync(EmptyLegacyUpgradeSql());
        await SchemaPatches.ApplyAsync(db, NullLogger.Instance);
    }

    [SqlServerFact]
    public async Task EmptyLegacyAccountingUpgrade_RefusesNonemptyTableAndPreservesRows()
    {
        await using var db = NewDb();
        var order = await AddOrderAsync(db, await SeedAsync(db),
            "OC-EXISTING-ENTRY", OrderRules.Draft, 1, 25m);
        await CreateLegacyAccountingTableAsync(db);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dbo.AccountingEntries
                (PurchaseOrderId, JournalId, Description, InventoryTypeId,
                 Account, Movement, EntryDate, Amount, Status, Attempts)
            VALUES ({order.Id}, {Guid.NewGuid()}, N'Asiento historico', N'Inventario',
                    N'80', N'DB', '2026-12-08', 475.25, N'Pendiente', 0)
            """);

        var ex = await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(
            () => db.Database.ExecuteSqlRawAsync(EmptyLegacyUpgradeSql()));
        Assert.Equal(51051, ex.Number);
        Assert.Equal(1, await db.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*) AS [Value] FROM dbo.AccountingEntries").SingleAsync());
        Assert.Equal(475.25m, await db.Database.SqlQueryRaw<decimal>(
            "SELECT SUM(Amount) AS [Value] FROM dbo.AccountingEntries").SingleAsync());
        Assert.Equal(0, await db.Database.SqlQueryRaw<int>(
            "SELECT CASE WHEN OBJECT_ID(N'dbo.AccountingEntries_Legacy_2026', N'U') IS NOT NULL THEN 1 ELSE 0 END AS [Value]").SingleAsync());
    }

    [SqlServerFact]
    public async Task SendOrder_UnderConcurrency_CreatesExactlyOneBatch()
    {
        int orderId;
        await using (var setup = NewDb())
            orderId = (await AddOrderAsync(setup, await SeedAsync(setup), "OC-CONC", OrderRules.Received, 2, 75.25m)).Id;

        var start = new TaskCompletionSource();
        var tasks = Enumerable.Range(0, 6).Select(_ => Task.Run(async () =>
        {
            await using var db = NewDb();
            var gateway = Gateway(db);
            await start.Task;
            return await gateway.SendOrderAsync(orderId, CancellationToken.None);
        })).ToList();
        start.SetResult();
        await Task.WhenAll(tasks);

        await using var verify = NewDb();
        Assert.Equal(1, await verify.AccountingBatches.CountAsync());
        var entries = await verify.AccountingEntries.AsNoTracking().OrderBy(e => e.Movement).ToListAsync();
        Assert.Equal(new[] { "CR", "DB" }, entries.Select(e => e.Movement).ToArray());
        Assert.All(entries, e => Assert.Equal(150.50m, e.Amount));
    }

    [SqlServerFact]
    public async Task Order_PersistsLinesAndTotal_AndRejectsDuplicateNumber()
    {
        await using var db = NewDb();
        var seed = await SeedAsync(db);
        Assert.IsType<CreatedAtActionResult>(await Orders(db).Create(Input(seed, "OC-100", OrderRules.Draft, (2, 1500m), (3, 250.50m))));

        await using var verify = NewDb();
        var order = await verify.PurchaseOrders.Include(o => o.Lines).SingleAsync();
        Assert.Equal(2, order.Lines.Count);
        Assert.Equal(3751.50m, await verify.PurchaseOrderLines.SumAsync(l => l.Quantity * l.UnitCost));

        Assert.IsType<ConflictObjectResult>(await Orders(db).Create(Input(seed, "OC-100", OrderRules.Draft, (1, 10m))));
    }

    [SqlServerFact]
    public async Task ReceiveOrder_UpdatesArticleStockInSqlServerTransaction()
    {
        await using var db = NewDb();
        var seed = await SeedAsync(db);
        await Orders(db).Create(Input(seed, "OC-RCV", OrderRules.Approved, (4, 500m)));
        var orderId = (await db.PurchaseOrders.AsNoTracking().SingleAsync()).Id;

        var res = Assert.IsType<OkObjectResult>((await Orders(db).Receive(orderId, CancellationToken.None)).Result);
        var received = Assert.IsType<ReceiveOrderResult>(res.Value);
        Assert.Equal(OrderRules.Received, received.Status);

        await using var verify = NewDb();
        Assert.Equal(14, (await verify.Articles.SingleAsync(a => a.Id == seed.ArticleId)).Stock);
    }

    [SqlServerFact]
    public async Task ReceiveOrder_ConcurrentRequestsForSameOrder_IncreaseStockExactlyOnce()
    {
        int orderId;
        int articleId;
        await using (var setup = NewDb())
        {
            var seed = await SeedAsync(setup);
            articleId = seed.ArticleId;
            orderId = (await AddOrderAsync(setup, seed, "OC-RACE-SAME", OrderRules.Approved, 4, 100m)).Id;
        }

        var start = new TaskCompletionSource();
        var tasks = Enumerable.Range(0, 6).Select(_ => Task.Run(async () =>
        {
            await using var concurrentDb = NewDb();
            await start.Task;
            return await Orders(concurrentDb).Receive(orderId, CancellationToken.None);
        })).ToArray();
        start.SetResult();

        var results = await Task.WhenAll(tasks);
        Assert.Equal(1, results.Count(r => r.Result is OkObjectResult));
        Assert.Equal(5, results.Count(r => r.Result is ConflictObjectResult));

        await using var verify = NewDb();
        Assert.Equal(14, await verify.Articles.Where(a => a.Id == articleId)
            .Select(a => a.Stock).SingleAsync());
        Assert.Equal(OrderRules.Received, await verify.PurchaseOrders.Where(o => o.Id == orderId)
            .Select(o => o.Status).SingleAsync());
    }

    [SqlServerFact]
    public async Task ReceiveOrder_ConcurrentDifferentOrdersForSameArticle_PreservesAllIncrements()
    {
        int[] orderIds;
        int articleId;
        await using (var setup = NewDb())
        {
            var seed = await SeedAsync(setup);
            articleId = seed.ArticleId;
            var created = new List<int>();
            for (var index = 0; index < 6; index++)
            {
                var order = await AddOrderAsync(setup, seed,
                    $"OC-RACE-{index}", OrderRules.Approved, index + 1, 25m);
                created.Add(order.Id);
            }
            orderIds = created.ToArray();
        }

        var start = new TaskCompletionSource();
        var tasks = orderIds.Select(orderId => Task.Run(async () =>
        {
            await using var concurrentDb = NewDb();
            await start.Task;
            return await Orders(concurrentDb).Receive(orderId, CancellationToken.None);
        })).ToArray();
        start.SetResult();

        var results = await Task.WhenAll(tasks);
        Assert.All(results, result => Assert.IsType<OkObjectResult>(result.Result));

        await using var verify = NewDb();
        // Seed original = 10; cantidades 1+2+3+4+5+6 = 21.
        Assert.Equal(31, await verify.Articles.Where(a => a.Id == articleId)
            .Select(a => a.Stock).SingleAsync());
        Assert.Equal(6, await verify.PurchaseOrders.CountAsync(o => o.Status == OrderRules.Received));
    }

    [SqlServerFact]
    public async Task Delete_RemovesDraftWithItsLines_ButKeepsApprovedOrders()
    {
        await using var db = NewDb();
        var seed = await SeedAsync(db);
        await Orders(db).Create(Input(seed, "OC-DRAFT", OrderRules.Draft, (1, 100m)));
        await Orders(db).Create(Input(seed, "OC-APP", OrderRules.Approved, (1, 100m)));
        var draftId = (await db.PurchaseOrders.AsNoTracking().SingleAsync(o => o.Number == "OC-DRAFT")).Id;
        var approvedId = (await db.PurchaseOrders.AsNoTracking().SingleAsync(o => o.Number == "OC-APP")).Id;

        Assert.IsType<NoContentResult>(await Orders(db).Delete(draftId));
        Assert.IsType<ConflictObjectResult>(await Orders(db).Delete(approvedId));

        await using var verify = NewDb();
        Assert.Equal(new[] { "OC-APP" }, await verify.PurchaseOrders.Select(o => o.Number).ToArrayAsync());
        Assert.Equal(1, await verify.PurchaseOrderLines.CountAsync());
    }

    [SqlServerFact]
    public async Task ForeignKeys_PreventDeletingReferencedDepartment()
    {
        await using (var setup = NewDb())
            await SeedAsync(setup);

        await using var delete = NewDb();
        delete.Departments.Remove(await delete.Departments.SingleAsync());
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => delete.SaveChangesAsync());
        Assert.Equal(547, Assert.IsType<Microsoft.Data.SqlClient.SqlException>(error.InnerException).Number);

        await using var verify = NewDb();
        Assert.Equal(1, await verify.Departments.CountAsync());
        Assert.Equal(1, await verify.Employees.CountAsync());
    }

    [SqlServerFact]
    public async Task Authentication_BootstrapCreatesOneHashedAdministrator_AndKeepsExistingData()
    {
        await using var db = NewDb();
        await SeedAsync(db);
        var email = "test-" + Guid.NewGuid().ToString("N") + "@example.test";
        var password = "Test-" + Guid.NewGuid().ToString("N") + "!";
        var settings = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Auth:BootstrapEmail"] = email,
                ["Auth:BootstrapPassword"] = password
            }).Build();
        await AdminBootstrap.EnsureInitialAdminAsync(db, settings, NullLogger.Instance);
        await AdminBootstrap.EnsureInitialAdminAsync(db, settings, NullLogger.Instance);

        await using var verify = NewDb();
        var user = await verify.AppUsers.SingleAsync();
        Assert.Equal(email, user.Email);
        Assert.Equal("Administrador", user.Role);
        Assert.Equal(1, await verify.Departments.CountAsync());
        Assert.Equal(1, await verify.AppUsers.CountAsync());
    }
}
