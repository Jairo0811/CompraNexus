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
| `ACCOUNTING_ACCOUNTS_PAYABLE_ACCOUNT_ID` | `Accounting:AccountsPayableAccountId` | `6` | Contrapartida crédito (`6 = Cuentas x Pagar Proveedor X`) |
| `ACCOUNTING_TIMEOUT_SECONDS` | `Accounting:TimeoutSeconds` | `60` | Timeout amplio para tolerar *cold starts* en Azure |

## Rutas Consumidas

- `GET /api/v1/public/sistemas-auxiliares` — Validación del sistema auxiliar (`7 = Compras`).
- `GET /api/v1/public/cuentas-contables` — Catálogo en vivo de cuentas activas con `Permite Mov = S`.
- `POST /api/v1/public/entradas-contables/lote` — Envío atómico de la partida doble (`SUM(DB) == SUM(CR)`).
- `GET /api/v1/public/entradas-contables?numeroAsiento={n}` — Verificación en tiempo real del asiento registrado.

## Mapeo por Tipo de Inventario (`Permite Mov = S`)

| Tipo de Inventario | Cuenta Débito (`DB`) | Contrapartida (`CR`) |
|---|---|---|
| `1` — Mercancías Comerciales | `80` (`Compra de Mercancias`) | `6` (`Cuentas x Pagar Proveedor X`) |
| `2` — Inventario Operativo y Equipos | `6` (`Inventario`) | `6` (`Cuentas x Pagar Proveedor X`) |
| `3` — Suministros y Gastos de Oficina | `50` (`Gastos Generales`) | `6` (`Cuentas x Pagar Proveedor X`) |

## Auditoría e Idempotencia

- Cada orden en estado **`Recibida`** genera un único `AccountingBatch` (índice único en `PurchaseOrderId`).
- Se persisten `RequestPayloadJson`, `ResponsePayloadJson`, `HttpStatusCode`, `ExternalEntryNumber` (`numeroAsiento`), `ExternalLineId`, `PostBalance`, `Attempts` y `SentAtUtc`.
- Al recibir HTTP **`201 Created`**, la orden pasa a **`Contabilizada`** y queda protegida contra reenvíos duplicados.
- Errores transitorios (`5xx`, `408`, `429`, timeout/red) pasan a `Error` y pueden reintentarse; errores `400`/`401` pasan a `Rechazado` mostrando `mensaje` y `errores[]` devueltos por el WS.


## Advertencia de migración desde el segundo parcial

La integración para el examen final reemplaza las entradas contables provisionales por lotes
(`AccountingBatches`). **No ejecutar esta rama contra la base de datos del segundo parcial
sin respaldarla y migrarla de forma verificable.**

En una base existente, si `dbo.AccountingEntries` usa el esquema heredado (sin
`AccountingBatchId`), `SchemaPatches.ApplyAsync` detiene el inicio de la aplicación
**antes de modificar tablas o datos**, con el error SQL `51042`. Esto es intencional:
no se elimina la tabla ni sus asientos, sin importar si están pendientes o enviados.

La conversión de esos asientos hacia `AccountingBatches` **aún está pendiente**.
Debe implementarse y probarse en una **copia aislada** de una base heredada,
con verificación de totales, claves y estados antes/después; no se debe limpiar
el volumen `sqlserver_data` ni usar `docker compose down -v`.

Los identificadores fiscales del seed son sintéticos y solo tienen dígitos de
control matemáticamente correctos; **no certifican inscripción ante DGII**.


## Validación adicional antes de contabilizar

La contrapartida está configurada provisionalmente como cuenta ID **6** a partir de los
últimos cambios de integración. Esta cuenta debe contrastarse contra
`GET /api/v1/public/cuentas-contables` del servicio real: el ID por sí solo no
prueba que sea «Cuentas por Pagar» ni que admita créditos.

**Seguridad contable:** si el mismo ID aparece en los débitos y en la contrapartida
crédito de una orden, la vista previa bloquea el envío y `SendOrderAsync` lo rechaza,
incluso con sumas DB = CR. El tipo de inventario que tenga cuenta de débito ID 6
necesita una cuenta real diferente o una contrapartida correctamente autorizada.

Los tests ejercitan ese rechazo, pero **no sustituyen una prueba de extremo a extremo
contra el WS real** con credenciales y cuentas autorizadas. No publique claves en Git.
