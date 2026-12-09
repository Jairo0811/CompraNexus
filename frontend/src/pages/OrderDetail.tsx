import { useCallback, useEffect, useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import {
  ArrowLeft, CheckCircle2, PackageCheck, Ban, Send, RefreshCw, ShieldCheck,
  Copy, Check, FileJson, Server, Scale, AlertTriangle, ExternalLink,
} from 'lucide-react';
import { api, errorMessage, moneyRD } from '../api';
import { canApprove, canCancel, canReceive, statusPillClass } from '../orderRules';
import type {
  AccountingPreview, AccountingSendResult, Order, ReceiveOrderResult, RemoteVerification,
} from '../types';

type AuditTab = 'lines' | 'payload' | 'response';

const STEPS = ['Borrador', 'Aprobada', 'Recibida', 'Contabilizada'] as const;

function fmtUtc(iso: string | null): string {
  if (!iso) return '—';
  const d = new Date(iso);
  return Number.isNaN(d.getTime())
    ? iso
    : d.toLocaleString('es-DO', { dateStyle: 'short', timeStyle: 'medium' });
}

export function OrderDetail({ canPurchase = true, canAccount = true }: { canPurchase?: boolean; canAccount?: boolean }) {
  const { id } = useParams();
  const orderId = Number(id);

  const [order, setOrder] = useState<Order | null>(null);
  const [preview, setPreview] = useState<AccountingPreview | null>(null);
  const [stockResult, setStockResult] = useState<ReceiveOrderResult | null>(null);
  const [verification, setVerification] = useState<RemoteVerification | null>(null);
  const [tab, setTab] = useState<AuditTab>('lines');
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
  }, [orderId]);

  useEffect(() => {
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
    setNotice('Orden aprobada. Ya está lista para recibir mercancía.');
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
    if (res.batch.status === 'Error' || res.batch.status === 'Rechazado') {
      setTab('response');
    }
  });

  const handleVerifyRemote = (numeroAsiento: number) => void runAction('verify', async () => {
    const res = await api<RemoteVerification>('/accounting/verify/' + numeroAsiento);
    setVerification(res);
    setTab('response');
    if (res.connected) {
      setNotice(`Verificación remota completada: ${res.entries.length} movimiento(s) confirmados en WS Contabilidad para el asiento #${numeroAsiento}.`);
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

  if (loading) return <div className="panel loading">Cargando detalle de la orden...</div>;
  if (!order) return <div className="alert error" role="alert">{error || 'Orden de compra no encontrada.'}</div>;

  const batch = preview?.existingBatch ?? null;
  const activeStepIndex = STEPS.indexOf(order.status as typeof STEPS[number]);
  const linesToRender = batch?.lines ?? preview?.lines ?? [];
  const payloadText = batch?.requestPayloadJson ?? preview?.payloadJson ?? '{}';

  const sendButtonLabel = () => {
    if (busyAction === 'send') return 'Transmitiendo al WS...';
    if (batch?.status === 'Error') return 'Reintentar envío';
    if (batch?.status === 'Rechazado') return 'Reenviar con configuración actual';
    return 'Enviar a Contabilidad';
  };

  return <>
    <div className="detail-nav">
      <Link to="/orders" className="button secondary"><ArrowLeft size={16}/> Volver a órdenes</Link>
      <div className="detail-nav-right">
        {canPurchase && canApprove(order.status) && (
          <button className="button" disabled={!!busyAction} onClick={handleApprove}>
            <CheckCircle2 size={16}/> {busyAction === 'approve' ? 'Aprobando...' : 'Aprobar orden'}
          </button>
        )}
        {canPurchase && canReceive(order.status) && (
          <button className="button" disabled={!!busyAction} onClick={handleReceive}>
            <PackageCheck size={16}/> {busyAction === 'receive' ? 'Recibiendo...' : 'Recibir mercancía (+Stock)'}
          </button>
        )}
        {canAccount && order.status === 'Recibida' && batch?.status !== 'Enviado' && (
          <button className="button" disabled={!!busyAction || !preview?.canSend} onClick={handleSendAccounting}>
            {batch?.status === 'Error' ? <RefreshCw size={16}/> : <Send size={16}/>} {sendButtonLabel()}
          </button>
        )}
        {canAccount && batch?.status === 'Enviado' && batch.externalEntryNumber && (
          <button className="button secondary" disabled={!!busyAction} onClick={() => handleVerifyRemote(batch.externalEntryNumber!)}>
            <ShieldCheck size={16}/> {busyAction === 'verify' ? 'Consultando WS...' : `Verificar Asiento #${batch.externalEntryNumber} en WS`}
          </button>
        )}
        {canPurchase && canCancel(order.status) && (
          <button className="button danger-outline" disabled={!!busyAction} onClick={handleCancel}>
            <Ban size={16}/> Anular
          </button>
        )}
      </div>
    </div>

    {notice && <div className="alert success" role="status">{notice}</div>}
    {error && <div className="alert error" role="alert">{error}</div>}

    {stockResult && (
      <div className="info-box ready" role="status">
        <PackageCheck size={20}/>
        <div>
          <strong>Inventario actualizado al recibir {stockResult.number}:</strong>{' '}
          {stockResult.stockAdjustments.map(s =>
            `${s.articleDescription}: ${s.previousStock} → ${s.newStock} (+${s.quantityReceived})`
          ).join(' · ')}
        </div>
      </div>
    )}

    <section className="panel">
      <div className="panel-title">
        <div>
          <h2>Orden {order.number}</h2>
          <p>{order.supplier} · {order.department} · Solicitante: {order.employee}</p>
        </div>
        <div className="detail-badges">
          <span className={statusPillClass(order.status)}>{order.status}</span>
          {order.externalEntryNumber && (
            <span className="pill ok">WS Asiento #{order.externalEntryNumber}</span>
          )}
          <strong className="detail-total">{moneyRD(order.total)}</strong>
        </div>
      </div>

      {order.status === 'Anulada' ? (
        <div className="stepper-cancelled">
          <Ban size={18}/> Orden anulada el {fmtUtc(order.cancelledAtUtc)}. No afecta existencias ni contabilidad.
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
        <div><dt>Fecha de orden</dt><dd>{order.orderDate}</dd></div>
        <div><dt>Departamento</dt><dd>{order.department}</dd></div>
        <div><dt>Solicitante</dt><dd>{order.employee}</dd></div>
        <div><dt>Proveedor</dt><dd>{order.supplier}</dd></div>
      </dl>

      <div className="table-scroll">
        <table>
          <thead>
            <tr>
              <th>Artículo</th>
              <th>Tipo de inventario</th>
              <th>Unidad</th>
              <th className="align-right">Existencia actual</th>
              <th className="align-right">Cantidad</th>
              <th className="align-right">Costo unitario</th>
              <th className="align-right">Subtotal</th>
            </tr>
          </thead>
          <tbody>
            {order.lines.map(l => (
              <tr key={l.id ?? l.articleId}>
                <td><strong>{l.article}</strong></td>
                <td><span className="pill">{l.inventoryTypeName ?? `Tipo ${l.inventoryTypeId}`}</span></td>
                <td>{l.unitMeasure}</td>
                <td className="align-right">
                  {l.currentArticleStock ?? '—'}
                  {order.status === 'Aprobada' && l.currentArticleStock !== undefined && (
                    <small className="subcell">Al recibir: {l.currentArticleStock + l.quantity}</small>
                  )}
                </td>
                <td className="align-right">{l.quantity}</td>
                <td className="align-right">{moneyRD(l.unitCost)}</td>
                <td className="align-right"><strong>{moneyRD(l.quantity * l.unitCost)}</strong></td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </section>

    {/* Panel principal de auditoría contable para demostración en vivo */}
    {preview && (
      <section className="panel">
        <div className="panel-title">
          <div>
            <h2>Integración Contable · Auditoría WS</h2>
            <p>
              Sistema Auxiliar #{preview.auxiliarySystemId} (Compras) ·
              {preview.configured ? ' WS Contabilidad configurado (X-Api-Key)' : ' WS no configurado (modo vista previa / pendiente)'}
            </p>
          </div>
          <div className="detail-badges">
            <span className={'pill ' + (preview.isBalanced ? 'ok' : 'off')}>
              <Scale size={12}/> {preview.isBalanced ? 'Partida doble cuadrada (DB = CR)' : 'Descuadrado'}
            </span>
            {batch && <span className={statusPillClass(batch.status)}>Sync: {batch.status}</span>}
          </div>
        </div>

        {preview.blockReason && batch?.status !== 'Enviado' && (
          <div className="audit-banner">
            <AlertTriangle size={17}/> <span>{preview.blockReason}</span>
          </div>
        )}

        {batch && (
          <div className="audit-summary-grid">
            <div className="audit-kpi">
              <span>Estado de envío</span>
              <strong><span className={statusPillClass(batch.status)}>{batch.status}</span></strong>
            </div>
            <div className="audit-kpi">
              <span>Asiento externo (WS)</span>
              <strong>{batch.externalEntryNumber ? `#${batch.externalEntryNumber}` : 'Sin asignar'}</strong>
            </div>
            <div className="audit-kpi">
              <span>Código HTTP</span>
              <strong className="mono">{batch.httpStatusCode ?? '—'}</strong>
            </div>
            <div className="audit-kpi">
              <span>Intentos / Fecha envío</span>
              <strong>{batch.attempts} · {fmtUtc(batch.sentAtUtc ?? batch.lastAttemptAtUtc)}</strong>
            </div>
          </div>
        )}

        {batch?.errorMessage && (
          <div className="alert error audit-inline-alert" role="alert">
            <strong>Detalle del error:</strong> {batch.errorMessage}
          </div>
        )}

        <div className="tabs" role="tablist" aria-label="Auditoría del asiento">
          <button type="button" role="tab" aria-selected={tab === 'lines'}
            className={'tab ' + (tab === 'lines' ? 'active' : '')} onClick={() => setTab('lines')}>
            <Scale size={15}/> Vista previa / Partida doble ({linesToRender.length})
          </button>
          <button type="button" role="tab" aria-selected={tab === 'payload'}
            className={'tab ' + (tab === 'payload' ? 'active' : '')} onClick={() => setTab('payload')}>
            <FileJson size={15}/> Payload JSON enviado
          </button>
          <button type="button" role="tab" aria-selected={tab === 'response'}
            className={'tab ' + (tab === 'response' ? 'active' : '')} onClick={() => setTab('response')}>
            <Server size={15}/> Respuesta WS {batch?.httpStatusCode ? `(HTTP ${batch.httpStatusCode})` : ''}
          </button>
        </div>

        {tab === 'lines' && (
          <div className="table-scroll">
            <table>
              <thead>
                <tr>
                  <th>Mov.</th>
                  <th>Tipo Inv.</th>
                  <th>Cuenta Contable</th>
                  <th>Descripción</th>
                  <th className="align-right">Débito (DB)</th>
                  <th className="align-right">Crédito (CR)</th>
                  <th className="align-right">ID WS / Balance Cta.</th>
                </tr>
              </thead>
              <tbody>
                {linesToRender.map((line, i) => (
                  <tr key={line.id || i}>
                    <td><span className={'pill ' + (line.movement === 'DB' ? 'info' : 'ok')}>{line.movement}</span></td>
                    <td>{line.inventoryTypeId > 0 ? `#${line.inventoryTypeId} · ${line.inventoryTypeName}` : line.inventoryTypeName}</td>
                    <td><strong>{line.accountLabel || `Cuenta ${line.accountId}`}</strong></td>
                    <td>{line.description}</td>
                    <td className="align-right">{line.movement === 'DB' ? moneyRD(line.amount) : '—'}</td>
                    <td className="align-right">{line.movement === 'CR' ? moneyRD(line.amount) : '—'}</td>
                    <td className="align-right">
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
                  <td colSpan={4}><strong>Totales de comprobación (Partida Doble)</strong></td>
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
        )}

        {tab === 'payload' && (
          <div className="code-panel">
            <div className="code-panel-head">
              <span className="mono">POST /api/v1/public/entradas-contables/lote · Header: X-Api-Key</span>
              <button type="button" className="button secondary" onClick={() => void copyPayload()}>
                {copied ? <Check size={14}/> : <Copy size={14}/>} {copied ? 'Copiado' : 'Copiar JSON'}
              </button>
            </div>
            <pre className="code-block">{payloadText}</pre>
          </div>
        )}

        {tab === 'response' && (
          <div className="code-panel">
            <div className="code-panel-head">
              <span className="mono">
                {batch
                  ? `HTTP ${batch.httpStatusCode ?? 'N/A'} · Asiento #${batch.externalEntryNumber ?? '—'} · ${fmtUtc(batch.sentAtUtc ?? batch.lastAttemptAtUtc)}`
                  : 'Aún no se ha enviado este asiento al WS de Contabilidad.'}
              </span>
              {canAccount && batch?.externalEntryNumber && (
                <button type="button" className="button secondary" disabled={!!busyAction}
                  onClick={() => handleVerifyRemote(batch.externalEntryNumber!)}>
                  <ExternalLink size={14}/> Consultar en vivo (GET ?numeroAsiento={batch.externalEntryNumber})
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
                            <td><span className="pill">{e.tipoMovimiento}</span></td>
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
      </section>
    )}
  </>;
}
