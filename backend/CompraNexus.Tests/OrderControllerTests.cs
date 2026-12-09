using CompraNexus.Api.Contracts;
using CompraNexus.Api.Controllers;
using CompraNexus.Api.Data;
using CompraNexus.Api.Domain;
using CompraNexus.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace CompraNexus.Tests;

public class OrderControllerTests
{
    private static CompraNexusDbContext NewDb() =>
        new(new DbContextOptionsBuilder<CompraNexusDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static PurchaseOrdersController NewController(CompraNexusDbContext db) =>
        new(db, new AccountingGateway(new HttpClient(), new ConfigurationBuilder().Build(), db));

    private static async Task SeedAsync(CompraNexusDbContext db)
    {
        var invType = new InventoryType { Name = "Mercancías Comerciales", DebitAccountId = 80, DebitAccountLabel = "80 - Compra de Mercancias" };
        var department = new Department { Name = "Tecnología" };
        var unit = new UnitMeasure { Description = "Unidad" };
        var supplier = new Supplier { TaxId = "101000001", CommercialName = "Proveedor" };
        db.AddRange(invType, department, unit, supplier);
        await db.SaveChangesAsync();
        db.Employees.Add(new Employee { Name = "Empleado", DepartmentId = department.Id });
        db.Articles.Add(new Article { Description = "Laptop", Brand = "X", UnitMeasureId = unit.Id, InventoryTypeId = invType.Id, Stock = 5 });
        await db.SaveChangesAsync();
    }

    private static PurchaseOrderInput Input(CompraNexusDbContext db, string number = "OC-1",
        string status = "Borrador", decimal cost = 1500m, int quantity = 2, DateOnly? date = null) => new()
    {
        Number = number,
        OrderDate = date ?? new DateOnly(2026, 12, 8),
        Status = status,
        DepartmentId = db.Departments.First().Id,
        EmployeeId = db.Employees.First().Id,
        SupplierId = db.Suppliers.First().Id,
        Lines = [new PurchaseOrderLineInput { ArticleId = db.Articles.First().Id, Quantity = quantity, UnitCost = cost }]
    };

    [Theory]
    [InlineData("Borrador", "Borrador", true)]
    [InlineData("Borrador", "Aprobada", true)]
    [InlineData("Borrador", "Anulada", true)]
    [InlineData("Borrador", "Recibida", false)]
    [InlineData("Aprobada", "Recibida", true)]
    [InlineData("Aprobada", "Anulada", true)]
    [InlineData("Aprobada", "Borrador", false)]
    [InlineData("Recibida", "Contabilizada", true)]
    [InlineData("Recibida", "Anulada", false)]
    [InlineData("Contabilizada", "Anulada", false)]
    [InlineData("Anulada", "Borrador", false)]
    public void OrderRules_Transitions(string from, string to, bool allowed) =>
        Assert.Equal(allowed, OrderRules.CanTransition(from, to));

    [Fact]
    public async Task Create_RejectsNewOrderAsAnulada()
    {
        await using var db = NewDb(); await SeedAsync(db);
        Assert.IsType<BadRequestObjectResult>(await NewController(db).Create(Input(db, status: "Anulada")));
        Assert.Empty(db.PurchaseOrders);
    }

    [Fact]
    public async Task Create_RejectsCostWithMoreThanTwoDecimals()
    {
        await using var db = NewDb(); await SeedAsync(db);
        Assert.IsType<BadRequestObjectResult>(await NewController(db).Create(Input(db, cost: 10.555m)));
        Assert.Empty(db.PurchaseOrders);
    }

    [Fact]
    public async Task Create_DetectsDuplicateNumberIgnoringSurroundingSpaces()
    {
        await using var db = NewDb(); await SeedAsync(db);
        var controller = NewController(db);
        Assert.IsType<CreatedAtActionResult>(await controller.Create(Input(db, "OC-9")));
        Assert.IsType<ConflictObjectResult>(await controller.Create(Input(db, " OC-9 ")));
        Assert.Single(db.PurchaseOrders);
    }

    [Fact]
    public async Task Workflow_ApproveAndReceive_UpdatesArticleStockAtomically()
    {
        await using var db = NewDb(); await SeedAsync(db);
        var controller = NewController(db);
        await controller.Create(Input(db, "OC-STOCK", status: OrderRules.Draft, quantity: 3));
        var orderId = db.PurchaseOrders.Single().Id;

        Assert.IsType<OkObjectResult>(await controller.Approve(orderId, CancellationToken.None));
        Assert.Equal(OrderRules.Approved, db.PurchaseOrders.Single().Status);
        Assert.Equal(5, db.Articles.Single().Stock); // Aprobar no cambia stock

        var receiveRes = Assert.IsType<OkObjectResult>((await controller.Receive(orderId, CancellationToken.None)).Result);
        var payload = Assert.IsType<ReceiveOrderResult>(receiveRes.Value);
        Assert.Equal(OrderRules.Received, payload.Status);
        Assert.Single(payload.StockAdjustments);
        Assert.Equal(5, payload.StockAdjustments[0].PreviousStock);
        Assert.Equal(3, payload.StockAdjustments[0].QuantityReceived);
        Assert.Equal(8, payload.StockAdjustments[0].NewStock);
        Assert.Equal(8, db.Articles.Single().Stock);

        // No permite recibir dos veces
        Assert.IsType<ConflictObjectResult>((await controller.Receive(orderId, CancellationToken.None)).Result);
    }

    [Fact]
    public async Task Update_BlocksEditingApprovedOrder()
    {
        await using var db = NewDb(); await SeedAsync(db);
        var controller = NewController(db);
        await controller.Create(Input(db, status: OrderRules.Approved));
        var id = db.PurchaseOrders.Single().Id;
        Assert.IsType<ConflictObjectResult>(await controller.Update(id, Input(db, status: OrderRules.Draft)));
    }

    [Fact]
    public async Task List_FiltersBySupplierAndDateRange()
    {
        await using var db = NewDb(); await SeedAsync(db);
        var sup2 = new Supplier { TaxId = "102000002", CommercialName = "Otro Proveedor" };
        db.Suppliers.Add(sup2);
        await db.SaveChangesAsync();

        var controller = NewController(db);
        await controller.Create(Input(db, "OC-DEC-01", date: new DateOnly(2026, 12, 1)));
        var input2 = Input(db, "OC-DEC-15", date: new DateOnly(2026, 12, 15));
        input2.SupplierId = sup2.Id;
        await controller.Create(input2);

        var bySupplier = Assert.IsType<List<PurchaseOrderView>>(Assert.IsType<OkObjectResult>(
            (await controller.List(null, null, sup2.Id, null, null, null, null)).Result).Value);
        Assert.Single(bySupplier);
        Assert.Equal("OC-DEC-15", bySupplier[0].Number);

        var byDate = Assert.IsType<List<PurchaseOrderView>>(Assert.IsType<OkObjectResult>(
            (await controller.List(null, null, null, null, new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 20), null)).Result).Value);
        Assert.Single(byDate);
        Assert.Equal("OC-DEC-15", byDate[0].Number);
    }

    [Fact]
    public async Task GenerateAccounting_RequiresReceivedOrder_AndPersistsPendingWhenUnconfigured()
    {
        await using var db = NewDb(); await SeedAsync(db);
        var controller = NewController(db);
        await controller.Create(Input(db, "OC-ACC", status: OrderRules.Approved, cost: 150.50m, quantity: 1));
        var id = db.PurchaseOrders.Single().Id;

        // Aprobada sin recibir -> BadRequest
        Assert.IsType<BadRequestObjectResult>((await controller.GenerateAccounting(id, CancellationToken.None)).Result);

        await controller.Receive(id, CancellationToken.None);

        var first = Assert.IsType<AccountingSendResult>(Assert.IsType<OkObjectResult>(
            (await controller.GenerateAccounting(id, CancellationToken.None)).Result).Value);
        Assert.False(first.Configured);
        Assert.Equal(AccountingStatus.Pending, first.Batch.Status);
        Assert.Equal(2, first.Batch.Lines.Count);
        Assert.Equal(150.50m, first.Batch.TotalDebit);
        Assert.Equal(150.50m, first.Batch.TotalCredit);
        Assert.Single(db.AccountingBatches);
    }
}
