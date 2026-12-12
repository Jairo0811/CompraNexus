namespace CompraNexus.Api.Domain;

/// <summary>
/// Estados de un lote/asiento contable:
/// Pendiente → Enviando → Enviado | PorVerificar (respuesta ambigua, no reenviar) | Rechazado (4xx definitivo).
/// </summary>
public static class AccountingStatus
{
    public const string Pending = "Pendiente";
    public const string Sending = "Enviando";
    public const string Sent = "Enviado";
    public const string Error = "Error";
    public const string Rejected = "Rechazado";
    public const string RequiresReview = "PorVerificar";

    public static bool IsRetryable(string status, int attempts, int maxAttempts) =>
        status == Pending && attempts == 0 && maxAttempts > 0;
}
