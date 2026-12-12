using System.Net;
using System.Text;
using CompraNexus.Api.Contracts;
using CompraNexus.Api.Controllers;
using CompraNexus.Api.Data;
using CompraNexus.Api.Domain;
using CompraNexus.Api.Services;
using CompraNexus.Tests.Fakes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace CompraNexus.Tests;

public class AccountingGatewayTests
{
    private sealed record Arrangement(CompraNexusDbContext Db, AccountingGateway Gateway, PurchaseOrder Order);

    private static async Task<Arrangement> ArrangeAsync(
        FakeAccountingHandler handler,
        string? maxAttempts = null,
        bool configured = true)
    {
        var db = new CompraNexusDbContext(new DbContextOptionsBuilder<CompraNexusDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

        var settings = new Dictionary<string, string?>
        {
            ["Accounting:AuxiliarySystemId"] = "7",
            ["Accounting:DefaultDebitAccountId"] = "80",
            ["Accounting:AccountsPayableAccountId"] = "82",
        };
        if (configured)
        {
            settings["Accounting:BaseUrl"] = "https://contabilidad-simulada.test";
            settings["Accounting:ApiKey"] = "test-api-key-123";
        }
        if (maxAttempts is not null) settings["Accounting:MaxAttempts"] = maxAttempts;

        var config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

        var invType = new InventoryType { Name = "Mercancías", DebitAccountId = 80, DebitAccountLabel = "80 - Compra de Mercancias" };
        var dep = new Department { Name = "Tecnología" };
        var unit = new UnitMeasure { Description = "Unidad" };
        var sup = new Supplier { TaxId = "101543219", CommercialName = "TechSolutions SRL" };
        db.AddRange(invType, dep, unit, sup);
        await db.SaveChangesAsync();

        var emp = new Employee { Name = "Carlos", DepartmentId = dep.Id };
        var art = new Article { Description = "Laptop", Brand = "Dell", UnitMeasureId = unit.Id, InventoryTypeId = invType.Id, Stock = 10 };
        db.AddRange(emp, art);
        await db.SaveChangesAsync();

        var order = new PurchaseOrder
        {
            Number = "OC-3001",
            Status = OrderRules.Received,
            OrderDate = new DateOnly(2026, 12, 8),
            DepartmentId = dep.Id,
            EmployeeId = emp.Id,
            SupplierId = sup.Id,
            Lines = [new PurchaseOrderLine { ArticleId = art.Id, UnitMeasureId = unit.Id, Quantity = 2, UnitCost = 75.25m }]
        };
        db.PurchaseOrders.Add(order);
        await db.SaveChangesAsync();

        var gateway = new AccountingGateway(new HttpClient(handler), config, db);
        return new Arrangement(db, gateway, order);
    }

    [Fact]
    public async Task SendOrder_Created201_SendsAtomicBatchWithApiKeyAndMarksOrderAccounted()
    {
        var handler = FakeAccountingHandler.CreatedBatch(numeroAsiento: 77, total: 150.50m);
        var a = await ArrangeAsync(handler);

        var result = await a.Gateway.SendOrderAsync(a.Order.Id, CancellationToken.None);

        Assert.True(result.Configured);
        Assert.False(result.AlreadySent);
        Assert.Equal(AccountingStatus.Sent, result.Batch.Status);
        Assert.Equal(201, result.Batch.HttpStatusCode);
        Assert.Equal(77, result.Batch.ExternalEntryNumber);
        Assert.Equal(1, handler.Calls);
        Assert.Equal("https://contabilidad-simulada.test/api/v1/public/entradas-contables/lote", handler.Urls[0]);
        Assert.Equal("test-api-key-123", handler.ApiKeys[0]);
        Assert.Contains("\"sistemaAuxiliarId\": 7", handler.Bodies[0]);
        Assert.Contains("\"cuentaContableId\": 80", handler.Bodies[0]);
        Assert.Contains("\"cuentaContableId\": 82", handler.Bodies[0]);
        Assert.Contains("\"tipoMovimiento\": \"DB\"", handler.Bodies[0]);
        Assert.Contains("\"tipoMovimiento\": \"CR\"", handler.Bodies[0]);
        Assert.All(result.Batch.Lines, l =>
        {
            Assert.NotNull(l.ExternalLineId);
            Assert.Equal(150.50m, l.PostBalance);
        });

        var refreshedOrder = await a.Db.PurchaseOrders.SingleAsync();
        Assert.Equal(OrderRules.Accounted, refreshedOrder.Status);
        Assert.NotNull(refreshedOrder.AccountedAtUtc);
    }

    [Fact]
    public async Task SendOrder_Idempotent_NeverCallsWsTwiceAfterSent()
    {
        var handler = FakeAccountingHandler.CreatedBatch(numeroAsiento: 88, total: 150.50m);
        var a = await ArrangeAsync(handler);

        var first = await a.Gateway.SendOrderAsync(a.Order.Id, CancellationToken.None);
        var second = await a.Gateway.SendOrderAsync(a.Order.Id, CancellationToken.None);

        Assert.False(first.AlreadySent);
        Assert.True(second.AlreadySent);
        Assert.Equal(88, second.Batch.ExternalEntryNumber);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task SendOrder_ServerError_RequiresReviewAndForbidsBlindRetry()
    {
        var handler = FakeAccountingHandler.Always(HttpStatusCode.InternalServerError, "error temporal");
        var a = await ArrangeAsync(handler);

        var first = await a.Gateway.SendOrderAsync(a.Order.Id, CancellationToken.None);

        Assert.Equal(AccountingStatus.RequiresReview, first.Batch.Status);
        Assert.Equal(500, first.Batch.HttpStatusCode);
        Assert.Equal(1, first.Batch.Attempts);
        Assert.Null(first.Batch.ExternalEntryNumber);
        Assert.Equal(OrderRules.Received, a.Db.PurchaseOrders.Single().Status);
        Assert.False((await a.Gateway.BuildPreviewAsync(a.Order.Id, CancellationToken.None)).CanSend);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => a.Gateway.RetryBatchAsync(first.Batch.Id, CancellationToken.None));
        var massRetry = await a.Gateway.RetryPendingAsync(CancellationToken.None);
        Assert.Equal(0, massRetry.Sent);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task SendOrder_Timeout_RequiresReviewAndNeverRetries()
    {
        var handler = FakeAccountingHandler.Timeout();
        var a = await ArrangeAsync(handler);

        var result = await a.Gateway.SendOrderAsync(a.Order.Id, CancellationToken.None);

        Assert.Equal(AccountingStatus.RequiresReview, result.Batch.Status);
        Assert.Null(result.Batch.HttpStatusCode);
        Assert.Contains("Timeout", result.Batch.ErrorMessage);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => a.Gateway.SendOrderAsync(a.Order.Id, CancellationToken.None));
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "{}")]
    [InlineData(HttpStatusCode.Accepted, """{"numeroAsiento":75}""")]
    [InlineData(HttpStatusCode.Created, "{}")]
    [InlineData(HttpStatusCode.Created, """{"numeroAsiento":0,"cantidad":2,"totalDebitos":150.50,"totalCreditos":150.50}""")]
    [InlineData(HttpStatusCode.Created, """{"numeroAsiento":77,"cantidad":2,"totalDebitos":140.50,"totalCreditos":140.50}""")]
    [InlineData(HttpStatusCode.Created, """{"numeroAsiento":77,"cantidad":1,"totalDebitos":150.50,"totalCreditos":150.50}""")]
    public async Task SendOrder_UnverifiedSuccess_DoesNotMarkOrderAccountedOrRetry(
        HttpStatusCode responseCode, string responseBody)
    {
        var handler = FakeAccountingHandler.Always(responseCode, responseBody);
        var a = await ArrangeAsync(handler);
        var result = await a.Gateway.SendOrderAsync(a.Order.Id, CancellationToken.None);

        Assert.Equal(AccountingStatus.RequiresReview, result.Batch.Status);
        Assert.Equal(OrderRules.Received, a.Db.PurchaseOrders.Single().Status);
        Assert.Null(a.Db.PurchaseOrders.Single().AccountedAtUtc);
        Assert.Equal(1, handler.Calls);
        Assert.False((await a.Gateway.BuildPreviewAsync(a.Order.Id, CancellationToken.None)).CanSend);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => a.Gateway.SendOrderAsync(a.Order.Id, CancellationToken.None));
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.RequestTimeout)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.BadGateway)]
    public async Task SendOrder_AmbiguousHttpStatus_RequiresManualReview(HttpStatusCode code)
    {
        var handler = FakeAccountingHandler.Always(code);
        var a = await ArrangeAsync(handler);
        var result = await a.Gateway.SendOrderAsync(a.Order.Id, CancellationToken.None);
        Assert.Equal(AccountingStatus.RequiresReview, result.Batch.Status);
        Assert.Equal(OrderRules.Received, a.Db.PurchaseOrders.Single().Status);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task SendOrder_RejectedResponse_RetriesOnlyWithinMaxAttempts()
    {
        var handler = FakeAccountingHandler.Always(HttpStatusCode.BadRequest, """{"mensaje":"Cuenta inválida"}""");
        var a = await ArrangeAsync(handler, maxAttempts: "2");

        var first = await a.Gateway.SendOrderAsync(a.Order.Id, CancellationToken.None);
        Assert.Equal(AccountingStatus.Rejected, first.Batch.Status);
        Assert.Equal(1, first.Batch.Attempts);

        var retry = await a.Gateway.RetryBatchAsync(first.Batch.Id, CancellationToken.None);
        Assert.Equal(AccountingStatus.Rejected, retry.Batch.Status);
        Assert.Equal(2, retry.Batch.Attempts);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => a.Gateway.RetryBatchAsync(first.Batch.Id, CancellationToken.None));
        Assert.Equal(2, handler.Calls);
        Assert.False((await a.Gateway.BuildPreviewAsync(a.Order.Id, CancellationToken.None)).CanSend);
    }

    [Fact]
    public async Task SendOrder_LegacyErrorBatch_RequiresManualReviewBeforeRetry()
    {
        var handler = FakeAccountingHandler.CreatedBatch();
        var a = await ArrangeAsync(handler);
        a.Db.AccountingBatches.Add(new AccountingBatch
        {
            PurchaseOrderId = a.Order.Id,
            Status = AccountingStatus.Error,
            Attempts = 1,
            Description = "Resultado externo anterior sin confirmar",
        });
        await a.Db.SaveChangesAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => a.Gateway.SendOrderAsync(a.Order.Id, CancellationToken.None));
        Assert.Equal(0, handler.Calls);
        Assert.False((await a.Gateway.BuildPreviewAsync(a.Order.Id, CancellationToken.None)).CanSend);
    }

    [Fact]
    public async Task SendOrder_Unconfigured_PreparesLocalBatchWithoutCallingWs()
    {
        var handler = FakeAccountingHandler.CreatedBatch();
        var a = await ArrangeAsync(handler, configured: false);

        var result = await a.Gateway.SendOrderAsync(a.Order.Id, CancellationToken.None);

        Assert.Equal(AccountingStatus.Pending, result.Batch.Status);
        Assert.Equal(0, result.Batch.Attempts);
        Assert.Equal(0, handler.Calls);
        Assert.Equal(OrderRules.Received, a.Db.PurchaseOrders.Single().Status);
    }

    [Fact]
    public async Task SendOrder_BadRequest400_ParsesErrorPublicoDtoAndMarksRejected()
    {
        var errorJson = """{"mensaje":"Asiento inválido","errores":["La cuenta 80 no permite movimientos"]}""";
        var handler = FakeAccountingHandler.Always(HttpStatusCode.BadRequest, errorJson);
        var a = await ArrangeAsync(handler);

        var result = await a.Gateway.SendOrderAsync(a.Order.Id, CancellationToken.None);

        Assert.Equal(AccountingStatus.Rejected, result.Batch.Status);
        Assert.Equal(400, result.Batch.HttpStatusCode);
        Assert.Contains("Asiento inválido", result.Batch.ErrorMessage);
        Assert.Contains("La cuenta 80 no permite movimientos", result.Batch.ErrorMessage);
        Assert.Contains("Asiento inválido", result.Batch.ResponsePayloadJson);
    }

    [Fact]
    public async Task RetryEndpoint_IgnoresRejectedBatches()
    {
        var errorJson = """{"mensaje":"Rechazado","errores":["Cuenta inválida"]}""";
        var handler = FakeAccountingHandler.Always(HttpStatusCode.BadRequest, errorJson);
        var a = await ArrangeAsync(handler);
        await a.Gateway.SendOrderAsync(a.Order.Id, CancellationToken.None);

        var controller = new AccountingController(a.Db, a.Gateway);
        var res = Assert.IsType<OkObjectResult>(await controller.Retry(CancellationToken.None));
        Assert.NotNull(res.Value);
        Assert.Equal(1, handler.Calls); // El lote rechazado no se reintentó en lote masivo
    }

    [Fact]
    public async Task FetchRemoteCatalog_AndVerifyEntry_CallSwaggerGetEndpoints()
    {
        var handler = new FakeAccountingHandler((req, _) =>
        {
            var path = req.RequestUri!.PathAndQuery;
            var body = path switch
            {
                "/api/v1/public/sistemas-auxiliares" => """[{"id":7,"nombre":"Compras"}]""",
                "/api/v1/public/cuentas-contables" => """[{"id":80,"descripcion":"Compra de Mercancias","tipoCuenta":"Costos","origen":"DB","balance":1000}]""",
                "/api/v1/public/entradas-contables?numeroAsiento=77" => """[{"id":101,"numeroAsiento":77,"descripcion":"OC-3001","sistemaAuxiliarId":7,"sistemaAuxiliarNombre":"Compras","cuentaContableId":80,"cuentaContableDescripcion":"Compra de Mercancias","tipoMovimiento":"DB","fechaAsiento":"2026-12-08","monto":150.5,"estado":true,"balanceCuenta":1150.5}]""",
                _ => "[]"
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        });
        var a = await ArrangeAsync(handler);

        var catalog = await a.Gateway.FetchRemoteCatalogAsync(CancellationToken.None);
        Assert.True(catalog.Connected);
        Assert.Single(catalog.AuxiliarySystems);
        Assert.Equal(7, catalog.AuxiliarySystems[0].Id);
        Assert.Single(catalog.Accounts);
        Assert.Equal(80, catalog.Accounts[0].Id);

        var verify = await a.Gateway.VerifyRemoteEntryAsync(77, CancellationToken.None);
        Assert.True(verify.Connected);
        Assert.Equal(77, verify.NumeroAsiento);
        Assert.Single(verify.Entries);
        Assert.Equal("Compras", verify.Entries[0].SistemaAuxiliarNombre);
    }

    [Fact]
    public async Task RetryEndpoint_RequiresConfiguredService()
    {
        var a = await ArrangeAsync(FakeAccountingHandler.Always(HttpStatusCode.OK), configured: false);
        Assert.IsType<BadRequestObjectResult>(await new AccountingController(a.Db, a.Gateway).Retry(CancellationToken.None));
    }
}
