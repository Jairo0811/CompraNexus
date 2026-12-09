namespace CompraNexus.Api.Domain;

/// <summary>
/// Máquina de estados operativa para órdenes de compra:
/// Borrador → Aprobada → Recibida (actualiza existencias) → Contabilizada / Anulada.
/// </summary>
public static class OrderRules
{
    public const string Draft = "Borrador";
    public const string Approved = "Aprobada";
    public const string Received = "Recibida";
    public const string Accounted = "Contabilizada";
    public const string Cancelled = "Anulada";

    public static bool CanCreateAs(string status) => status is Draft or Approved;

    public static bool CanEdit(string status) => status == Draft;

    public static bool CanDelete(string status) => status == Draft;

    public static bool CanApprove(string status) => status == Draft;

    public static bool CanReceive(string status) => status == Approved;

    public static bool CanAccount(string status) => status == Received;

    public static bool CanCancel(string status) => status is Draft or Approved;

    public static bool CanTransition(string from, string to) => (from, to) switch
    {
        (Draft, Draft or Approved or Cancelled) => true,
        (Approved, Received or Cancelled) => true,
        (Received, Accounted) => true,
        _ => false
    };
}
