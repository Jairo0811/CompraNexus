using System.Net.Http.Json;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using CompraNexus.Api.Contracts;
using CompraNexus.Api.Data;
using CompraNexus.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace CompraNexus.Api.Services;

public sealed class AccountingGateway : IAccountingGateway
{
    private const string BatchPath = "/api/v1/public/entradas-contables/lote";
    private const string EntriesPath = "/api/v1/public/entradas-contables";
    private const string AccountsPath = "/api/v1/public/cuentas-contables";
    private const string SystemsPath = "/api/v1/public/sistemas-auxiliares";

    private static readonly SemaphoreSlim Gate = new(1, 1);

    private static readonly JsonSerializerOptions PrettyJson = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonSerializerOptions WireJson = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly HttpClient _client;
    private readonly CompraNexusDbContext _db;
    private readonly AccountingOptions _options;

    public AccountingGateway(HttpClient client, IConfiguration configuration, CompraNexusDbContext db)
    {
        _client = client;
        _db = db;
        _options = new AccountingOptions();
        configuration.GetSection(AccountingOptions.SectionName).Bind(_options);
        if (_options.AuxiliarySystemId <= 0) _options.AuxiliarySystemId = 7;
        if (_options.DefaultDebitAccountId <= 0) _options.DefaultDebitAccountId = 80;
        if (_options.AccountsPayableAccountId <= 0) _options.AccountsPayableAccountId = 6;
        if (_options.TimeoutSeconds <= 0) _options.TimeoutSeconds = 60;
        if (_options.MaxAttempts <= 0) _options.MaxAttempts = 5;
    }

    public bool Configured => _options.IsConfigured;
    public bool RemotePostingEnabled => Configured && _options.EnableRemotePosting;

    public AccountingConfigStatusView GetConfigStatus() => new(
        Configured,
        _options.EffectiveBaseUrl,
        !string.IsNullOrWhiteSpace(_options.ApiKey),
        _options.AuxiliarySystemId,
        _options.DefaultDebitAccountId,
        _options.AccountsPayableAccountId,
        _options.AccountsPayableAccountLabel,
        _options.TimeoutSeconds,
        _options.MaxAttempts,
        RemotePostingEnabled);

    public async Task<AccountingPreviewView> BuildPreviewAsync(int purchaseOrderId, CancellationToken ct)
    {
        var order = await LoadOrderForAccountingAsync(purchaseOrderId, asNoTracking: true, ct)
            ?? throw new KeyNotFoundException("Orden de compra no encontrada.");

        var existing = await _db.AccountingBatches.AsNoTracking()
            .Include(b => b.Entries)
            .Include(b => b.PurchaseOrder).ThenInclude(o => o.Supplier)
            .FirstOrDefaultAsync(b => b.PurchaseOrderId == purchaseOrderId, ct);

        if (existing is not null && existing.Status == AccountingStatus.Sent)
        {
            var existingView = ToBatchView(existing);
            return new AccountingPreviewView(
                order.Id, order.Number, order.Status,
                CanSend: false,
                BlockReason: $"Esta orden ya fue contabilizada con el asiento externo #{existing.ExternalEntryNumber}.",
                Configured,
                existing.AuxiliarySystemId,
                existing.Description,
                existing.EntryDate,
                existing.TotalDebit,
                existing.TotalCredit,
                existing.TotalDebit == existing.TotalCredit && existing.TotalDebit > 0,
                existing.RequestPayloadJson ?? "{}",
                existingView.Lines,
                existingView,
                RemotePostingEnabled);
        }

        var draft = await BuildDraftAsync(order, ct);
        var (canSend, blockReason) = EvaluateEligibility(order, existing, draft);

        return new AccountingPreviewView(
            order.Id,
            order.Number,
            order.Status,
            canSend,
            blockReason,
            Configured,
            draft.Payload.SistemaAuxiliarId,
            draft.Payload.Descripcion,
            order.OrderDate,
            draft.TotalDebit,
            draft.TotalCredit,
            draft.IsBalanced,
            draft.PayloadJson,
            draft.Lines.Select((l, i) => new AccountingLineView(
                i + 1, Guid.Empty, l.InventoryTypeId, l.InventoryTypeName, l.AccountId, l.AccountLabel,
                l.Movement, l.Description, order.OrderDate, l.Amount, AccountingStatus.Pending, null, null)).ToList(),
            existing is null ? null : ToBatchView(existing),
            RemotePostingEnabled);
    }

    /// <summary>Consulta los catálogos del WS por GET. No transmite asientos ni escribe en SQL.</summary>
    public async Task<AccountingPreflightView> PreflightAsync(int purchaseOrderId, CancellationToken ct)
    {
        var order = await LoadOrderForAccountingAsync(purchaseOrderId, asNoTracking: true, ct)
            ?? throw new KeyNotFoundException("Orden de compra no encontrada.");
        var existing = await _db.AccountingBatches.AsNoTracking()
            .FirstOrDefaultAsync(b => b.PurchaseOrderId == purchaseOrderId, ct);
        var draft = await BuildDraftAsync(order, ct);
        var (eligible, reason) = EvaluateEligibility(order, existing, draft);
        return await CheckRemoteCatalogForDraftAsync(order.Id, eligible, reason, draft, ct);
    }

    private async Task<AccountingPreflightView> CheckRemoteCatalogForDraftAsync(
        int purchaseOrderId, bool eligible, string? reason, BatchDraft draft, CancellationToken ct)
    {
        var issues = new List<string>();
        var warnings = new List<string>
        {
            "Confirme manualmente con Contabilidad que cada ID corresponde a la cuenta correcta (especialmente CxP), su naturaleza y sus permisos. El campo origen indica qué movimiento aumenta el balance, no qué movimientos están autorizados."
        };

        if (!eligible) issues.Add(reason ?? "La orden no cumple los requisitos para contabilizar.");
        if (!Configured)
            issues.Add("Falta configurar Accounting:BaseUrl y Accounting:ApiKey.");
        if (!_options.EnableRemotePosting)
            issues.Add("El envío real está deshabilitado. Tras la aprobación manual de cuentas, configure ACCOUNTING_ENABLE_REMOTE_POSTING=true en .env.");

        RemoteCatalogView? catalog = null;
        if (Configured)
        {
            catalog = await FetchRemoteCatalogAsync(ct);
            if (!catalog.Connected)
                issues.Add("No se pudo validar el catálogo del WS: " + (catalog.ErrorMessage ?? "Error de comunicación."));
        }

        string? auxName = null;
        if (catalog is { Connected: true })
        {
            var aux = catalog.AuxiliarySystems.FirstOrDefault(s => s.Id == _options.AuxiliarySystemId);
            if (aux is null)
                issues.Add($"El auxiliar #{_options.AuxiliarySystemId} no aparece en el catálogo del WS.");
            else
                auxName = aux.Nombre;
        }

        var checks = new List<AccountingPreflightAccountView>();
        foreach (var line in draft.Lines.DistinctBy(l => (l.AccountId, l.Movement)))
        {
            var remote = catalog is { Connected: true }
                ? catalog.Accounts.FirstOrDefault(a => a.Id == line.AccountId)
                : null;
            var found = remote is not null;
            checks.Add(new AccountingPreflightAccountView(
                line.AccountId, line.Movement, line.AccountLabel, remote?.Descripcion, found));
            if (catalog is { Connected: true } && !found)
                issues.Add($"La cuenta #{line.AccountId} ({line.Movement}) no aparece entre las cuentas transaccionales del WS.");
        }

        if (draft.Lines.Any(l => l.Movement == "DB" &&
            l.AccountId == _options.AccountsPayableAccountId))
            issues.Add($"La cuenta #{_options.AccountsPayableAccountId} se usa como débito y crédito en la misma orden.");

        return new AccountingPreflightView(
            purchaseOrderId, Configured, RemotePostingEnabled, catalog?.Connected == true,
            issues.Count == 0, _options.AuxiliarySystemId, auxName, checks, issues, warnings);
    }

    public async Task<AccountingSendResult> SendOrderAsync(int purchaseOrderId, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var order = await LoadOrderForAccountingAsync(purchaseOrderId, asNoTracking: false, ct)
                ?? throw new KeyNotFoundException("Orden de compra no encontrada.");

            var batch = await _db.AccountingBatches
                .Include(b => b.Entries)
                .Include(b => b.PurchaseOrder).ThenInclude(o => o.Supplier)
                .FirstOrDefaultAsync(b => b.PurchaseOrderId == purchaseOrderId, ct);

            // Idempotencia estricta: nunca reenviar un asiento ya confirmado por Contabilidad.
            if (batch is not null && batch.Status == AccountingStatus.Sent)
            {
                return new AccountingSendResult(
                    ToBatchView(batch),
                    Configured,
                    AlreadySent: true,
                    $"El asiento de la orden {order.Number} ya fue enviado (Asiento externo #{batch.ExternalEntryNumber}).");
            }

            // Un timeout, 5xx, desconexión o recepción 2xx inválida pueden haberse
            // registrado remotamente. Sin clave de idempotencia/verificación por referencia
            // en el contrato externo, NO es seguro reintentar a ciegas.
            if (batch is not null && (
                batch.Status is AccountingStatus.Sending or AccountingStatus.RequiresReview or AccountingStatus.Error
                || (batch.Status == AccountingStatus.Pending && batch.Attempts > 0)
                || batch.ExternalEntryNumber is > 0))
                throw new InvalidOperationException(
                    "Resultado contable sin confirmación segura. Requiere conciliación manual con Contabilidad antes de cualquier nuevo envío; no se reenviará automáticamente.");

            if (batch is not null && batch.Attempts >= _options.MaxAttempts)
                throw new InvalidOperationException(
                    $"Se alcanzó el límite de {_options.MaxAttempts} intentos de envío para este lote. No se harán más intentos.");

            if (!OrderRules.CanAccount(order.Status))
                throw new InvalidOperationException(
                    $"Solo se pueden contabilizar órdenes en estado {OrderRules.Received}. Estado actual: {order.Status}.");

            var draft = await BuildDraftAsync(order, ct);
            if (draft.Lines.Any(l => l.Movement == "DB" && l.AccountId == _options.AccountsPayableAccountId))
                throw new InvalidOperationException(
                    $"La cuenta {_options.AccountsPayableAccountId} está configurada como débito y crédito en la misma orden. Verifique el catálogo del WS de Contabilidad.");
            if (!draft.IsBalanced || draft.TotalDebit <= 0 || draft.Lines.Count < 2)
                throw new InvalidOperationException("El asiento contable no cumple la partida doble (DB = CR > 0).");

            // Fallar antes de crear/marcar un lote Enviando y antes de cualquier POST.
            if (RemotePostingEnabled)
            {
                var preflight = await CheckRemoteCatalogForDraftAsync(
                    order.Id, true, null, draft, ct);
                if (!preflight.CanSubmitToWs)
                    throw new InvalidOperationException(
                        "Envío detenido por validación de catálogo: " + string.Join(" | ", preflight.Issues));
            }

            if (batch is null)
            {
                batch = CreateBatchEntity(order, draft);
                _db.AccountingBatches.Add(batch);
                try
                {
                    await _db.SaveChangesAsync(ct);
                }
                catch (DbUpdateException)
                {
                    // Otra solicitud concurrente creó el lote primero (índice único por PurchaseOrderId).
                    _db.ChangeTracker.Clear();
                    var concurrent = await _db.AccountingBatches
                        .Include(b => b.Entries)
                        .Include(b => b.PurchaseOrder).ThenInclude(o => o.Supplier)
                        .SingleAsync(b => b.PurchaseOrderId == purchaseOrderId, ct);
                    return new AccountingSendResult(
                        ToBatchView(concurrent),
                        Configured,
                        AlreadySent: concurrent.Status == AccountingStatus.Sent,
                        "El lote contable ya había sido registrado por otra solicitud.");
                }
            }
            else if (batch.Status is AccountingStatus.Pending or AccountingStatus.Rejected)
            {
                // Actualiza cuentas/payload vigentes antes de reintentar un lote no confirmado.
                RefreshBatchFromDraft(batch, order, draft);
                if (batch.Status == AccountingStatus.Rejected)
                {
                    batch.Status = AccountingStatus.Pending;
                }
                await _db.SaveChangesAsync(ct);
            }

            if (!RemotePostingEnabled)
            {
                var message = !Configured
                    ? "Asiento local preparado sin transmisión al WS. Configure URL y clave para consultar el catálogo."
                    : "Asiento local preparado sin transmisión al WS. Verifique las cuentas con Contabilidad y habilite explícitamente ACCOUNTING_ENABLE_REMOTE_POSTING.";
                return new AccountingSendResult(
                    ToBatchView(batch), Configured, AlreadySent: false, message);
            }

            await TransmitBatchLockedAsync(batch, order, ct);
            return new AccountingSendResult(
                ToBatchView(batch),
                Configured: true,
                AlreadySent: false,
                BuildOutcomeMessage(batch));
        }
        finally
        {
            Gate.Release();
        }
    }

    public async Task<AccountingSendResult> RetryBatchAsync(int batchId, CancellationToken ct)
    {
        var batch = await _db.AccountingBatches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == batchId, ct)
            ?? throw new KeyNotFoundException("Lote contable no encontrado.");
        return await SendOrderAsync(batch.PurchaseOrderId, ct);
    }

    public async Task<(int Sent, int Remaining, int Rejected)> RetryPendingAsync(CancellationToken ct)
    {
        if (!RemotePostingEnabled)
            throw new InvalidOperationException("El envío externo está deshabilitado hasta configurar el WS y aprobar el catálogo de cuentas.");

        var retryIds = await _db.AccountingBatches.AsNoTracking()
            .Where(b => b.Status == AccountingStatus.Pending && b.Attempts == 0)
            .OrderBy(b => b.Id)
            .Select(b => b.PurchaseOrderId)
            .ToListAsync(ct);

        var sent = 0;
        var remaining = 0;
        foreach (var orderId in retryIds)
        {
            var batchSnapshot = await _db.AccountingBatches.AsNoTracking()
                .FirstOrDefaultAsync(b => b.PurchaseOrderId == orderId, ct);
            if (batchSnapshot is null || !AccountingStatus.IsRetryable(batchSnapshot.Status, batchSnapshot.Attempts, _options.MaxAttempts))
            {
                remaining++;
                continue;
            }

            var result = await SendOrderAsync(orderId, ct);
            if (result.Batch.Status == AccountingStatus.Sent) sent++;
            else remaining++;
        }

        var rejected = await _db.AccountingBatches.CountAsync(b => b.Status == AccountingStatus.Rejected, ct);
        return (sent, remaining, rejected);
    }

    public async Task<RemoteCatalogView> FetchRemoteCatalogAsync(CancellationToken ct)
    {
        if (!Configured)
        {
            return new RemoteCatalogView(false, null,
                "Configure Accounting:BaseUrl y Accounting:ApiKey para consultar el WS de Contabilidad.",
                [], []);
        }

        try
        {
            using var sysReq = CreateRequest(HttpMethod.Get, SystemsPath);
            using var sysRes = await _client.SendAsync(sysReq, ct);
            var sysBody = await sysRes.Content.ReadAsStringAsync(ct);
            if (!sysRes.IsSuccessStatusCode)
            {
                return new RemoteCatalogView(false, (int)sysRes.StatusCode,
                    ParseErrorMessage((int)sysRes.StatusCode, sysBody), [], []);
            }

            using var accReq = CreateRequest(HttpMethod.Get, AccountsPath);
            using var accRes = await _client.SendAsync(accReq, ct);
            var accBody = await accRes.Content.ReadAsStringAsync(ct);
            if (!accRes.IsSuccessStatusCode)
            {
                return new RemoteCatalogView(false, (int)accRes.StatusCode,
                    ParseErrorMessage((int)accRes.StatusCode, accBody), [], []);
            }

            var systems = JsonSerializer.Deserialize<List<SistemaPublicoDto>>(sysBody, WireJson) ?? [];
            var accounts = JsonSerializer.Deserialize<List<CuentaPublicaDto>>(accBody, WireJson) ?? [];
            return new RemoteCatalogView(true, (int)accRes.StatusCode, null, systems, accounts);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (TaskCanceledException)
        {
            return new RemoteCatalogView(false, null,
                $"Tiempo de espera agotado ({_options.TimeoutSeconds}s). El WS en Azure podría estar iniciando en frío; intente nuevamente.",
                [], []);
        }
        catch (Exception ex)
        {
            return new RemoteCatalogView(false, null, $"Error de conexión con WS Contabilidad: {ex.Message}", [], []);
        }
    }

    public async Task<RemoteVerificationView> VerifyRemoteEntryAsync(int numeroAsiento, CancellationToken ct)
    {
        if (!Configured)
        {
            return new RemoteVerificationView(false, numeroAsiento, null,
                "Configure Accounting:BaseUrl y Accounting:ApiKey para verificar en el WS de Contabilidad.", []);
        }

        try
        {
            using var req = CreateRequest(HttpMethod.Get, $"{EntriesPath}?numeroAsiento={numeroAsiento}");
            using var res = await _client.SendAsync(req, ct);
            var body = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode)
            {
                return new RemoteVerificationView(false, numeroAsiento, (int)res.StatusCode,
                    ParseErrorMessage((int)res.StatusCode, body), []);
            }

            var entries = JsonSerializer.Deserialize<List<EntradaPublicaDto>>(body, WireJson) ?? [];
            return new RemoteVerificationView(true, numeroAsiento, (int)res.StatusCode, null, entries);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (TaskCanceledException)
        {
            return new RemoteVerificationView(false, numeroAsiento, null,
                $"Tiempo de espera agotado ({_options.TimeoutSeconds}s) verificando el asiento #{numeroAsiento}.", []);
        }
        catch (Exception ex)
        {
            return new RemoteVerificationView(false, numeroAsiento, null,
                $"Error consultando el WS de Contabilidad: {ex.Message}", []);
        }
    }

    private async Task TransmitBatchLockedAsync(AccountingBatch batch, PurchaseOrder order, CancellationToken ct)
    {
        batch.Status = AccountingStatus.Sending;
        batch.Attempts++;
        batch.LastAttemptAtUtc = DateTimeOffset.UtcNow;
        batch.ErrorMessage = null;
        await _db.SaveChangesAsync(ct);

        try
        {
            using var req = CreateRequest(HttpMethod.Post, BatchPath);
            req.Content = new StringContent(batch.RequestPayloadJson ?? "{}", Encoding.UTF8, "application/json");
            using var res = await _client.SendAsync(req, ct);
            var rawBody = await res.Content.ReadAsStringAsync(ct);
            var statusCode = (int)res.StatusCode;

            batch.HttpStatusCode = statusCode;
            batch.ResponsePayloadJson = FormatJsonOrRaw(rawBody);

            if (statusCode == 201)
            {
                LoteRegistradoDto? registered = null;
                try { registered = JsonSerializer.Deserialize<LoteRegistradoDto>(rawBody, WireJson); }
                catch (JsonException) { /* Respuesta sin comprobante interpretable: conciliación manual */ }

                // La especificación OpenAPI confirma HTTP 201 + numeroAsiento + totales.
                // No confundir un 2xx de un proxy o un cuerpo incompleto con confirmación.
                if (registered is { NumeroAsiento: > 0 }
                    && registered.Cantidad == batch.Entries.Count
                    && registered.TotalDebitos == batch.TotalDebit
                    && registered.TotalCreditos == batch.TotalCredit)
                {
                    batch.ExternalEntryNumber = registered.NumeroAsiento;
                    batch.Status = AccountingStatus.Sent;
                    batch.SentAtUtc = DateTimeOffset.UtcNow;
                    batch.ErrorMessage = null;

                    ApplyRegisteredEntries(batch, registered.Entradas);
                    order.Status = OrderRules.Accounted;
                    order.AccountedAtUtc = batch.SentAtUtc;
                }
                else
                {
                    // El WS pudo registrar el asiento aun con una respuesta defectuosa.
                    batch.ExternalEntryNumber = registered is { NumeroAsiento: > 0 }
                        ? registered.NumeroAsiento : null;
                    MarkForReview(batch,
                        "HTTP 201 sin comprobante contable válido (número, cantidad o totales). Verifique con Contabilidad antes de reenviar.");
                }
            }
            else if (statusCode is >= 400 and < 500 and not 408 and not 429)
            {
                // El contrato indica rechazo definitivo con 4xx distintos de 408/429.
                batch.Status = AccountingStatus.Rejected;
                batch.ErrorMessage = Truncate(ParseErrorMessage(statusCode, rawBody), 1900);
                foreach (var entry in batch.Entries) entry.Status = AccountingStatus.Rejected;
            }
            else
            {
                MarkForReview(batch,
                    $"HTTP {statusCode} con resultado de registro incierto. Consulte Contabilidad antes de reenviar; no se permiten reintentos automáticos.");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            MarkForReview(batch,
                "Solicitud cancelada antes de recibir confirmación. El WS podría haber registrado el asiento; requiere conciliación manual.");
            await _db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
        catch (TaskCanceledException)
        {
            batch.HttpStatusCode = null;
            MarkForReview(batch,
                $"Timeout tras {_options.TimeoutSeconds}s esperando respuesta del WS de Contabilidad. El envío pudo completarse: verificar con el proveedor antes de reenviar.");
        }
        catch (Exception ex)
        {
            batch.HttpStatusCode = null;
            MarkForReview(batch,
                $"Resultado incierto tras error de comunicación con WS Contabilidad: {ex.Message}. Requiere conciliación manual antes de reenviar.");
        }

        await _db.SaveChangesAsync(ct);
    }

    private static void MarkForReview(AccountingBatch batch, string reason)
    {
        batch.Status = AccountingStatus.RequiresReview;
        batch.ErrorMessage = Truncate(reason, 1900);
        foreach (var entry in batch.Entries) entry.Status = AccountingStatus.RequiresReview;
    }

    private static void ApplyRegisteredEntries(AccountingBatch batch, List<EntradaPublicaDto>? remoteEntries)
    {
        var remaining = remoteEntries is null ? [] : new List<EntradaPublicaDto>(remoteEntries);
        foreach (var entry in batch.Entries)
        {
            entry.Status = AccountingStatus.Sent;
            var match = remaining.FirstOrDefault(r =>
                r.CuentaContableId == entry.AccountId
                && string.Equals(r.TipoMovimiento, entry.Movement, StringComparison.OrdinalIgnoreCase)
                && decimal.Round(r.Monto, 2) == decimal.Round(entry.Amount, 2));

            if (match is not null)
            {
                entry.ExternalLineId = match.Id;
                entry.PostBalance = match.BalanceCuenta;
                if (!string.IsNullOrWhiteSpace(match.CuentaContableDescripcion))
                    entry.AccountLabel = $"{match.CuentaContableId} - {match.CuentaContableDescripcion}";
                remaining.Remove(match);
            }
        }
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string relativePath)
    {
        var baseUrl = _options.EffectiveBaseUrl
            ?? throw new InvalidOperationException("Accounting:BaseUrl no está configurada.");
        var req = new HttpRequestMessage(method, baseUrl + relativePath);
        if (!string.IsNullOrWhiteSpace(_options.ApiKey))
            req.Headers.TryAddWithoutValidation("X-Api-Key", _options.ApiKey);
        return req;
    }

    private async Task<PurchaseOrder?> LoadOrderForAccountingAsync(int purchaseOrderId, bool asNoTracking, CancellationToken ct)
    {
        IQueryable<PurchaseOrder> query = _db.PurchaseOrders
            .Include(x => x.Supplier)
            .Include(x => x.Department)
            .Include(x => x.Employee)
            .Include(x => x.Lines).ThenInclude(l => l.Article);
        if (asNoTracking) query = query.AsNoTracking();
        return await query.FirstOrDefaultAsync(x => x.Id == purchaseOrderId, ct);
    }

    private sealed record DraftLine(
        int InventoryTypeId,
        string InventoryTypeName,
        int AccountId,
        string AccountLabel,
        string Movement,
        string Description,
        decimal Amount);

    private sealed record BatchDraft(
        LoteEntradasPublicasDto Payload,
        string PayloadJson,
        decimal TotalDebit,
        decimal TotalCredit,
        bool IsBalanced,
        List<DraftLine> Lines);

    private async Task<BatchDraft> BuildDraftAsync(PurchaseOrder order, CancellationToken ct)
    {
        var inventoryTypes = await _db.InventoryTypes.AsNoTracking().ToDictionaryAsync(t => t.Id, ct);
        var supplierName = order.Supplier?.CommercialName ?? "Proveedor";
        var headerDesc = Truncate($"Orden de compra {order.Number} - {supplierName}", 200);

        var draftLines = new List<DraftLine>();

        // Agrupa líneas de compra por Tipo de Inventario para construir los débitos (DB).
        var grouped = order.Lines
            .GroupBy(l => l.Article?.InventoryTypeId ?? 1)
            .OrderBy(g => g.Key);

        foreach (var group in grouped)
        {
            var amount = decimal.Round(group.Sum(l => l.Quantity * l.UnitCost), 2, MidpointRounding.AwayFromZero);
            if (amount <= 0) continue;

            var hasType = inventoryTypes.TryGetValue(group.Key, out var invType);
            var typeName = hasType ? invType!.Name : $"Tipo {group.Key}";
            var accountId = hasType ? invType!.DebitAccountId : _options.DefaultDebitAccountId;
            var accountLabel = hasType ? invType!.DebitAccountLabel : _options.DefaultDebitAccountLabel;
            var lineDesc = Truncate($"Tipo Inv. {group.Key} ({typeName}) - {order.Number}", 200);

            draftLines.Add(new DraftLine(group.Key, typeName, accountId, accountLabel, "DB", lineDesc, amount));
        }

        var totalDebit = decimal.Round(draftLines.Sum(x => x.Amount), 2, MidpointRounding.AwayFromZero);
        if (totalDebit > 0)
        {
            var creditDesc = Truncate($"CxP {supplierName} - {order.Number}", 200);
            draftLines.Add(new DraftLine(
                0,
                "Cuentas por Pagar",
                _options.AccountsPayableAccountId,
                _options.AccountsPayableAccountLabel,
                "CR",
                creditDesc,
                totalDebit));
        }

        var totalCredit = decimal.Round(draftLines.Where(x => x.Movement == "CR").Sum(x => x.Amount), 2, MidpointRounding.AwayFromZero);
        var payload = new LoteEntradasPublicasDto(
            _options.AuxiliarySystemId,
            headerDesc,
            order.OrderDate.ToString("yyyy-MM-dd"),
            draftLines.Select(l => new MovimientoPublicoDto(l.AccountId, l.Movement, l.Amount, l.Description)).ToList());

        var payloadJson = JsonSerializer.Serialize(payload, PrettyJson);
        // Debitar y acreditar la misma cuenta anula el efecto económico del asiento.
        // Nunca transmitir esa partida aunque las sumas DB/CR coincidan.
        var repeatedAccount = draftLines.Any(l => l.Movement == "DB"
            && l.AccountId == _options.AccountsPayableAccountId);
        var balanced = totalDebit > 0 && totalDebit == totalCredit
            && draftLines.Count is >= 2 and <= 100 && !repeatedAccount;

        return new BatchDraft(payload, payloadJson, totalDebit, totalCredit, balanced, draftLines);
    }

    private (bool CanSend, string? BlockReason) EvaluateEligibility(
        PurchaseOrder order, AccountingBatch? existing, BatchDraft draft)
    {
        if (existing is not null && existing.Status == AccountingStatus.Sent)
            return (false, $"Ya contabilizada con asiento externo #{existing.ExternalEntryNumber}.");
        if (existing is not null && (
            existing.Status is AccountingStatus.Sending or AccountingStatus.RequiresReview or AccountingStatus.Error
            || (existing.Status == AccountingStatus.Pending && existing.Attempts > 0)
            || existing.ExternalEntryNumber is > 0))
            return (false, "El resultado del envío requiere conciliación manual con Contabilidad. No reenviar por riesgo de duplicados.");
        if (existing is not null && existing.Attempts >= _options.MaxAttempts)
            return (false, $"Se alcanzó el límite de {_options.MaxAttempts} intentos para este lote.");
        if (!OrderRules.CanAccount(order.Status))
            return (false, $"La orden debe estar en estado {OrderRules.Received} para enviarse a Contabilidad (estado actual: {order.Status}).");
        if (draft.Lines.Any(l => l.Movement == "DB" && l.AccountId == _options.AccountsPayableAccountId))
            return (false, $"La cuenta {_options.AccountsPayableAccountId} está configurada a la vez como débito y crédito. Configure cuentas contables distintas verificadas con Contabilidad.");
        if (!draft.IsBalanced)
            return (false, "El total de la orden debe ser mayor que cero y cumplir partida doble (DB = CR).");
        return (true, null);
    }

    private static AccountingBatch CreateBatchEntity(PurchaseOrder order, BatchDraft draft) => new()
    {
        PurchaseOrderId = order.Id,
        PurchaseOrder = order,
        AuxiliarySystemId = draft.Payload.SistemaAuxiliarId,
        Description = draft.Payload.Descripcion,
        EntryDate = order.OrderDate,
        TotalDebit = draft.TotalDebit,
        TotalCredit = draft.TotalCredit,
        Status = AccountingStatus.Pending,
        RequestPayloadJson = draft.PayloadJson,
        Entries = draft.Lines.Select(l => new AccountingEntry
        {
            PurchaseOrderId = order.Id,
            Description = l.Description,
            InventoryTypeId = l.InventoryTypeId,
            InventoryTypeName = l.InventoryTypeName,
            AccountId = l.AccountId,
            AccountLabel = l.AccountLabel,
            Movement = l.Movement,
            EntryDate = order.OrderDate,
            Amount = l.Amount,
            Status = AccountingStatus.Pending,
        }).ToList()
    };

    private void RefreshBatchFromDraft(AccountingBatch batch, PurchaseOrder order, BatchDraft draft)
    {
        batch.AuxiliarySystemId = draft.Payload.SistemaAuxiliarId;
        batch.Description = draft.Payload.Descripcion;
        batch.EntryDate = order.OrderDate;
        batch.TotalDebit = draft.TotalDebit;
        batch.TotalCredit = draft.TotalCredit;
        batch.RequestPayloadJson = draft.PayloadJson;

        _db.AccountingEntries.RemoveRange(batch.Entries);
        batch.Entries.Clear();
        foreach (var l in draft.Lines)
        {
            batch.Entries.Add(new AccountingEntry
            {
                AccountingBatchId = batch.Id,
                PurchaseOrderId = order.Id,
                Description = l.Description,
                InventoryTypeId = l.InventoryTypeId,
                InventoryTypeName = l.InventoryTypeName,
                AccountId = l.AccountId,
                AccountLabel = l.AccountLabel,
                Movement = l.Movement,
                EntryDate = order.OrderDate,
                Amount = l.Amount,
                Status = AccountingStatus.Pending,
            });
        }
    }

    public static AccountingBatchView ToBatchView(AccountingBatch b) => new(
        b.Id,
        b.BatchGuid,
        b.PurchaseOrderId,
        b.PurchaseOrder?.Number ?? $"#{b.PurchaseOrderId}",
        b.PurchaseOrder?.Supplier?.CommercialName ?? "",
        b.AuxiliarySystemId,
        b.Description,
        b.EntryDate,
        b.TotalDebit,
        b.TotalCredit,
        b.TotalDebit == b.TotalCredit && b.TotalDebit > 0,
        b.Status,
        b.ExternalEntryNumber,
        b.HttpStatusCode,
        b.RequestPayloadJson,
        b.ResponsePayloadJson,
        b.ErrorMessage,
        b.Attempts,
        b.CreatedAtUtc,
        b.LastAttemptAtUtc,
        b.SentAtUtc,
        b.Entries.OrderBy(e => e.Movement == "CR" ? 1 : 0).ThenBy(e => e.InventoryTypeId).Select(e =>
            new AccountingLineView(
                e.Id, e.JournalId, e.InventoryTypeId, e.InventoryTypeName,
                e.AccountId, e.AccountLabel, e.Movement, e.Description,
                e.EntryDate, e.Amount, e.Status, e.ExternalLineId, e.PostBalance)).ToList());

    private static string BuildOutcomeMessage(AccountingBatch batch) => batch.Status switch
    {
        AccountingStatus.Sent => $"Asiento registrado exitosamente en Contabilidad (HTTP {batch.HttpStatusCode}, Asiento #{batch.ExternalEntryNumber}).",
        AccountingStatus.Rejected => $"Contabilidad rechazó el asiento (HTTP {batch.HttpStatusCode}): {batch.ErrorMessage}",
        AccountingStatus.RequiresReview => $"Conciliación manual requerida; no reenviar: {batch.ErrorMessage}",
        AccountingStatus.Error => $"Estado de error heredado: conciliar con Contabilidad antes de reenviar. {batch.ErrorMessage}",
        _ => "Lote contable guardado en estado Pendiente."
    };

    private static string ParseErrorMessage(int statusCode, string rawBody)
    {
        if (!string.IsNullOrWhiteSpace(rawBody))
        {
            try
            {
                var err = JsonSerializer.Deserialize<ErrorPublicoDto>(rawBody, WireJson);
                if (err is not null && (!string.IsNullOrWhiteSpace(err.Mensaje) || err.Errores is { Count: > 0 }))
                {
                    var details = err.Errores is { Count: > 0 } ? " " + string.Join(" | ", err.Errores) : "";
                    return $"{err.Mensaje ?? $"HTTP {statusCode}"}{details}".Trim();
                }
            }
            catch (JsonException) { /* fallback */ }
        }
        return statusCode switch
        {
            401 => "HTTP 401: Falta el header X-Api-Key o la clave del WS de Contabilidad no es válida.",
            400 => "HTTP 400: El WS de Contabilidad rechazó el formato o las cuentas del asiento.",
            _ => $"HTTP {statusCode}: {(string.IsNullOrWhiteSpace(rawBody) ? "Sin detalle del servidor." : Truncate(rawBody, 400))}"
        };
    }

    private static string FormatJsonOrRaw(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        try
        {
            using var doc = JsonDocument.Parse(raw);
            return JsonSerializer.Serialize(doc.RootElement, PrettyJson);
        }
        catch (JsonException)
        {
            return Truncate(raw, 4000);
        }
    }

    private static string Truncate(string text, int maxLength) =>
        text.Length <= maxLength ? text : text[..maxLength];
}
