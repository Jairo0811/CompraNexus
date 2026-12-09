using CompraNexus.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace CompraNexus.Api.Data;

public static class DevelopmentSeed
{
    public static async Task RunAsync(CompraNexusDbContext db)
    {
        // 1. Tipos de inventario alineados al catálogo oficial de Contabilidad (Permite Mov = S)
        var defaultTypes = new[]
        {
            new InventoryType { Name = "Mercancías Comerciales", DebitAccountId = 80, DebitAccountLabel = "80 - Compra de Mercancias" },
            new InventoryType { Name = "Inventario Operativo y Equipos", DebitAccountId = 6, DebitAccountLabel = "6 - Inventario" },
            new InventoryType { Name = "Suministros y Gastos de Oficina", DebitAccountId = 50, DebitAccountLabel = "50 - Gastos Generales" },
        };
        foreach (var item in defaultTypes)
            if (!await db.InventoryTypes.AnyAsync(x => x.Name == item.Name))
                db.InventoryTypes.Add(item);
        await db.SaveChangesAsync();

        // Si ya existen departamentos, solo aseguramos el catálogo de tipos de inventario.
        if (await db.Departments.AnyAsync()) return;

        var invMerchandise = await db.InventoryTypes.SingleAsync(x => x.Name == "Mercancías Comerciales");
        var invEquipment = await db.InventoryTypes.SingleAsync(x => x.Name == "Inventario Operativo y Equipos");
        var invSupplies = await db.InventoryTypes.SingleAsync(x => x.Name == "Suministros y Gastos de Oficina");

        var tech = new Department { Name = "Tecnología" };
        var ops = new Department { Name = "Operaciones" };
        var admin = new Department { Name = "Administración y Finanzas" };
        var maint = new Department { Name = "Mantenimiento" };

        var unit = new UnitMeasure { Description = "Unidad" };
        var box = new UnitMeasure { Description = "Caja" };
        var pack = new UnitMeasure { Description = "Paquete" };
        var ream = new UnitMeasure { Description = "Resma" };

        var techSup = new Supplier { TaxId = "101543219", CommercialName = "TechSolutions Dominicana SRL" };
        var indSup = new Supplier { TaxId = "130987654", CommercialName = "Suministros Industriales del Caribe" };
        var offSup = new Supplier { TaxId = "101876543", CommercialName = "Papelería Empresarial RD" };

        db.AddRange(tech, ops, admin, maint, unit, box, pack, ream, techSup, indSup, offSup);
        await db.SaveChangesAsync();

        var empCarlos = new Employee { Name = "Carlos Méndez", DepartmentId = tech.Id };
        var empLaura = new Employee { Name = "Laura Pérez", DepartmentId = tech.Id };
        var empMiguel = new Employee { Name = "Miguel Santos", DepartmentId = ops.Id };
        var empAna = new Employee { Name = "Ana Gómez", DepartmentId = admin.Id };
        var empRoberto = new Employee { Name = "Roberto Díaz", DepartmentId = maint.Id };

        var laptop = new Article { Description = "Laptop Empresarial 14\"", Brand = "Dell", UnitMeasureId = unit.Id, InventoryTypeId = invEquipment.Id, Stock = 10 };
        var monitor = new Article { Description = "Monitor IPS 27\"", Brand = "LG", UnitMeasureId = unit.Id, InventoryTypeId = invEquipment.Id, Stock = 15 };
        var server = new Article { Description = "Servidor Rack 1U", Brand = "HP Enterprise", UnitMeasureId = unit.Id, InventoryTypeId = invMerchandise.Id, Stock = 3 };
        var paper = new Article { Description = "Resma Papel Carta 75g", Brand = "Xerox", UnitMeasureId = ream.Id, InventoryTypeId = invSupplies.Id, Stock = 50 };
        var toner = new Article { Description = "Tóner Láser Negro", Brand = "HP", UnitMeasureId = box.Id, InventoryTypeId = invSupplies.Id, Stock = 8 };
        var tools = new Article { Description = "Kit de Herramientas Técnicas", Brand = "Stanley", UnitMeasureId = pack.Id, InventoryTypeId = invMerchandise.Id, Stock = 12 };

        db.AddRange(empCarlos, empLaura, empMiguel, empAna, empRoberto, laptop, monitor, server, paper, toner, tools);
        await db.SaveChangesAsync();

        if (!await db.PurchaseOrders.AnyAsync())
        {
            var today = DateOnly.FromDateTime(DateTime.Today);
            var now = DateTimeOffset.UtcNow;

            // Orden lista en estado Aprobada para demostrar Recepción (+Stock) y Contabilización en vivo.
            db.PurchaseOrders.Add(new PurchaseOrder
            {
                Number = "OC-2026-0001",
                OrderDate = today,
                Status = OrderRules.Approved,
                DepartmentId = tech.Id,
                EmployeeId = empCarlos.Id,
                SupplierId = techSup.Id,
                CreatedAtUtc = now.AddHours(-2),
                ApprovedAtUtc = now.AddHours(-1),
                Lines =
                [
                    new PurchaseOrderLine { ArticleId = laptop.Id, UnitMeasureId = unit.Id, Quantity = 2, UnitCost = 42500.00m },
                    new PurchaseOrderLine { ArticleId = paper.Id, UnitMeasureId = ream.Id, Quantity = 5, UnitCost = 450.00m },
                ]
            });

            // Orden en Borrador para demostrar edición, aprobación o anulación en vivo.
            db.PurchaseOrders.Add(new PurchaseOrder
            {
                Number = "OC-2026-0002",
                OrderDate = today.AddDays(-1),
                Status = OrderRules.Draft,
                DepartmentId = ops.Id,
                EmployeeId = empMiguel.Id,
                SupplierId = indSup.Id,
                CreatedAtUtc = now.AddDays(-1),
                Lines =
                [
                    new PurchaseOrderLine { ArticleId = tools.Id, UnitMeasureId = pack.Id, Quantity = 4, UnitCost = 3200.00m },
                ]
            });

            await db.SaveChangesAsync();
        }
    }
}
