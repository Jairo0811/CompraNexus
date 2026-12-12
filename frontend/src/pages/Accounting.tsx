import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { Link2, RefreshCw, Server, Eye, ShieldCheck, CheckCircle2, AlertTriangle } from 'lucide-react';
import { api, errorMessage, moneyRD } from '../api';
import { Modal } from '../components/Modal';
import { statusPillClass } from '../orderRules';
import type {
  AccountingBatch, AccountingConfigStatus, AccountingSendResult, RemoteCatalog, RemoteVerification,
} from '../types';

function fmtUtc(iso: string | null): string {
  if (!iso) return '—';
  const d = new Date(iso);
  return Number.isNaN(d.getTime()) ? iso : d.toLocaleString('es-DO', { dateStyle: 'short', timeStyle: 'short' });
}

export function Accounting() {
  const [batches, setBatches] = useState<AccountingBatch[]>([]);
  const [configured, setConfigured] = useState(false);
  const [config, setConfig] = useState<AccountingConfigStatus | null>(null);
  const [catalog, setCatalog] = useState<RemoteCatalog | null>(null);
  const [inspecting, setInspecting] = useState<AccountingBatch | null>(null);
  const [inspectTab, setInspectTab] = useState<'lines' | 'payload' | 'response'>('lines');
  const [verification, setVerification] = useState<RemoteVerification | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');

  const load = async () => {
    const result = await api<{
      configured: boolean;
      config: AccountingConfigStatus;
      batches: AccountingBatch[];
    }>('/accounting');
    setBatches(result.batches);
    setConfigured(result.configured);
    setConfig(result.config);
  };

  useEffect(() => {
    void load().catch(e => setError(errorMessage(e)));
  }, []);

  async function retryAll() {
    setBusy('retryAll'); setError(''); setNotice('');
    try {
      const result = await api<{ sent: number; remaining: number; rejected: number }>('/accounting/retry', { method: 'POST' });
      setNotice(`Envío de lotes pendientes sin intentos previos: ${result.sent} confirmados · ${result.remaining} pendientes · ${result.rejected} rechazados. Los resultados inciertos requieren conciliación manual.`);
      await load();
    } catch (e) { setError(errorMessage(e)); }
    finally { setBusy(null); }
  }

  async function retryOne(batch: AccountingBatch) {
    setBusy('retry-' + batch.id); setError(''); setNotice('');
    try {
      const res = await api<AccountingSendResult>(`/accounting/batches/${batch.id}/retry`, { method: 'POST' });
      setNotice(res.message);
      if (inspecting?.id === batch.id) setInspecting(res.batch);
      await load();
    } catch (e) { setError(errorMessage(e)); }
    finally { setBusy(null); }
  }

  async function checkRemoteCatalog() {
    setBusy('catalog'); setError(''); setNotice('');
    try {
      const res = await api<RemoteCatalog>('/accounting/remote-catalog');
      setCatalog(res);
      if (res.connected) {
        setNotice(`Conexión exitosa con WS Contabilidad: ${res.auxiliarySystems.length} sistemas auxiliares y ${res.accounts.length} cuentas activas.`);
      } else {
        setError(res.errorMessage ?? 'No se pudo consultar el catálogo del WS.');
      }
    } catch (e) { setError(errorMessage(e)); }
    finally { setBusy(null); }
  }

  async function verifyRemote(numeroAsiento: number) {
    setBusy('verify-' + numeroAsiento); setError(''); setNotice('');
    try {
      const res = await api<RemoteVerification>('/accounting/verify/' + numeroAsiento);
      setVerification(res);
      setInspectTab('response');
      if (res.connected) {
        setNotice(`El WS devolvió ${res.entries.length} movimiento(s) del asiento #${numeroAsiento}. Esta consulta no concilia automáticamente el lote.`);
      } else {
        setError(res.errorMessage ?? 'No se pudo verificar el asiento remoto.');
      }
    } catch (e) { setError(errorMessage(e)); }
    finally { setBusy(null); }
  }

  return <>
    {notice && <div className="alert success" role="status">{notice}</div>}
    {error && <div className="alert error" role="alert">{error}</div>}

    <div className={'info-box ' + (config?.remotePostingEnabled ? 'ready' : '')}>
      <Link2 size={18}/>
      <div className="ws-config-summary">
        <strong>{!configured ? 'WS Contabilidad sin configurar' : config?.remotePostingEnabled ? 'WS configurado · envíos habilitados' : 'WS configurado · envío deshabilitado (conexión no verificada)'}</strong>
        {config && (
          <small>
            URL: <span className="mono">{config.baseUrl || '(vacía)'}</span> ·
            X-Api-Key: <strong>{config.hasApiKey ? 'Presente' : 'Faltante'}</strong> ·
            Auxiliar: <strong>#{config.auxiliarySystemId} (Compras)</strong> ·
            CxP (CR): <strong>{config.accountsPayableAccountLabel}</strong> ·
            Timeout: <strong>{config.timeoutSeconds}s</strong> ·
            POST remoto: <strong>{config.remotePostingEnabled ? 'Autorizado' : 'Deshabilitado por seguridad'}</strong>
          </small>
        )}
      </div>
      <button className="button secondary" disabled={busy === 'catalog'} onClick={() => void checkRemoteCatalog()}>
        <Server size={15}/> {busy === 'catalog' ? 'Consultando WS...' : 'Consultar catálogo del WS'}
      </button>
    </div>

    {catalog && (
      <section className="panel">
        <div className="panel-title">
          <div>
            <h2>Catálogo remoto en vivo (WS Contabilidad)</h2>
            <p>Respuesta directa de GET /api/v1/public/sistemas-auxiliares y /cuentas-contables</p>
          </div>
          <span className={'pill ' + (catalog.connected ? 'ok' : 'off')}>
            {catalog.connected ? <><CheckCircle2 size={12}/> Conectado (HTTP {catalog.httpStatusCode})</> : <><AlertTriangle size={12}/> Sin conexión</>}
          </span>
        </div>
        {catalog.connected ? (
          <div className="catalog-grid">
            <div>
              <h3 className="subpanel-title">Sistemas Auxiliares ({catalog.auxiliarySystems.length})</h3>
              <div className="table-scroll">
                <table className="compact-table">
                  <thead><tr><th>ID</th><th>Nombre</th><th>Estado</th></tr></thead>
                  <tbody>
                    {catalog.auxiliarySystems.map(s => (
                      <tr key={s.id}>
                        <td className="mono"><strong>#{s.id}</strong></td>
                        <td>{s.nombre}</td>
                        <td>
                          {s.id === config?.auxiliarySystemId
                            ? <span className="pill ok">Configurado</span>
                            : <span className="pill">Activo</span>}
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </div>
            <div>
              <h3 className="subpanel-title">Cuentas Contables Transaccionales ({catalog.accounts.length})</h3>
              <div className="table-scroll max-h-320">
                <table className="compact-table">
                  <thead><tr><th>ID</th><th>Descripción</th><th>Tipo</th><th>Origen</th><th className="align-right">Balance</th></tr></thead>
                  <tbody>
                    {catalog.accounts.map(c => (
                      <tr key={c.id}>
                        <td className="mono"><strong>{c.id}</strong></td>
                        <td>{c.descripcion}</td>
                        <td>{c.tipoCuenta}</td>
                        <td><span className={'pill ' + (c.origen === 'DB' ? 'info' : 'ok')}>{c.origen}</span></td>
                        <td className="align-right">{moneyRD(c.balance)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </div>
          </div>
        ) : (
          <div className="alert error audit-inline-alert">{catalog.errorMessage}</div>
        )}
      </section>
    )}

    <section className="panel">
      <div className="panel-title">
        <div>
          <h2>Historial auditable de envíos a Contabilidad</h2>
          <p>Lotes de partida doble enviados a POST /api/v1/public/entradas-contables/lote</p>
        </div>
        <button disabled={!config?.remotePostingEnabled || !!busy} className="button" onClick={() => void retryAll()}>
          <RefreshCw size={16}/> {busy === 'retryAll' ? 'Reintentando...' : 'Enviar pendientes sin intentos'}
        </button>
      </div>
      <div className="table-scroll">
        <table>
          <thead>
            <tr>
              <th>Orden</th>
              <th>Proveedor</th>
              <th>Fecha</th>
              <th>Asiento WS</th>
              <th className="align-right">Total DB / CR</th>
              <th>HTTP</th>
              <th>Estado</th>
              <th>Intentos / Envío</th>
              <th className="align-right">Auditoría</th>
            </tr>
          </thead>
          <tbody>
            {batches.map(b => (
              <tr key={b.id}>
                <td>
                  <Link to={'/orders/' + b.purchaseOrderId} className="order-link"><strong>{b.purchaseOrderNumber}</strong></Link>
                  <small className="subcell">{b.lines.length} líneas · Aux #{b.auxiliarySystemId}</small>
                </td>
                <td>{b.supplierName}</td>
                <td>{b.entryDate}</td>
                <td>{b.externalEntryNumber ? <span className="pill ok">#{b.externalEntryNumber}</span> : <span className="muted">—</span>}</td>
                <td className="align-right"><strong>{moneyRD(b.totalDebit)}</strong></td>
                <td className="mono">{b.httpStatusCode ?? '—'}</td>
                <td><span className={statusPillClass(b.status)}>{b.status}</span></td>
                <td>{b.attempts}<small className="subcell">{fmtUtc(b.sentAtUtc ?? b.lastAttemptAtUtc)}</small></td>
                <td>
                  <div className="table-actions">
                    <button className="icon-button" title="Inspeccionar JSON y respuesta"
                      aria-label={'Inspeccionar ' + b.purchaseOrderNumber}
                      onClick={() => { setInspecting(b); setInspectTab('lines'); setVerification(null); }}>
                      <Eye size={16}/>
                    </button>
                    {config?.remotePostingEnabled && (b.status === 'Pendiente' || b.status === 'Rechazado')
                      && b.attempts < (config?.maxAttempts ?? 5) && (
                      <button className="icon-button" title="Reenviar lote" disabled={!!busy}
                        aria-label={'Reintentar ' + b.purchaseOrderNumber}
                        onClick={() => void retryOne(b)}>
                        <RefreshCw size={16}/>
                      </button>
                    )}
                    {configured && (b.status === 'Enviado' || b.status === 'PorVerificar')
                      && b.externalEntryNumber && (
                      <button className="icon-button" title="Verificar en WS Contabilidad" disabled={!!busy}
                        aria-label={'Verificar ' + b.purchaseOrderNumber}
                        onClick={() => { setInspecting(b); void verifyRemote(b.externalEntryNumber!); }}>
                        <ShieldCheck size={16}/>
                      </button>
                    )}
                  </div>
                </td>
              </tr>
            ))}
            {batches.length === 0 && (
              <tr>
                <td colSpan={9} className="empty">
                  No hay lotes contables registrados. En una orden recibida puedes validar el WS y preparar un asiento local antes de habilitar envíos.
                </td>
              </tr>
            )}
          </tbody>
        </table>
      </div>
    </section>

    {inspecting && (
      <Modal wide title={`Auditoría contable · ${inspecting.purchaseOrderNumber}`}
        subtitle={`${inspecting.description} · Auxiliar #${inspecting.auxiliarySystemId}`}
        onClose={() => { setInspecting(null); setVerification(null); }}>
        <div className="audit-modal-body">
          <div className="audit-summary-grid">
            <div className="audit-kpi"><span>Estado</span><strong><span className={statusPillClass(inspecting.status)}>{inspecting.status}</span></strong></div>
            <div className="audit-kpi"><span>Asiento externo</span><strong>{inspecting.externalEntryNumber ? `#${inspecting.externalEntryNumber}` : '—'}</strong></div>
            <div className="audit-kpi"><span>HTTP</span><strong className="mono">{inspecting.httpStatusCode ?? '—'}</strong></div>
            <div className="audit-kpi"><span>Fecha envío</span><strong>{fmtUtc(inspecting.sentAtUtc ?? inspecting.lastAttemptAtUtc)}</strong></div>
          </div>

          {inspecting.errorMessage && <div className="alert error">{inspecting.errorMessage}</div>}

          <div className="tabs">
            <button type="button" className={'tab ' + (inspectTab === 'lines' ? 'active' : '')} onClick={() => setInspectTab('lines')}>Partida doble ({inspecting.lines.length})</button>
            <button type="button" className={'tab ' + (inspectTab === 'payload' ? 'active' : '')} onClick={() => setInspectTab('payload')}>Payload JSON</button>
            <button type="button" className={'tab ' + (inspectTab === 'response' ? 'active' : '')} onClick={() => setInspectTab('response')}>Respuesta WS</button>
          </div>

          {inspectTab === 'lines' && (
            <div className="table-scroll">
              <table className="compact-table">
                <thead><tr><th>Mov.</th><th>Cuenta</th><th>Tipo Inv.</th><th className="align-right">Monto</th><th className="align-right">Balance WS</th></tr></thead>
                <tbody>
                  {inspecting.lines.map(l => (
                    <tr key={l.id}>
                      <td><span className={'pill ' + (l.movement === 'DB' ? 'info' : 'ok')}>{l.movement}</span></td>
                      <td><strong>{l.accountLabel}</strong></td>
                      <td>{l.inventoryTypeName}</td>
                      <td className="align-right">{moneyRD(l.amount)}</td>
                      <td className="align-right">{l.postBalance !== null ? moneyRD(l.postBalance) : '—'}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}

          {inspectTab === 'payload' && (
            <pre className="code-block">{inspecting.requestPayloadJson || '{}'}</pre>
          )}

          {inspectTab === 'response' && <>
            <pre className="code-block">{inspecting.responsePayloadJson || inspecting.errorMessage || 'Sin respuesta aún.'}</pre>
            {verification && verification.connected && (
              <div className="remote-verify-box">
                <h3><ShieldCheck size={15}/> Confirmación en vivo (WS Contabilidad · Asiento #{verification.numeroAsiento})</h3>
                <pre className="code-block">{JSON.stringify(verification.entries, null, 2)}</pre>
              </div>
            )}
          </>}
        </div>
      </Modal>
    )}
  </>;
}
