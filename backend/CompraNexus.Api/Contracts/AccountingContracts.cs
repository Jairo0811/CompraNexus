using System.Text.Json.Serialization;

namespace CompraNexus.Api.Contracts;

// ============================================================================
// DTOs exactos del WS público de Contabilidad (api-contabilidad.swagger.json)
// Regla del contrato: additionalProperties = false en todos los esquemas.
// ============================================================================

public sealed record LoteEntradasPublicasDto(
    [property: JsonPropertyName("sistemaAuxiliarId")] int SistemaAuxiliarId,
    [property: JsonPropertyName("descripcion")] string Descripcion,
    [property: JsonPropertyName("fechaAsiento")] string? FechaAsiento,
    [property: JsonPropertyName("movimientos")] List<MovimientoPublicoDto> Movimientos);

public sealed record MovimientoPublicoDto(
    [property: JsonPropertyName("cuentaContableId")] int CuentaContableId,
    [property: JsonPropertyName("tipoMovimiento")] string TipoMovimiento,
    [property: JsonPropertyName("monto")] decimal Monto,
    [property: JsonPropertyName("descripcion")] string? Descripcion);

public sealed record LoteRegistradoDto(
    [property: JsonPropertyName("mensaje")] string? Mensaje,
    [property: JsonPropertyName("numeroAsiento")] int NumeroAsiento,
    [property: JsonPropertyName("cantidad")] int Cantidad,
    [property: JsonPropertyName("totalDebitos")] decimal TotalDebitos,
    [property: JsonPropertyName("totalCreditos")] decimal TotalCreditos,
    [property: JsonPropertyName("entradas")] List<EntradaPublicaDto>? Entradas);

public sealed record EntradaPublicaDto(
    [property: JsonPropertyName("id")] int Id,
    [property: JsonPropertyName("numeroAsiento")] int NumeroAsiento,
    [property: JsonPropertyName("descripcion")] string? Descripcion,
    [property: JsonPropertyName("sistemaAuxiliarId")] int SistemaAuxiliarId,
    [property: JsonPropertyName("sistemaAuxiliarNombre")] string? SistemaAuxiliarNombre,
    [property: JsonPropertyName("cuentaContableId")] int CuentaContableId,
    [property: JsonPropertyName("cuentaContableDescripcion")] string? CuentaContableDescripcion,
    [property: JsonPropertyName("tipoMovimiento")] string? TipoMovimiento,
    [property: JsonPropertyName("fechaAsiento")] string FechaAsiento,
    [property: JsonPropertyName("monto")] decimal Monto,
    [property: JsonPropertyName("estado")] bool Estado,
    [property: JsonPropertyName("balanceCuenta")] decimal? BalanceCuenta);

public sealed record CuentaPublicaDto(
    [property: JsonPropertyName("id")] int Id,
    [property: JsonPropertyName("descripcion")] string? Descripcion,
    [property: JsonPropertyName("tipoCuenta")] string? TipoCuenta,
    [property: JsonPropertyName("origen")] string? Origen,
    [property: JsonPropertyName("balance")] decimal Balance);

public sealed record SistemaPublicoDto(
    [property: JsonPropertyName("id")] int Id,
    [property: JsonPropertyName("nombre")] string? Nombre);

public sealed record ErrorPublicoDto(
    [property: JsonPropertyName("mensaje")] string? Mensaje,
    [property: JsonPropertyName("errores")] List<string>? Errores);

// ============================================================================
// DTOs de vista y auditoría interna expuestos por la API de CompraNexus
// ============================================================================

public sealed record AccountingLineView(
    int Id,
    Guid JournalId,
    int InventoryTypeId,
    string InventoryTypeName,
    int AccountId,
    string AccountLabel,
    string Movement,
    string Description,
    DateOnly EntryDate,
    decimal Amount,
    string Status,
    int? ExternalLineId,
    decimal? PostBalance);

public sealed record AccountingBatchView(
    int Id,
    Guid BatchGuid,
    int PurchaseOrderId,
    string PurchaseOrderNumber,
    string SupplierName,
    int AuxiliarySystemId,
    string Description,
    DateOnly EntryDate,
    decimal TotalDebit,
    decimal TotalCredit,
    bool IsBalanced,
    string Status,
    int? ExternalEntryNumber,
    int? HttpStatusCode,
    string? RequestPayloadJson,
    string? ResponsePayloadJson,
    string? ErrorMessage,
    int Attempts,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? LastAttemptAtUtc,
    DateTimeOffset? SentAtUtc,
    List<AccountingLineView> Lines);

public sealed record AccountingPreviewView(
    int PurchaseOrderId,
    string PurchaseOrderNumber,
    string OrderStatus,
    bool CanSend,
    string? BlockReason,
    bool Configured,
    int AuxiliarySystemId,
    string Description,
    DateOnly EntryDate,
    decimal TotalDebit,
    decimal TotalCredit,
    bool IsBalanced,
    string PayloadJson,
    List<AccountingLineView> Lines,
    AccountingBatchView? ExistingBatch,
    bool RemotePostingEnabled);

public sealed record AccountingSendResult(
    AccountingBatchView Batch,
    bool Configured,
    bool AlreadySent,
    string Message);

public sealed record AccountingConfigStatusView(
    bool Configured,
    string? BaseUrl,
    bool HasApiKey,
    int AuxiliarySystemId,
    int DefaultDebitAccountId,
    int AccountsPayableAccountId,
    string AccountsPayableAccountLabel,
    int TimeoutSeconds,
    int MaxAttempts,
    bool RemotePostingEnabled);

public sealed record AccountingPreflightAccountView(
    int AccountId,
    string Movement,
    string LocalLabel,
    string? RemoteDescription,
    bool Found);

/// <summary>Solo lectura. No genera POST ni cambios de estado local.</summary>
public sealed record AccountingPreflightView(
    int PurchaseOrderId,
    bool Configured,
    bool RemotePostingEnabled,
    bool CatalogReachable,
    bool CanSubmitToWs,
    int AuxiliarySystemId,
    string? AuxiliarySystemName,
    List<AccountingPreflightAccountView> Accounts,
    List<string> Issues,
    List<string> Warnings);

public sealed record RemoteCatalogView(
    bool Connected,
    int? HttpStatusCode,
    string? ErrorMessage,
    List<SistemaPublicoDto> AuxiliarySystems,
    List<CuentaPublicaDto> Accounts);

public sealed record RemoteVerificationView(
    bool Connected,
    int NumeroAsiento,
    int? HttpStatusCode,
    string? ErrorMessage,
    List<EntradaPublicaDto> Entries);
