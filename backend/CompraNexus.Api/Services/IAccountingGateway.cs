using CompraNexus.Api.Contracts;

namespace CompraNexus.Api.Services;

/// <summary>
/// Contrato de integración con el WS público de Contabilidad (api-contabilidad.swagger.json).
/// </summary>
public interface IAccountingGateway
{
    bool Configured { get; }
    bool RemotePostingEnabled { get; }
    Task<AccountingPreflightView> PreflightAsync(int purchaseOrderId, CancellationToken ct);
    AccountingConfigStatusView GetConfigStatus();
    Task<AccountingPreviewView> BuildPreviewAsync(int purchaseOrderId, CancellationToken ct);
    Task<AccountingSendResult> SendOrderAsync(int purchaseOrderId, CancellationToken ct);
    Task<AccountingSendResult> RetryBatchAsync(int batchId, CancellationToken ct);
    Task<(int Sent, int Remaining, int Rejected)> RetryPendingAsync(CancellationToken ct);
    Task<RemoteCatalogView> FetchRemoteCatalogAsync(CancellationToken ct);
    Task<RemoteVerificationView> VerifyRemoteEntryAsync(int numeroAsiento, CancellationToken ct);
}
