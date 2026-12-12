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

## Actualizacion manual de bases antiguas con CERO asientos

La base de datos del segundo parcial puede contener la tabla antigua
`AccountingEntries` sin `AccountingBatchId`, mientras `AccountingBatches` aun no existe.
Si la tabla antigua contiene **cero filas**, existe un procedimiento controlado:

1. Detener `api` y `frontend`; mantener `sqlserver` ejecutandose.
2. Crear una copia de seguridad SQL Server con `BACKUP DATABASE ... WITH COPY_ONLY, CHECKSUM`,
   exportarla **fuera** del volumen Docker y comprobarla.
3. Confirmar `SELECT COUNT(*) FROM dbo.AccountingEntries` = **0**.
4. Ejecutar manualmente `scripts/sql/002-upgrade-empty-accounting-entries.sql` en la base
   `CompraNexus` con `sqlcmd -b` para detener el proceso ante errores.
5. El script **no elimina tablas ni registros**: renombra la tabla vacia a
   `AccountingEntries_Legacy_2026` y renombra sus restricciones para permitir
   que `SchemaPatches` cree el esquema nuevo al arrancar la API.
6. Levantar la API y verificar que las tablas `AccountingBatches` y
   `AccountingEntries` nuevas existen, y que los totales de compras no cambiaron.

**El script se niega a continuar** si encuentra asientos, una copia de la tabla
ya archivada, un esquema parcial, tablas externas que referencien los asientos
antiguos o una base de datos con nombre inesperado. Se puede ejecutar
repetidamente una vez instalado el esquema nuevo.

**No usar** este procedimiento si existen asientos historicos. Ese escenario
exige una migracion distinta que preserve importes, relaciones y estados.
No ejecute `docker compose down -v` bajo ninguna circunstancia.

Las pruebas SQL Server se ejecutan en bases efimeras independientes y cubren:
archivo de tabla vacia, creacion del nuevo esquema, preservacion de compras,
repeticion segura y rechazo cuando existen asientos.

## Seguridad de reintentos y confirmaciones (revisión diciembre 2026)

**Solo HTTP 201 con `numeroAsiento > 0`, número de movimientos coincidente y totales DB/CR
idénticos al lote habilita el cambio a `Enviado` y el estado de orden `Contabilizada`.**
Una respuesta 2xx diferente de 201, un 201 incompleto, un timeout, un error de red,
HTTP 408/429 o HTTP 5xx se clasifica como **`PorVerificar`**, porque el WS podría
haber recibido y procesado la solicitud antes de perderse la confirmación.

**No se reenvían lotes `PorVerificar`, `Enviando` ni `Error` de versiones previas**;
una operación local `Pendiente` con intentos anteriores también queda bloqueada.
El contrato del proveedor no ofrece clave de idempotencia ni consulta por
referencia/orden; por eso no es posible conciliar automáticamente sin riesgo de
duplicación. Revisar los registros y comprobar el asiento con el equipo externo
antes de cualquier acción correctiva (no modificar el estado directamente en SQL).

Los rechazos definitivos HTTP 4xx (excepto 408/429) se registran como
`Rechazado`; se pueden reintentar manualmente **tras corregir los datos y dentro
de `MaxAttempts`**, que ya no se reinicia. El envío masivo solo selecciona
`Pendiente` con **cero intentos**, nunca estados ambiguos o rechazados.

En modo local sin URL/clave se permite **Preparar asiento local** y conservar el
lote `Pendiente` sin emitir petición externa. Ese registro no prueba una
contabilización en el WS.

## Recepción concurrente de mercancía

En SQL Server, `POST /api/purchase-orders/{id}/receive` reclama la transición
`Aprobada → Recibida` mediante una actualización condicional **dentro de
una transacción**. Cada artículo se incrementa con una sentencia atómica
`Stock = Stock + cantidad`, evitando sobrescribir existencias cuando dos
órdenes diferentes se reciben simultáneamente. La misma orden solo se
recibe una vez; solicitudes concurrentes adicionales obtienen **HTTP 409**
sin aumentar stock.

Las pruebas sobre **SQL Server temporal** cubren ambas situaciones.
Este comportamiento no realiza ninguna modificación hasta que el usuario
ejecuta explícitamente la recepción de una orden desde la aplicación.
