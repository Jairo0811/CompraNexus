import { useCallback, useEffect, useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import {
  ArrowLeft, CheckCircle2, PackageCheck, Ban, Send, RefreshCw, ShieldCheck,
  Copy, Check, FileJson, Server, Scale, AlertTriangle, ExternalLink, Pencil, Code2, ChevronDown, ChevronUp,
} from 'lucide-react';
import { api, errorMessage, moneyRD } from '../api';
import { canApprove, canCancel, canReceive, isEditable, statusPillClass } from '../orderRules';
import type {
  AccountingPreview, AccountingSendResult, AccountingPreflight, Order, ReceiveOrderResult, RemoteVerification,
} from '../types';

type InspectorTab = 'payload' | 'response';

const STEPS = ['Borrador', 'Aprobada', 'Recibida', 'Contabilizada'] as const;

function fmtUtc(iso: string | null): string {
  if (!iso) return 'Pendiente';
  const d = new Date(iso);
  return Number.isNaN(d.getTime())
    ? iso
    : d.toLocaleString('es-DO', { dateStyle: 'short', timeStyle: 'short' });
}

function stageGuidance(order: Order, configured: boolean): { title: string; detail: string } {
  switch (order.status) {
    case 'Borrador':
      return {
        title: 'Orden en borrador · Pendiente de aprobación',
        detail: 'Verifica los artículos y costos pactados con el proveedor. Al aprobarla quedará autorizada para recepción en almacén.',
      };
    case 'Aprobada':
      return {
        title: 'Orden aprobada · Esperando recepción física en almacén',
        detail: 'Cuando el suplidor entregue la mercancía, confirma la recepción para incrementar automáticamente las existencias.',
      };
    case 'Recibida':
      return {
        title: 'Mercancía recibida en inventario · Lista para contabilizar',
        detail: configured
          ? 'Transmite el asiento de partida doble (DB = CR) al servicio externo WS Contabilidad.'
          : 'El envío externo todavía está deshabilitado: revisa el comprobante local y valida el catálogo de cuentas antes de habilitarlo.',
      };
    case 'Contabilizada':
      return {
        title: `Ciclo completado · Asiento #${order.externalEntryNumber ?? '—'} registrado`,
        detail: 'Las existencias fueron ingresadas al inventario y la partida doble fue confirmada por Contabilidad.',
      };
    case 'Anulada':
      return {
        title: 'Orden de compra anulada',
        detail: `Documento dejado sin efecto el ${fmtUtc(order.cancelledAtUtc)}. No genera movimientos de stock ni asientos contables.`,
      };
    default:
      return { title: `Estado: ${order.status}`, detail: '' };
  }
}

export function OrderDetail({
  canPurchase = true,
  canAccount = true,
}: {
  canPurchase?: boolean;
  canAccount?: boolean;
}) {
  const { id } = useParams();
  const orderId = Number(id);

  const [order, setOrder] = useState<Order | null>(null);
  const [preview, setPreview] = useState<AccountingPreview | null>(null);
  const [preflight, setPreflight] = useState<AccountingPreflight | null>(null);
  const [stockResult, setStockResult] = useState<ReceiveOrderResult | null>(null);
  const [verification, setVerification] = useState<RemoteVerification | null>(null);
  const [inspectorOpen, setInspectorOpen] = useState(false);
  const [inspectorTab, setInspectorTab] = useState<InspectorTab>('payload');
  const [copied, setCopied] = useState(false);
  const [loading, setLoading] = useState(true);
  const [busyAction, setBusyAction] = useState<string | null>(null);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');

  const load = useCallback(async () => {
    if (!orderId || Number.isNaN(orderId)) return;
    const [o, p] = await Promise.all([
      api<Order>('/purchase-orders/' + orderId),
      api<AccountingPreview>('/purchase-orders/' + orderId + '/accounting-preview'),
    ]);
    setOrder(o);
    setPreview(p);
    if (p.existingBatch?.status === 'Error' || p.existingBatch?.status === 'Rechazado'
        || p.existingBatch?.status === 'PorVerificar') {
      setInspectorOpen(true);
      setInspectorTab('response');
    }
  }, [orderId]);

  useEffect(() => {
    setPreflight(null);
    setLoading(true);
    void load()
      .catch(e => setError(errorMessage(e)))
      .finally(() => setLoading(false));
  }, [load]);

  async function runAction(name: string, fn: () => Promise<void>) {
    if (busyAction) return;
    setBusyAction(name);
    setError('');
    setNotice('');
    try {
      await fn();
      await load();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusyAction(null);
    }
  }

  const handleApprove = () => void runAction('approve', async () => {
    await api('/purchase-orders/' + orderId + '/approve', { method: 'POST' });
    setNotice('Orden aprobada. Ya está habilitada para recepción de mercancía.');
  });

  const handleReceive = () => void runAction('receive', async () => {
    const res = await api<ReceiveOrderResult>('/purchase-orders/' + orderId + '/receive', { method: 'POST' });
    setStockResult(res);
    setNotice('Mercancía recibida y existencias actualizadas en inventario. Lista para contabilizar.');
  });

  const handleCancel = () => {
    if (!confirm('¿Anular esta orden de compra? Esta acción es definitiva.')) return;
    void runAction('cancel', async () => {
      await api('/purchase-orders/' + orderId + '/cancel', { method: 'POST' });
      setNotice('Orden anulada correctamente.');
    });
  };

  const handleSendAccounting = () => void runAction('send', async () => {
    const res = await api<AccountingSendResult>('/purchase-orders/' + orderId + '/accounting', { method: 'POST' });
    setNotice(res.message);
    if (res.batch.status === 'Error' || res.batch.status === 'Rechazado'
        || res.batch.status === 'PorVerificar') {
      setInspectorOpen(true);
      setInspectorTab('response');
    }
  });

  const handlePreflight = () => void runAction('preflight', async () => {
    const result = await api<AccountingPreflight>('/accounting/preflight/' + orderId);
    setPreflight(result);
    setNotice(result.catalogReachable
      ? 'Catálogo del WS consultado sin enviar asientos. Revise las cuentas y los avisos antes de habilitar envíos.'
      : 'Diagnóstico completado sin enviar asientos. Revise la configuración y los bloqueos.');
  });

  const handleVerifyRemote = (numeroAsiento: number) => void runAction('verify', async () => {
    const res = await api<RemoteVerification>('/accounting/verify/' + numeroAsiento);
    setVerification(res);
    setInspectorOpen(true);
    setInspectorTab('response');
    if (res.connected) {
      setNotice(`Consulta remota completada: el WS devolvió ${res.entries.length} movimiento(s) del asiento #${numeroAsiento}. Compare los importes antes de cualquier decisión.`);
    } else {
      setError(res.errorMessage ?? 'No se pudo verificar el asiento en el WS externo.');
    }
  });

  async function copyPayload() {
    const text = preview?.existingBatch?.requestPayloadJson ?? preview?.payloadJson ?? '';
    if (!text) return;
    try {
      await navigator.clipboard.writeText(text);
      setCopied(true);
      setTimeout(() => setCopied(false), 1800);
    } catch { /* ignore clipboard errors in restricted contexts */ }
  }

  if (loading) return <div className="panel loading">Cargando documento de orden de compra...</div>;
  if (!order) return <div className="alert error" role="alert">{error || 'Orden de compra no encontrada.'}</div>;

  const batch = preview?.existingBatch ?? null;
  const activeStepIndex = STEPS.indexOf(order.status as typeof STEPS[number]);
  const linesToRender = batch?.lines ?? preview?.lines ?? [];
  const payloadText = batch?.requestPayloadJson ?? preview?.payloadJson ?? '{}';
  const guidance = stageGuidance(order, preview?.remotePostingEnabled ?? false);

  const sendButtonLabel = () => {
    if (!preview?.remotePostingEnabled) {
      if (batch?.status === 'Pendiente') return 'Asiento local preparado';
      return busyAction === 'send' ? 'Preparando asiento local...' : 'Preparar asiento local';
    }
    if (busyAction === 'send') return 'Transmitiendo al WS...';
    if (batch?.status === 'Rechazado') return 'Reintentar tras corregir el rechazo';
    return 'Enviar a Contabilidad';
  };

  return <>
    <div className="detail-nav">
      <Link to="/orders" className="button secondary">
        <ArrowLeft size={15}/> Volver a bandeja de órdenes
      </Link>
      <div className="detail-nav-right">
        {canPurchase && isEditable(order.status) && (
          <Link to={`/orders/${order.id}/edit`} className="button secondary">
            <Pencil size={14}/> Editar borrador
          </Link>
        )}
        {canPurchase && canCancel(order.status) && (
          <button className="button danger-outline" disabled={!!busyAction} onClick={handleCancel}>
            <Ban size={15}/> Anular orden
          </button>
        )}
      </div>
    </div>

    {notice && <div className="alert success" role="status">{notice}</div>}
    {error && <div className="alert error" role="alert">{error}</div>}

    {/* Barra de acción contextual según etapa del ciclo */}
    <div
      className={
        'stage-action-bar '
        + (order.status === 'Contabilizada' ? 'done ' : '')
        + (order.status === 'Anulada' ? 'cancelled' : '')
      }
    >
      <div className="stage-action-copy">
        <strong>{guidance.title}</strong>
        <span>{guidance.detail}</span>
      </div>
      <div className="detail-nav-right">
        {canPurchase && canApprove(order.status) && (
          <button className="button" disabled={!!busyAction} onClick={handleApprove}>
            <CheckCircle2 size={16}/> {busyAction === 'approve' ? 'Aprobando...' : 'Aprobar orden'}
          </button>
        )}
        {canPurchase && canReceive(order.status) && (
          <button className="button" disabled={!!busyAction} onClick={handleReceive}>
            <PackageCheck size={16}/> {busyAction === 'receive' ? 'Registrando recepción...' : 'Recibir mercancía (+Stock)'}
          </button>
        )}
        {canAccount && order.status === 'Recibida' && (
          <button className="button secondary" disabled={!!busyAction} onClick={handlePreflight}>
            <ShieldCheck size={15}/> {busyAction === 'preflight' ? 'Validando...' : 'Validar WS y cuentas (sin enviar)'}
          </button>
        )}
        {canAccount && order.status === 'Recibida' && batch?.status !== 'Enviado' && (
          <button className="button" disabled={!!busyAction || !preview?.canSend || (!preview?.remotePostingEnabled && batch?.status === 'Pendiente')} onClick={handleSendAccounting}>
            {batch?.status === 'Error' ? <RefreshCw size={15}/> : <Send size={15}/>} {sendButtonLabel()}
          </button>
        )}
        {canAccount && (batch?.status === 'Enviado' || batch?.status === 'PorVerificar')
          && batch.externalEntryNumber && (
          <button
            className="button secondary"
            disabled={!!busyAction}
            onClick={() => handleVerifyRemote(batch.externalEntryNumber!)}
          >
            <ShieldCheck size={15}/>
            {busyAction === 'verify' ? 'Consultando WS...' : `Verificar Asiento #${batch.externalEntryNumber} en WS`}
          </button>
        )}
      </div>
    </div>

    {preflight && (
      <section className="panel" role="status">
        <h2>Diagnóstico contable de solo lectura</h2>
        <p>Auxiliar #{preflight.auxiliarySystemId}: {preflight.auxiliarySystemName ?? 'No verificado'} · Catálogo {preflight.catalogReachable ? 'consultado' : 'no disponible'} · Envío real {preflight.remotePostingEnabled ? 'habilitado' : 'deshabilitado'}.</p>
        {preflight.issues.map((issue, i) => <div className="alert error" key={i}>{issue}</div>)}
        <div className="table-scroll"><table className="compact-table">
          <thead><tr><th>Mov.</th><th>ID</th><th>Cuenta local</th><th>Cuenta WS</th><th>Validación</th></tr></thead>
          <tbody>{preflight.accounts.map((item, i) => <tr key={i}>
            <td>{item.movement}</td><td>{item.accountId}</td><td>{item.localLabel}</td>
            <td>{item.remoteDescription ?? '—'}</td><td>{item.found ? 'Encontrada' : 'Sin validar'}</td>
          </tr>)}</tbody>
        </table></div>
        {preflight.warnings.map((warning, i) => <p key={i}>{warning}</p>)}
      </section>
    )}

    {stockResult && (
      <div className="info-box ready" role="status">
        <PackageCheck size={20}/>
        <div>
          <strong>Existencias actualizadas por recepción de {stockResult.number}:</strong>{' '}
          {stockResult.stockAdjustments.map(s =>
            `${s.articleDescription}: ${s.previousStock} → ${s.newStock} (+${s.quantityReceived})`,
          ).join(' · ')}
        </div>
      </div>
    )}

    {/* Hoja de Documento Comercial: Orden de Compra */}
    <section className="panel">
      <div className="panel-title">
        <div>
          <span className="doc-kicker">Orden de Compra</span>
          <h2>{order.number}</h2>
          <p>Proveedor: <strong>{order.supplier}</strong></p>
        </div>
        <div className="detail-badges">
          <span className={statusPillClass(order.status)}>{order.status}</span>
          {order.externalEntryNumber && (
            <span className="pill ok">Asiento WS #{order.externalEntryNumber}</span>
          )}
          <strong className="detail-total">{moneyRD(order.total)}</strong>
        </div>
      </div>

      {order.status === 'Anulada' ? (
        <div className="stepper-cancelled">
          <Ban size={17}/> Orden anulada el {fmtUtc(order.cancelledAtUtc)}. Sin afectación patrimonial ni de inventario.
        </div>
      ) : (
        <ol className="stepper" aria-label="Progreso de la orden">
          {STEPS.map((step, idx) => {
            const done = activeStepIndex >= idx;
            const current = activeStepIndex === idx;
            const ts = idx === 0 ? order.createdAtUtc
              : idx === 1 ? order.approvedAtUtc
              : idx === 2 ? order.receivedAtUtc
              : order.accountedAtUtc;
            return (
              <li key={step} className={'step ' + (done ? 'done ' : '') + (current ? 'current' : '')}>
                <span className="step-dot">{idx + 1}</span>
                <div>
                  <strong>{step}</strong>
                  <small>{fmtUtc(ts)}</small>
                </div>
              </li>
            );
          })}
        </ol>
      )}

      <dl className="meta-grid">
        <div><dt>Fecha de emisión</dt><dd className="tabular">{order.orderDate}</dd></div>
        <div><dt>Proveedor comercial</dt><dd>{order.supplier}</dd></div>
        <div><dt>Departamento solicitante</dt><dd>{order.department}</dd></div>
        <div><dt>Responsable solicitante</dt><dd>{order.employee}</dd></div>
      </dl>

      <div className="table-scroll">
        <table>
          <thead>
            <tr>
              <th>Artículo</th>
              <th>Clasificación inventario</th>
              <th>Unidad</th>
              <th className="align-right">Stock almacén</th>
              <th className="align-right">Cantidad</th>
              <th className="align-right">Costo unitario</th>
              <th className="align-right">Subtotal</th>
            </tr>
          </thead>
          <tbody>
            {order.lines.map(l => (
              <tr key={l.id ?? l.articleId}>
                <td><strong>{l.article}</strong></td>
                <td><span className="pill no-dot">{l.inventoryTypeName ?? `Tipo ${l.inventoryTypeId}`}</span></td>
                <td>{l.unitMeasure}</td>
                <td className="align-right tabular">
                  {l.currentArticleStock ?? '—'}
                  {order.status === 'Aprobada' && l.currentArticleStock !== undefined && (
                    <small className="subcell">Post-recepción: {l.currentArticleStock + l.quantity}</small>
                  )}
                </td>
                <td className="align-right tabular">{l.quantity}</td>
                <td className="align-right">{moneyRD(l.unitCost)}</td>
                <td className="align-right"><strong>{moneyRD(l.quantity * l.unitCost)}</strong></td>
              </tr>
            ))}
          </tbody>
          <tfoot>
            <tr className="totals-row">
              <td colSpan={4}>
                <strong>Total de la orden ({order.lines.length} renglón{order.lines.length === 1 ? '' : 'es'})</strong>
              </td>
              <td className="align-right tabular">
                <strong>{order.lines.reduce((s, l) => s + l.quantity, 0)} uds.</strong>
              </td>
              <td></td>
              <td className="align-right"><strong>{moneyRD(order.total)}</strong></td>
            </tr>
          </tfoot>
        </table>
      </div>
    </section>

    {/* Comprobante Contable de Negocio + Inspector Técnico OpenAPI Colapsable */}
    {preview && (
      <section className="panel">
        <div className="panel-title">
          <div>
            <h2>Comprobante Contable · Partida Doble</h2>
            <p>
              Auxiliar #{preview.auxiliarySystemId} (Compras) ·
              {preflight?.catalogReachable ? ' Catálogo WS consultado (solo lectura)' : preview.configured ? ' WS configurado (conexión aún sin validar)' : ' Modo local / vista previa'}
            </p>
          </div>
          <div className="detail-badges">
            <span className={'pill ' + (preview.isBalanced ? 'ok' : 'off')}>
              <Scale size={12}/> {preview.isBalanced ? 'Cuadrado (DB = CR)' : 'Descuadrado'}
            </span>
            {batch && <span className={statusPillClass(batch.status)}>Sync: {batch.status}</span>}
          </div>
        </div>

        {preview.blockReason && batch?.status !== 'Enviado' && (
          <div className="audit-banner">
            <AlertTriangle size={16}/> <span>{preview.blockReason}</span>
          </div>
        )}

        {batch && (
          <div className="audit-summary-grid">
            <div className="audit-kpi">
              <span>Estado sincronización</span>
              <strong><span className={statusPillClass(batch.status)}>{batch.status}</span></strong>
            </div>
            <div className="audit-kpi">
              <span>Número de asiento WS</span>
              <strong className="tabular">{batch.externalEntryNumber ? `#${batch.externalEntryNumber}` : 'Sin asignar'}</strong>
            </div>
            <div className="audit-kpi">
              <span>Respuesta HTTP</span>
              <strong className="mono">{batch.httpStatusCode ?? '—'}</strong>
            </div>
            <div className="audit-kpi">
              <span>Intentos / Última actividad</span>
              <strong>{batch.attempts} · {fmtUtc(batch.sentAtUtc ?? batch.lastAttemptAtUtc)}</strong>
            </div>
          </div>
        )}

        {batch?.errorMessage && (
          <div className="alert error audit-inline-alert" role="alert">
            <strong>Detalle del rechazo / error WS:</strong> {batch.errorMessage}
          </div>
        )}

        <div className="table-scroll">
          <table>
            <thead>
              <tr>
                <th>Mov.</th>
                <th>Cuenta Contable</th>
                <th>Tipo de Inventario</th>
                <th>Concepto</th>
                <th className="align-right">Débito (DB)</th>
                <th className="align-right">Crédito (CR)</th>
                <th className="align-right">Ref. WS</th>
              </tr>
            </thead>
            <tbody>
              {linesToRender.map((line, i) => (
                <tr key={line.id || i}>
                  <td><span className={'pill no-dot ' + (line.movement === 'DB' ? 'info' : 'ok')}>{line.movement}</span></td>
                  <td><strong>{line.accountLabel || `Cuenta ${line.accountId}`}</strong></td>
                  <td>{line.inventoryTypeId > 0 ? `#${line.inventoryTypeId} · ${line.inventoryTypeName}` : line.inventoryTypeName}</td>
                  <td>{line.description}</td>
                  <td className="align-right">{line.movement === 'DB' ? moneyRD(line.amount) : '—'}</td>
                  <td className="align-right">{line.movement === 'CR' ? moneyRD(line.amount) : '—'}</td>
                  <td className="align-right tabular">
                    {line.externalLineId ? `#${line.externalLineId}` : '—'}
                    {line.postBalance !== null && (
                      <small className="subcell">Bal: {moneyRD(line.postBalance)}</small>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
            <tfoot>
              <tr className="totals-row">
                <td colSpan={4}><strong>Totales de comprobación</strong></td>
                <td className="align-right"><strong>{moneyRD(preview.totalDebit)}</strong></td>
                <td className="align-right"><strong>{moneyRD(preview.totalCredit)}</strong></td>
                <td className="align-right">
                  <span className={'pill ' + (preview.isBalanced ? 'ok' : 'off')}>
                    {preview.isBalanced ? 'Cuadrado' : 'Error'}
                  </span>
                </td>
              </tr>
            </tfoot>
          </table>
        </div>

        {/* Barra plegable para separar documento financiero de la consola técnica JSON/HTTP */}
        <div className="inspector-toggle-bar">
          <div style={{ display: 'flex', alignItems: 'center', gap: 8, fontSize: 12.5 }} className="muted">
            <Code2 size={15}/>
            <span>Inspector técnico de integración OpenAPI (`POST /entradas-contables/lote`)</span>
          </div>
          <button
            type="button"
            className="button secondary sm"
            aria-expanded={inspectorOpen}
            onClick={() => setInspectorOpen(v => !v)}
          >
            {inspectorOpen ? <ChevronUp size={14}/> : <ChevronDown size={14}/>}
            {inspectorOpen ? 'Ocultar JSON / HTTP' : 'Inspeccionar contrato JSON / HTTP'}
          </button>
        </div>

        {inspectorOpen && <>
          <div className="tabs" role="tablist" aria-label="Inspector técnico WS">
            <button
              type="button"
              role="tab"
              aria-selected={inspectorTab === 'payload'}
              className={'tab ' + (inspectorTab === 'payload' ? 'active' : '')}
              onClick={() => setInspectorTab('payload')}
            >
              <FileJson size={14}/> Payload JSON enviado
            </button>
            <button
              type="button"
              role="tab"
              aria-selected={inspectorTab === 'response'}
              className={'tab ' + (inspectorTab === 'response' ? 'active' : '')}
              onClick={() => setInspectorTab('response')}
            >
              <Server size={14}/> Respuesta WS {batch?.httpStatusCode ? `(HTTP ${batch.httpStatusCode})` : ''}
            </button>
          </div>

          {inspectorTab === 'payload' && (
            <div className="code-panel">
              <div className="code-panel-head">
                <span className="mono">POST /api/v1/public/entradas-contables/lote · Header: X-Api-Key</span>
                <button type="button" className="button secondary sm" onClick={() => void copyPayload()}>
                  {copied ? <Check size={13}/> : <Copy size={13}/>} {copied ? 'Copiado' : 'Copiar JSON'}
                </button>
              </div>
              <pre className="code-block">{payloadText}</pre>
            </div>
          )}

          {inspectorTab === 'response' && (
            <div className="code-panel">
              <div className="code-panel-head">
                <span className="mono">
                  {batch
                    ? `HTTP ${batch.httpStatusCode ?? 'N/A'} · Asiento #${batch.externalEntryNumber ?? '—'} · ${fmtUtc(batch.sentAtUtc ?? batch.lastAttemptAtUtc)}`
                    : 'Aún no se ha transmitido este asiento al WS de Contabilidad.'}
                </span>
                {canAccount && batch?.externalEntryNumber && (
                  <button
                    type="button"
                    className="button secondary sm"
                    disabled={!!busyAction}
                    onClick={() => handleVerifyRemote(batch.externalEntryNumber!)}
                  >
                    <ExternalLink size={13}/> Consultar en vivo (GET ?numeroAsiento={batch.externalEntryNumber})
                  </button>
                )}
              </div>
              <pre className="code-block">
                {batch?.responsePayloadJson || (batch?.errorMessage ?? 'Sin respuesta registrada todavía.')}
              </pre>

              {verification && (
                <div className="remote-verify-box">
                  <h3>
                    <ShieldCheck size={16}/> Verificación en vivo · GET /api/v1/public/entradas-contables?numeroAsiento={verification.numeroAsiento}
                  </h3>
                  {verification.connected ? (
                    <div className="table-scroll">
                      <table>
                        <thead>
                          <tr>
                            <th>ID Entrada</th>
                            <th>Auxiliar</th>
                            <th>Cuenta</th>
                            <th>Mov.</th>
                            <th>Fecha</th>
                            <th className="align-right">Monto</th>
                            <th>Estado</th>
                          </tr>
                        </thead>
                        <tbody>
                          {verification.entries.map(e => (
                            <tr key={e.id}>
                              <td className="mono">#{e.id}</td>
                              <td>{e.sistemaAuxiliarId} - {e.sistemaAuxiliarNombre}</td>
                              <td>{e.cuentaContableId} - {e.cuentaContableDescripcion}</td>
                              <td><span className="pill no-dot">{e.tipoMovimiento}</span></td>
                              <td>{e.fechaAsiento}</td>
                              <td className="align-right"><strong>{moneyRD(e.monto)}</strong></td>
                              <td><span className={'pill ' + (e.estado ? 'ok' : 'off')}>{e.estado ? 'Activa' : 'Anulada'}</span></td>
                            </tr>
                          ))}
                        </tbody>
                      </table>
                    </div>
                  ) : (
                    <div className="alert error">{verification.errorMessage}</div>
                  )}
                </div>
              )}
            </div>
          )}
        </>}
      </section>
    )}
  </>;
}
