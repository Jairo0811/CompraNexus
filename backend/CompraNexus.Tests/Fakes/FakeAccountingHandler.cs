using System.Net;
using System.Text;

namespace CompraNexus.Tests.Fakes;

/// <summary>
/// SERVICIO CONTABLE SIMULADO para pruebas unitarias.
/// Registra rutas, headers X-Api-Key y cuerpos JSON enviados al contrato /api/v1/public/*.
/// </summary>
public sealed class FakeAccountingHandler(Func<HttpRequestMessage, int, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<string> Urls { get; } = [];
    public List<string> Bodies { get; } = [];
    public List<string> ApiKeys { get; } = [];
    public int Calls => Urls.Count;

    public static FakeAccountingHandler Always(HttpStatusCode code, string body = "{}") =>
        new((_, _) => new HttpResponseMessage(code)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        });

    public static FakeAccountingHandler CreatedBatch(int numeroAsiento = 42, decimal total = 150.50m)
    {
        var json = $$"""
        {
          "mensaje": "Asiento registrado correctamente.",
          "numeroAsiento": {{numeroAsiento}},
          "cantidad": 2,
          "totalDebitos": {{total.ToString(System.Globalization.CultureInfo.InvariantCulture)}},
          "totalCreditos": {{total.ToString(System.Globalization.CultureInfo.InvariantCulture)}},
          "entradas": [
            {
              "id": 101,
              "numeroAsiento": {{numeroAsiento}},
              "descripcion": "Tipo Inv. 1",
              "sistemaAuxiliarId": 7,
              "sistemaAuxiliarNombre": "Compras",
              "cuentaContableId": 80,
              "cuentaContableDescripcion": "Compra de Mercancias",
              "tipoMovimiento": "DB",
              "fechaAsiento": "2026-12-08",
              "monto": {{total.ToString(System.Globalization.CultureInfo.InvariantCulture)}},
              "estado": true,
              "balanceCuenta": {{total.ToString(System.Globalization.CultureInfo.InvariantCulture)}}
            },
            {
              "id": 102,
              "numeroAsiento": {{numeroAsiento}},
              "descripcion": "CxP",
              "sistemaAuxiliarId": 7,
              "sistemaAuxiliarNombre": "Compras",
              "cuentaContableId": 82,
              "cuentaContableDescripcion": "Cuentas x Pagar Proveedor X",
              "tipoMovimiento": "CR",
              "fechaAsiento": "2026-12-08",
              "monto": {{total.ToString(System.Globalization.CultureInfo.InvariantCulture)}},
              "estado": true,
              "balanceCuenta": {{total.ToString(System.Globalization.CultureInfo.InvariantCulture)}}
            }
          ]
        }
        """;
        return Always(HttpStatusCode.Created, json);
    }

    public static FakeAccountingHandler Timeout() =>
        new((_, _) => throw new TaskCanceledException("Simulated timeout"));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Urls.Add(request.RequestUri?.ToString() ?? "");
        ApiKeys.Add(request.Headers.TryGetValues("X-Api-Key", out var values) ? values.Single() : "");
        Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
        return respond(request, Calls);
    }
}
