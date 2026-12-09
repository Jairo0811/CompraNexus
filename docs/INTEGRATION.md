# WS Contabilidad — Integración Real (OpenAPI v1)

CompraNexus se integra directamente con el contrato OpenAPI definido en [api-contabilidad.swagger.json](../api-contabilidad.swagger.json).

## Autenticación y Configuración

Todas las peticiones al WS público de Contabilidad utilizan el header `X-Api-Key`.

| Variable `.env` / Docker | Clave `appsettings.json` | Valor por defecto | Descripción |
|---|---|---|---:|
| `ACCOUNTING_BASE_URL` | `Accounting:BaseUrl` | `""` | URL base del WS de Contabilidad (ej. `https://...azurewebsites.net`) |
| `ACCOUNTING_API_KEY` | `Accounting:ApiKey` | `""` | Clave del servicio enviada en `X-Api-Key` |
| `ACCOUNTING_AUXILIARY_SYSTEM_ID` | `Accounting:AuxiliarySystemId` | `7` | Catálogo oficial de Auxiliares (`7 = Compras`) |
| `ACCOUNTING_DEFAULT_DEBIT_ACCOUNT_ID` | `Accounting:DefaultDebitAccountId` | `80` | Cuenta débito por defecto (`80 = Compra de Mercancias`) |
| `ACCOUNTING_ACCOUNTS_PAYABLE_ACCOUNT_ID` | `Accounting:AccountsPayableAccountId` | `82` | Contrapartida crédito (`82 = Cuentas x Pagar Proveedor X`) |
| `ACCOUNTING_TIMEOUT_SECONDS` | `Accounting:TimeoutSeconds` | `60` | Timeout amplio para tolerar *cold starts* en Azure |

## Rutas Consumidas

- `GET /api/v1/public/sistemas-auxiliares` — Validación del sistema auxiliar (`7 = Compras`).
- `GET /api/v1/public/cuentas-contables` — Catálogo en vivo de cuentas activas con `Permite Mov = S`.
- `POST /api/v1/public/entradas-contables/lote` — Envío atómico de la partida doble (`SUM(DB) == SUM(CR)`).
- `GET /api/v1/public/entradas-contables?numeroAsiento={n}` — Verificación en tiempo real del asiento registrado.

## Mapeo por Tipo de Inventario (`Permite Mov = S`)

| Tipo de Inventario | Cuenta Débito (`DB`) | Contrapartida (`CR`) |
|---|---|---|
| `1` — Mercancías Comerciales | `80` (`Compra de Mercancias`) | `82` (`Cuentas x Pagar Proveedor X`) |
| `2` — Inventario Operativo y Equipos | `6` (`Inventario`) | `82` (`Cuentas x Pagar Proveedor X`) |
| `3` — Suministros y Gastos de Oficina | `50` (`Gastos Generales`) | `82` (`Cuentas x Pagar Proveedor X`) |

## Auditoría e Idempotencia

- Cada orden en estado **`Recibida`** genera un único `AccountingBatch` (índice único en `PurchaseOrderId`).
- Se persisten `RequestPayloadJson`, `ResponsePayloadJson`, `HttpStatusCode`, `ExternalEntryNumber` (`numeroAsiento`), `ExternalLineId`, `PostBalance`, `Attempts` y `SentAtUtc`.
- Al recibir HTTP **`201 Created`**, la orden pasa a **`Contabilizada`** y queda protegida contra reenvíos duplicados.
- Errores transitorios (`5xx`, `408`, `429`, timeout/red) pasan a `Error` y pueden reintentarse; errores `400`/`401` pasan a `Rechazado` mostrando `mensaje` y `errores[]` devueltos por el WS.
