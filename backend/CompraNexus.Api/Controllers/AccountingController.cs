using CompraNexus.Api.Contracts;
using CompraNexus.Api.Data;
using CompraNexus.Api.Domain;
using CompraNexus.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CompraNexus.Api.Controllers;

[ApiController]
[Route("api/accounting")]
public sealed class AccountingController(CompraNexusDbContext db, IAccountingGateway gateway) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var batches = await db.AccountingBatches.AsNoTracking()
            .Include(b => b.Entries)
            .Include(b => b.PurchaseOrder).ThenInclude(o => o.Supplier)
            .OrderByDescending(b => b.Id)
            .ToListAsync(ct);

        return Ok(new
        {
            configured = gateway.Configured,
            config = gateway.GetConfigStatus(),
            batches = batches.Select(AccountingGateway.ToBatchView).ToList(),
        });
    }

    [HttpGet("config")]
    public ActionResult<AccountingConfigStatusView> Config() => Ok(gateway.GetConfigStatus());

    [Authorize(Roles = "Administrador,Contabilidad")]
    [HttpGet("preflight/{purchaseOrderId:int}")]
    public async Task<ActionResult<AccountingPreflightView>> Preflight(int purchaseOrderId, CancellationToken ct)
    {
        try
        {
            return Ok(await gateway.PreflightAsync(purchaseOrderId, ct));
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }

    [Authorize(Roles = "Administrador,Contabilidad")]
    [HttpGet("remote-catalog")]
    public async Task<ActionResult<RemoteCatalogView>> RemoteCatalog(CancellationToken ct) =>
        Ok(await gateway.FetchRemoteCatalogAsync(ct));

    [Authorize(Roles = "Administrador,Contabilidad")]
    [HttpGet("verify/{numeroAsiento:int}")]
    public async Task<ActionResult<RemoteVerificationView>> Verify(int numeroAsiento, CancellationToken ct)
    {
        if (numeroAsiento <= 0) return BadRequest(new { message = "El número de asiento debe ser mayor que cero." });
        return Ok(await gateway.VerifyRemoteEntryAsync(numeroAsiento, ct));
    }

    [Authorize(Roles = "Administrador,Contabilidad")]
    [HttpPost("batches/{id:int}/retry")]
    public async Task<ActionResult<AccountingSendResult>> RetryBatch(int id, CancellationToken ct)
    {
        if (!gateway.RemotePostingEnabled)
            return BadRequest(new { message = "Envío deshabilitado hasta validar las cuentas y habilitarlo en .env." });
        try
        {
            return Ok(await gateway.RetryBatchAsync(id, ct));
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

    [Authorize(Roles = "Administrador,Contabilidad")]
    [HttpPost("retry")]
    public async Task<IActionResult> Retry(CancellationToken ct)
    {
        if (!gateway.RemotePostingEnabled)
            return BadRequest(new { message = "Envío deshabilitado hasta validar las cuentas y habilitarlo en .env." });
        var (sent, remaining, rejected) = await gateway.RetryPendingAsync(ct);
        return Ok(new { sent, remaining, rejected });
    }
}

[ApiController]
[Route("api/dashboard")]
public sealed class DashboardController(CompraNexusDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<DashboardCounts>> Get(CancellationToken ct) => Ok(new DashboardCounts(
        Departments: await db.Departments.CountAsync(x => x.Status == "Activo", ct),
        Articles: await db.Articles.CountAsync(x => x.Status == "Activo", ct),
        Suppliers: await db.Suppliers.CountAsync(x => x.Status == "Activo", ct),
        Orders: await db.PurchaseOrders.CountAsync(ct),
        ReceivedOrders: await db.PurchaseOrders.CountAsync(x => x.Status == OrderRules.Received, ct),
        AccountedOrders: await db.PurchaseOrders.CountAsync(x => x.Status == OrderRules.Accounted, ct),
        PendingAccountingBatches: await db.AccountingBatches.CountAsync(
            x => x.Status == AccountingStatus.Pending || x.Status == AccountingStatus.Error, ct)));
}
