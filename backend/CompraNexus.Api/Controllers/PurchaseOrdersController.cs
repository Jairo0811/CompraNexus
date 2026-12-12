using CompraNexus.Api.Contracts;
using CompraNexus.Api.Data;
using CompraNexus.Api.Domain;
using CompraNexus.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CompraNexus.Api.Controllers;

[ApiController]
[Route("api/purchase-orders")]
public sealed class PurchaseOrdersController(CompraNexusDbContext db, IAccountingGateway accounting) : ControllerBase
{
    private IQueryable<PurchaseOrder> Orders => db.PurchaseOrders.AsNoTracking()
        .Include(x => x.Department)
        .Include(x => x.Employee)
        .Include(x => x.Supplier)
        .Include(x => x.AccountingBatch)
        .Include(x => x.Lines).ThenInclude(x => x.Article)
        .Include(x => x.Lines).ThenInclude(x => x.UnitMeasure);

    private static PurchaseOrderView ToView(PurchaseOrder o, IReadOnlyDictionary<int, string> invTypeNames) => new(
        o.Id,
        o.Number,
        o.OrderDate,
        o.Status,
        o.DepartmentId,
        o.Department.Name,
        o.EmployeeId,
        o.Employee.Name,
        o.SupplierId,
        o.Supplier.CommercialName,
        o.Lines.Sum(x => x.Quantity * x.UnitCost),
        o.CreatedAtUtc,
        o.ApprovedAtUtc,
        o.ReceivedAtUtc,
        o.AccountedAtUtc,
        o.CancelledAtUtc,
        o.AccountingBatch?.Status,
        o.AccountingBatch?.ExternalEntryNumber,
        o.Lines.Select(l => new PurchaseOrderLineView(
            l.Id,
            l.ArticleId,
            l.Article.Description,
            l.UnitMeasureId,
            l.UnitMeasure.Description,
            l.Article.InventoryTypeId,
            invTypeNames.TryGetValue(l.Article.InventoryTypeId, out var name) ? name : $"Tipo {l.Article.InventoryTypeId}",
            l.Article.Stock,
            l.Quantity,
            l.UnitCost)).ToList());

    [HttpGet]
    public async Task<ActionResult<List<PurchaseOrderView>>> List(
        [FromQuery] int? departmentId,
        [FromQuery] int? employeeId,
        [FromQuery] int? supplierId,
        [FromQuery] string? status,
        [FromQuery] DateOnly? dateFrom,
        [FromQuery] DateOnly? dateTo,
        [FromQuery] string? search)
    {
        var q = Orders;
        if (departmentId > 0) q = q.Where(x => x.DepartmentId == departmentId);
        if (employeeId > 0) q = q.Where(x => x.EmployeeId == employeeId);
        if (supplierId > 0) q = q.Where(x => x.SupplierId == supplierId);
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status);
        if (dateFrom.HasValue) q = q.Where(x => x.OrderDate >= dateFrom.Value);
        if (dateTo.HasValue) q = q.Where(x => x.OrderDate <= dateTo.Value);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            q = q.Where(x => x.Number.Contains(term) || x.Supplier.CommercialName.Contains(term));
        }

        var invTypes = await db.InventoryTypes.AsNoTracking().ToDictionaryAsync(t => t.Id, t => t.Name);
        var list = await q.OrderByDescending(x => x.OrderDate).ThenByDescending(x => x.Id).ToListAsync();
        return Ok(list.Select(o => ToView(o, invTypes)).ToList());
    }

    [HttpGet("{id:int}")]
    public async Task<ActionResult<PurchaseOrderView>> Get(int id)
    {
        var order = await Orders.FirstOrDefaultAsync(x => x.Id == id);
        if (order is null) return NotFound();
        var invTypes = await db.InventoryTypes.AsNoTracking().ToDictionaryAsync(t => t.Id, t => t.Name);
        return Ok(ToView(order, invTypes));
    }

    [Authorize(Roles = "Administrador,Compras")]
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] PurchaseOrderInput input)
    {
        if (!OrderRules.CanCreateAs(input.Status))
            return BadRequest(new { message = "Una orden nueva solo puede crearse como Borrador o Aprobada." });
        var error = await ValidateInput(input);
        if (error is not null) return BadRequest(new { message = error });
        var number = input.Number.Trim();
        if (await db.PurchaseOrders.AnyAsync(x => x.Number == number))
            return Conflict(new { message = "El número de orden ya existe." });

        var now = DateTimeOffset.UtcNow;
        var order = new PurchaseOrder
        {
            CreatedAtUtc = now,
            ApprovedAtUtc = input.Status == OrderRules.Approved ? now : null,
        };
        Apply(order, input);
        db.PurchaseOrders.Add(order);
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateException) { return Conflict(new { message = "Número duplicado o datos relacionados inválidos." }); }
        return CreatedAtAction(nameof(Get), new { id = order.Id }, new { id = order.Id });
    }

    [Authorize(Roles = "Administrador,Compras")]
    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, [FromBody] PurchaseOrderInput input)
    {
        var order = await db.PurchaseOrders
            .Include(x => x.Lines)
            .Include(x => x.AccountingBatch)
            .FirstOrDefaultAsync(x => x.Id == id);
        if (order is null) return NotFound();
        if (order.AccountingBatch is not null)
            return Conflict(new { message = "La orden ya tiene registro contable; no puede editarse." });
        if (!OrderRules.CanEdit(order.Status))
            return Conflict(new { message = $"Solo se pueden editar órdenes en estado {OrderRules.Draft}. Estado actual: {order.Status}." });
        if (!OrderRules.CanTransition(order.Status, input.Status))
            return Conflict(new { message = $"Transición de estado no permitida: {order.Status} → {input.Status}." });

        var error = await ValidateInput(input);
        if (error is not null) return BadRequest(new { message = error });
        var number = input.Number.Trim();
        if (await db.PurchaseOrders.AnyAsync(x => x.Number == number && x.Id != id))
            return Conflict(new { message = "El número de orden ya existe." });

        db.PurchaseOrderLines.RemoveRange(order.Lines);
        order.Lines.Clear();
        Apply(order, input);
        var now = DateTimeOffset.UtcNow;
        if (order.Status == OrderRules.Approved) order.ApprovedAtUtc = now;
        if (order.Status == OrderRules.Cancelled) order.CancelledAtUtc = now;

        try { await db.SaveChangesAsync(); }
        catch (DbUpdateException) { return Conflict(new { message = "Número duplicado o datos relacionados inválidos." }); }
        return NoContent();
    }

    [Authorize(Roles = "Administrador,Compras")]
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        var order = await db.PurchaseOrders
            .Include(x => x.Lines)
            .Include(x => x.AccountingBatch)
            .FirstOrDefaultAsync(x => x.Id == id);
        if (order is null) return NotFound();
        if (!OrderRules.CanDelete(order.Status) || order.AccountingBatch is not null)
            return Conflict(new { message = "Solo se eliminan órdenes en borrador sin registro contable." });
        db.PurchaseOrders.Remove(order);
        await db.SaveChangesAsync();
        return NoContent();
    }

    [Authorize(Roles = "Administrador,Compras")]
    [HttpPost("{id:int}/approve")]
    public async Task<IActionResult> Approve(int id, CancellationToken ct)
    {
        var order = await db.PurchaseOrders.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (order is null) return NotFound();
        if (!OrderRules.CanApprove(order.Status))
            return Conflict(new { message = $"Solo se pueden aprobar órdenes en estado {OrderRules.Draft}. Estado actual: {order.Status}." });
        if (order.Lines.Count == 0 || order.Lines.Sum(l => l.Quantity * l.UnitCost) <= 0)
            return BadRequest(new { message = "La orden debe tener al menos una línea con total mayor que cero." });

        order.Status = OrderRules.Approved;
        order.ApprovedAtUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return Ok(new { order.Id, order.Number, order.Status, order.ApprovedAtUtc });
    }

    [Authorize(Roles = "Administrador,Compras")]
    [HttpPost("{id:int}/receive")]
    public async Task<ActionResult<ReceiveOrderResult>> Receive(int id, CancellationToken ct)
    {
        var order = await db.PurchaseOrders
            .Include(x => x.Lines).ThenInclude(l => l.Article)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (order is null) return NotFound();
        if (!OrderRules.CanReceive(order.Status))
            return Conflict(new { message = $"Solo se pueden recibir órdenes en estado {OrderRules.Approved}. Estado actual: {order.Status}." });

        var adjustments = new List<StockAdjustmentItem>();
        var now = DateTimeOffset.UtcNow;
        var received = false;

        if (db.Database.IsRelational())
        {
            // SQL Server: reclamar una única vez la transición Aprobada -> Recibida
            // y aplicar incrementos ATÓMICOS en el servidor (Stock = Stock + cantidad).
            // Leer Stock en EF y después SaveChanges perdía actualizaciones cuando
            // dos órdenes distintas afectaban al mismo artículo simultáneamente.
            var grouped = order.Lines.GroupBy(l => l.ArticleId)
                .OrderBy(g => g.Key) // Orden estable reduce riesgo de interbloqueos.
                .Select(g => new
                {
                    ArticleId = g.Key,
                    ArticleDescription = g.First().Article.Description,
                    Quantity = g.Sum(l => l.Quantity)
                }).ToArray();

            var strategy = db.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                adjustments.Clear();
                await using var tx = await db.Database.BeginTransactionAsync(ct);

                var claimed = await db.PurchaseOrders
                    .Where(o => o.Id == id && o.Status == OrderRules.Approved)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(o => o.Status, OrderRules.Received)
                        .SetProperty(o => o.ReceivedAtUtc, now), ct);

                if (claimed != 1)
                    return; // Otra solicitud ya recibió/anuló la orden: rollback al salir.

                foreach (var item in grouped)
                {
                    var quantity = item.Quantity;
                    var changed = await db.Articles.Where(a => a.Id == item.ArticleId)
                        .ExecuteUpdateAsync(setters => setters
                            .SetProperty(a => a.Stock, a => a.Stock + quantity), ct);
                    if (changed != 1)
                        throw new DbUpdateConcurrencyException(
                            $"El artículo {item.ArticleId} ya no está disponible para la recepción.");

                    // La fila actualizada sigue bloqueada hasta COMMIT: el saldo
                    // refleja exactamente nuestro incremento aun bajo concurrencia.
                    var newStock = await db.Articles.AsNoTracking()
                        .Where(a => a.Id == item.ArticleId)
                        .Select(a => a.Stock).SingleAsync(ct);
                    adjustments.Add(new StockAdjustmentItem(
                        item.ArticleId, item.ArticleDescription, newStock - quantity, quantity, newStock));
                }

                await tx.CommitAsync(ct);
                received = true;
            });

            if (!received)
                return Conflict(new { message = "La orden ya fue recibida o cambió de estado en otra solicitud. Se evitó duplicar las existencias." });
        }
        else
        {
            // Proveedor InMemory usado únicamente en las pruebas unitarias;
            // SQL Server utiliza siempre la ruta atómica anterior.
            foreach (var group in order.Lines.GroupBy(l => l.ArticleId))
            {
                var article = group.First().Article;
                var quantity = group.Sum(l => l.Quantity);
                var previous = article.Stock;
                article.Stock = checked(previous + quantity);
                adjustments.Add(new StockAdjustmentItem(article.Id, article.Description,
                    previous, quantity, article.Stock));
            }
            order.Status = OrderRules.Received;
            order.ReceivedAtUtc = now;
            await db.SaveChangesAsync(ct);
        }

        return Ok(new ReceiveOrderResult(order.Id, order.Number, OrderRules.Received, now, adjustments));
    }

    [Authorize(Roles = "Administrador,Compras")]
    [HttpPost("{id:int}/cancel")]
    public async Task<IActionResult> Cancel(int id, CancellationToken ct)
    {
        var order = await db.PurchaseOrders.Include(x => x.AccountingBatch).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (order is null) return NotFound();
        if (order.AccountingBatch is not null)
            return Conflict(new { message = "La orden ya tiene registro contable; no puede anularse." });
        if (!OrderRules.CanCancel(order.Status))
            return Conflict(new { message = $"No se puede anular una orden en estado {order.Status}." });

        order.Status = OrderRules.Cancelled;
        order.CancelledAtUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return Ok(new { order.Id, order.Number, order.Status, order.CancelledAtUtc });
    }

    [HttpGet("{id:int}/accounting-preview")]
    public async Task<ActionResult<AccountingPreviewView>> AccountingPreview(int id, CancellationToken ct)
    {
        try
        {
            return Ok(await accounting.BuildPreviewAsync(id, ct));
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }

    [Authorize(Roles = "Administrador,Contabilidad")]
    [HttpPost("{id:int}/accounting")]
    public async Task<ActionResult<AccountingSendResult>> GenerateAccounting(int id, CancellationToken ct)
    {
        try
        {
            var result = await accounting.SendOrderAsync(id, ct);
            return Ok(result);
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    private async Task<string?> ValidateInput(PurchaseOrderInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Number)) return "El número es obligatorio.";
        if (input.Lines is null || input.Lines.Count == 0) return "La orden requiere al menos un artículo.";
        if (input.Lines.Any(l => l.Quantity <= 0 || l.UnitCost <= 0 || l.ArticleId <= 0))
            return "Cantidad y costo unitario deben ser mayores que cero.";
        if (input.Lines.Any(l => decimal.Round(l.UnitCost, 2) != l.UnitCost))
            return "El costo unitario admite como máximo 2 decimales.";
        if (!await db.Departments.AnyAsync(d => d.Id == input.DepartmentId && d.Status == "Activo"))
            return "Departamento no válido.";
        if (!await db.Employees.AnyAsync(e => e.Id == input.EmployeeId && e.DepartmentId == input.DepartmentId && e.Status == "Activo"))
            return "El empleado no pertenece al departamento o está inactivo.";
        if (!await db.Suppliers.AnyAsync(s => s.Id == input.SupplierId && s.Status == "Activo"))
            return "Proveedor no válido.";
        var ids = input.Lines.Select(x => x.ArticleId).Distinct().ToArray();
        if (await db.Articles.CountAsync(a => ids.Contains(a.Id) && a.Status == "Activo") != ids.Length)
            return "Uno o más artículos no existen o están inactivos.";
        return null;
    }

    private void Apply(PurchaseOrder order, PurchaseOrderInput input)
    {
        order.Number = input.Number.Trim();
        order.OrderDate = input.OrderDate;
        order.Status = input.Status;
        order.DepartmentId = input.DepartmentId;
        order.EmployeeId = input.EmployeeId;
        order.SupplierId = input.SupplierId;
        var ids = input.Lines.Select(l => l.ArticleId).Distinct().ToArray();
        var articleUnits = db.Articles.AsNoTracking().Where(a => ids.Contains(a.Id))
            .ToDictionary(a => a.Id, a => a.UnitMeasureId);
        foreach (var line in input.Lines)
            order.Lines.Add(new PurchaseOrderLine
            {
                ArticleId = line.ArticleId,
                UnitMeasureId = articleUnits[line.ArticleId],
                Quantity = line.Quantity,
                UnitCost = line.UnitCost
            });
    }
}
