namespace CompraNexus.Api.Services;

public sealed class AccountingOptions
{
    public const string SectionName = "Accounting";

    /// <summary>URL base del WS de Contabilidad, ej. https://contabilidad-ws.azurewebsites.net</summary>
    public string? BaseUrl { get; set; }

    /// <summary>Alias heredado para compatibilidad con configuraciones previas.</summary>
    public string? ServiceUrl { get; set; }

    /// <summary>Clave enviada en el header X-Api-Key requerida por /api/v1/public/*.</summary>
    public string? ApiKey { get; set; }

    /// <summary>Catálogo oficial de Auxiliares: 7 = Compras.</summary>
    public int AuxiliarySystemId { get; set; } = 7;

    /// <summary>Cuenta débito por defecto (Permite Mov = S): 80 = Compra de Mercancias.</summary>
    public int DefaultDebitAccountId { get; set; } = 80;
    public string DefaultDebitAccountLabel { get; set; } = "80 - Compra de Mercancias";

    /// <summary>Cuenta crédito por defecto (Permite Mov = S): 6 = Cuentas x Pagar Proveedor X.</summary>
    public int AccountsPayableAccountId { get; set; } = 6;
    public string AccountsPayableAccountLabel { get; set; } = "6 - Cuentas x Pagar Proveedor X";

    /// <summary>Timeout amplio (60s) para absorber cold starts en Azure App Service / Azure SQL.</summary>
    public int TimeoutSeconds { get; set; } = 60;

    public int MaxAttempts { get; set; } = 5;

    /// <summary>Solo habilitar tras verificar las cuentas con el equipo de Contabilidad.
    /// Apagado por defecto incluso cuando hay URL y clave API.</summary>
    public bool EnableRemotePosting { get; set; } = false;

    public string? EffectiveBaseUrl
    {
        get
        {
            var raw = !string.IsNullOrWhiteSpace(BaseUrl) ? BaseUrl : ServiceUrl;
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var trimmed = raw.Trim().TrimEnd('/');
            // Si el usuario pegó la ruta completa del endpoint de lote, extraemos la URL base.
            const string loteSuffix = "/api/v1/public/entradas-contables/lote";
            if (trimmed.EndsWith(loteSuffix, StringComparison.OrdinalIgnoreCase))
                trimmed = trimmed[..^loteSuffix.Length];
            return trimmed;
        }
    }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(EffectiveBaseUrl) && !string.IsNullOrWhiteSpace(ApiKey);
}
