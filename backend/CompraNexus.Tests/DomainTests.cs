using CompraNexus.Api.Data;
using CompraNexus.Api.Domain;
using CompraNexus.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace CompraNexus.Tests;

public class DomainTests
{
    [Fact]
    public void PurchaseOrderLines_AreLinkedToArticlesAndUnits()
    {
        var o = new PurchaseOrder
        {
            Number = "OC-0001", Status = OrderRules.Draft,
            Lines = [new PurchaseOrderLine { ArticleId = 10, UnitMeasureId = 4, Quantity = 3, UnitCost = 650.50m }]
        };
        Assert.Equal(1951.50m, o.Lines.Sum(x => x.Quantity * x.UnitCost));
        Assert.Equal(OrderRules.Draft, o.Status);
    }

    [Fact]
    public async Task AccountingPreview_BlocksRepeatedDebitCreditAccountAndAcceptsCorrectedConfiguration()
    {
        var options = new DbContextOptionsBuilder<CompraNexusDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new CompraNexusDbContext(options);

        var dep = new Department { Name = "Tecnología" };
        var unit = new UnitMeasure { Description = "Unidad" };
        var sup = new Supplier { TaxId = "101543219", CommercialName = "TechSolutions SRL" };
        var tEquip = new InventoryType { Id = 2, Name = "Inventario Operativo", DebitAccountId = 6, DebitAccountLabel = "6 - Inventario" };
        var tOffice = new InventoryType { Id = 3, Name = "Suministros", DebitAccountId = 50, DebitAccountLabel = "50 - Gastos Generales" };
        db.AddRange(dep, unit, sup, tEquip, tOffice);
        await db.SaveChangesAsync();

        var emp = new Employee { Name = "Carlos", DepartmentId = dep.Id };
        var laptop = new Article { Description = "Laptop", Brand = "Dell", UnitMeasureId = unit.Id, InventoryTypeId = tEquip.Id, Stock = 10 };
        var paper = new Article { Description = "Resma", Brand = "Xerox", UnitMeasureId = unit.Id, InventoryTypeId = tOffice.Id, Stock = 50 };
        db.AddRange(emp, laptop, paper);
        await db.SaveChangesAsync();

        var order = new PurchaseOrder
        {
            Number = "OC-1001", Status = OrderRules.Received,
            OrderDate = new DateOnly(2026, 12, 8),
            DepartmentId = dep.Id, EmployeeId = emp.Id, SupplierId = sup.Id,
            Lines =
            [
                new PurchaseOrderLine { ArticleId = laptop.Id, UnitMeasureId = unit.Id, Quantity = 2, UnitCost = 40000m },
                new PurchaseOrderLine { ArticleId = paper.Id, UnitMeasureId = unit.Id, Quantity = 4, UnitCost = 500m },
            ]
        };
        db.PurchaseOrders.Add(order);
        await db.SaveChangesAsync();

        var gateway = new AccountingGateway(new HttpClient(), new ConfigurationBuilder().Build(), db);
        var preview = await gateway.BuildPreviewAsync(order.Id, CancellationToken.None);

        Assert.False(preview.IsBalanced);
        Assert.False(preview.CanSend);
        Assert.Contains("débito y crédito", preview.BlockReason);
        Assert.Equal(3, preview.Lines.Count);

        // Tras corregir la cuenta DB en el catálogo, el asiento vuelve a ser válido.
        tEquip.DebitAccountId = 80;
        tEquip.DebitAccountLabel = "80 - Compra de Mercancias";
        await db.SaveChangesAsync();
        preview = await gateway.BuildPreviewAsync(order.Id, CancellationToken.None);
        Assert.True(preview.IsBalanced);
        Assert.True(preview.CanSend);
        Assert.Equal(7, preview.AuxiliarySystemId);
        Assert.Equal(82000m, preview.TotalDebit);
        Assert.Equal(82000m, preview.TotalCredit);
        Assert.Equal(3, preview.Lines.Count);
        Assert.Contains(preview.Lines, l => l.Movement == "DB" && l.AccountId == 80 && l.Amount == 80000m);
        Assert.Contains(preview.Lines, l => l.Movement == "DB" && l.AccountId == 50 && l.Amount == 2000m);
        Assert.Contains(preview.Lines, l => l.Movement == "CR" && l.AccountId == 6 && l.Amount == 82000m);
        Assert.Contains("\"sistemaAuxiliarId\": 7", preview.PayloadJson);
    }

    [Fact]
    public async Task DraftOrder_IsNotPostedToAccounting()
    {
        var options = new DbContextOptionsBuilder<CompraNexusDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new CompraNexusDbContext(options);
        var dep = new Department { Name = "Ops" };
        var unit = new UnitMeasure { Description = "Unidad" };
        var sup = new Supplier { TaxId = "101", CommercialName = "Sup" };
        var inv = new InventoryType { Name = "Mercancías", DebitAccountId = 80, DebitAccountLabel = "80 - Compra de Mercancias" };
        db.AddRange(dep, unit, sup, inv);
        await db.SaveChangesAsync();
        var emp = new Employee { Name = "Emp", DepartmentId = dep.Id };
        var art = new Article { Description = "Item", Brand = "X", UnitMeasureId = unit.Id, InventoryTypeId = inv.Id, Stock = 1 };
        db.AddRange(emp, art);
        await db.SaveChangesAsync();
        var order = new PurchaseOrder
        {
            Number = "OC-0002", Status = OrderRules.Draft,
            DepartmentId = dep.Id, EmployeeId = emp.Id, SupplierId = sup.Id,
            Lines = [new PurchaseOrderLine { ArticleId = art.Id, UnitMeasureId = unit.Id, Quantity = 1, UnitCost = 100m }]
        };
        db.PurchaseOrders.Add(order);
        await db.SaveChangesAsync();

        var gateway = new AccountingGateway(new HttpClient(), new ConfigurationBuilder().Build(), db);
        await Assert.ThrowsAsync<InvalidOperationException>(() => gateway.SendOrderAsync(order.Id, CancellationToken.None));
        Assert.Empty(await db.AccountingBatches.ToListAsync());
    }
}
