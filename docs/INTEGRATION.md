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
- Solo HTTP **`201 Created`** con número externo, cantidad y totales válidos permite pasar a **`Contabilizada`**.
- Resultados inciertos (`5xx`, `408`, `429`, timeout/red o respuesta `2xx` incompleta) pasan a `PorVerificar`: **no** se reenvían automáticamente, por posible duplicación remota. Los rechazos definidos `400`/`401` pasan a `Rechazado` mostrando `mensaje` y `errores[]` del WS.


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

## Preflight de Contabilidad sin transmitir asientos (diciembre 2026)

Antes de usar el **POST** real, CompraNexus permite realizar comprobaciones seguras:

- `GET /api/accounting/preflight/{purchaseOrderId}` (roles Administrador/Contabilidad) consulta el
  auxiliar configurado y las cuentas de débito/crédito utilizadas por la orden.
- El botón de preflight se muestra en las órdenes `Recibida` incluso sin configurar el WS: así informa los bloqueos sin exigir credenciales ni crear/transmitir asientos.
- La presencia de URL y API Key solo indica **configuración**, nunca conexión verificada. La conectividad se confirma con la consulta GET al catálogo.
- El preflight realiza exclusivamente **GET** al WS externo y consultas de lectura a SQL Server.
  **Nunca modifica asientos ni inventario, ni incrementa intentos, ni llama al POST de lote.**
- Se informa si la cuenta/auxiliar está presente en el catálogo, el nombre real de cada cuenta
  y los bloqueos vigentes (estado de orden, débito/crédito duplicado, configuración, conexión).
- El campo `origen` del catálogo indica el movimiento que **aumenta el balance**, y NO
  permite deducir por sí solo qué movimientos están autorizados. Confirme con el equipo
  externo que la cuenta de crédito es realmente **Cuentas por Pagar** y que cada cuenta
  admite la operación prevista.
- `ACCOUNTING_ENABLE_REMOTE_POSTING=false` es la configuración predeterminada. Aunque
  exista URL/clave, **no habrá POST** hasta habilitarla explícitamente en el `.env`
  después de la revisión humana de cuentas y auxiliares.
- Cuando el envío está habilitado, el backend vuelve a consultar el catálogo en el instante
  previo al POST. Si no está disponible o faltan IDs, **bloquea el envío**.
- No se modifica el esquema de SQL Server ni se toca el lote pendiente `OC-1830881`
  al actualizar el código. El POST sigue requiriendo pulsar una acción de envío autorizada.

**Para prepararlo:** configure `ACCOUNTING_BASE_URL` y `ACCOUNTING_API_KEY` localmente,
mantenga `ACCOUNTING_ENABLE_REMOTE_POSTING=false`, reinicie solo la API y utilice
«Validar WS y cuentas (sin enviar)» desde la orden recibida. Tras contrastar
IDs, nombres y permisos con el equipo externo, habilite explícitamente el envío.
No publique el `.env` ni comparta `X-Api-Key` en chats o capturas.

