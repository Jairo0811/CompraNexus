import { useEffect, useMemo, useState } from 'react';
import { Link } from 'react-router-dom';
import {
  ClipboardList, Plus, Pencil, Trash2, Search, CheckCircle2, PackageCheck, Send, ArrowRight,
} from 'lucide-react';
import { api, errorMessage, moneyRD } from '../api';
import { canApprove, canReceive, isEditable, statusPillClass } from '../orderRules';
import type { Lookup, Order } from '../types';

type QueueKey = 'all' | 'Borrador' | 'Aprobada' | 'Recibida' | 'Contabilizada' | 'Anulada';

const QUEUES: { key: QueueKey; label: string }[] = [
  { key: 'all', label: 'Todas' },
  { key: 'Borrador', label: 'Borradores' },
  { key: 'Aprobada', label: 'Por recibir' },
  { key: 'Recibida', label: 'Por contabilizar' },
  { key: 'Contabilizada', label: 'Contabilizadas' },
  { key: 'Anulada', label: 'Anuladas' },
];

function summarizeLines(order: Order): string {
  if (!order.lines.length) return 'Sin artículos';
  const names = order.lines.map(l => l.article).filter(Boolean);
  const head = names.slice(0, 2).join(', ');
  const extra = names.length > 2 ? ` +${names.length - 2}` : '';
  return `${order.lines.length} renglón(es)${head ? ' · ' + head + extra : ''}`;
}

export function PurchaseOrders({
  canPurchase = true,
  canAccount = true,
}: {
  canPurchase?: boolean;
  canAccount?: boolean;
}) {
  const [rows, setRows] = useState<Order[]>([]);
  const [departments, setDepartments] = useState<Lookup[]>([]);
  const [queue, setQueue] = useState<QueueKey>('all');
  const [search, setSearch] = useState('');
  const [departmentId, setDepartmentId] = useState('');
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const [busyId, setBusyId] = useState<number | null>(null);
  const [loading, setLoading] = useState(true);

  const load = async () => {
    const [orders, deps] = await Promise.all([
      api<Order[]>('/purchase-orders'),
      api<Lookup[]>('/departments').catch(() => [] as Lookup[]),
    ]);
    setRows(orders);
    setDepartments(deps);
  };

  useEffect(() => {
    void load().catch(e => setError(errorMessage(e))).finally(() => setLoading(false));
  }, []);

  const counts = useMemo(() => {
    const map: Record<QueueKey, number> = {
      all: rows.length,
      Borrador: 0,
      Aprobada: 0,
      Recibida: 0,
      Contabilizada: 0,
      Anulada: 0,
    };
    for (const r of rows) {
      if (r.status in map) map[r.status as QueueKey] += 1;
    }
    return map;
  }, [rows]);

  const filtered = useMemo(() => {
    const term = search.trim().toLowerCase();
    return rows.filter(r => {
      if (queue !== 'all' && r.status !== queue) return false;
      if (departmentId && r.departmentId !== Number(departmentId)) return false;
      if (!term) return true;
      return (
        r.number.toLowerCase().includes(term)
        || r.supplier.toLowerCase().includes(term)
        || r.employee.toLowerCase().includes(term)
        || r.department.toLowerCase().includes(term)
        || r.lines.some(l => (l.article ?? '').toLowerCase().includes(term))
      );
    });
  }, [rows, queue, departmentId, search]);

  const filteredTotal = useMemo(
    () => filtered.filter(r => r.status !== 'Anulada').reduce((sum, r) => sum + r.total, 0),
    [filtered],
  );

  async function quickApprove(order: Order) {
    if (busyId) return;
    setBusyId(order.id);
    setError('');
    setNotice('');
    try {
      await api(`/purchase-orders/${order.id}/approve`, { method: 'POST' });
      await load();
      setNotice(`Orden ${order.number} aprobada. Ya puede recibirse en almacén.`);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusyId(null);
    }
  }

  async function remove(order: Order) {
    if (!confirm(`¿Eliminar el borrador ${order.number}?`)) return;
    setBusyId(order.id);
    setError('');
    setNotice('');
    try {
      await api('/purchase-orders/' + order.id, { method: 'DELETE' });
      await load();
      setNotice(`Borrador ${order.number} eliminado.`);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusyId(null);
    }
  }

  return <>
    {notice && <div className="alert success" role="status">{notice}</div>}
    {error && <div className="alert error" role="alert">{error}</div>}

    <section className="panel">
      <div className="panel-title">
        <div>
          <h2>Bandeja de órdenes de compra</h2>
          <p>Ciclo corporativo: Borrador → Aprobada → Recibida (+Existencia) → Contabilizada (WS)</p>
        </div>
        {canPurchase && (
          <Link className="button" to="/orders/new">
            <Plus size={16}/> Nueva orden de compra
          </Link>
        )}
      </div>

      <div className="queue-tabs" role="tablist" aria-label="Filtrar órdenes por etapa">
        {QUEUES.map(q => (
          <button
            key={q.key}
            type="button"
            role="tab"
            aria-selected={queue === q.key}
            className={'queue-tab ' + (queue === q.key ? 'active' : '')}
            onClick={() => setQueue(q.key)}
          >
            {q.label}
            <span className="queue-count">{counts[q.key]}</span>
          </button>
        ))}
      </div>

      <div className="toolbar">
        <div className="toolbar-group">
          <label className="searchbox">
            <Search size={16}/>
            <input
              aria-label="Buscar órdenes"
              placeholder="Buscar por folio OC, proveedor, solicitante o artículo..."
              value={search}
              onChange={e => setSearch(e.target.value)}
            />
          </label>
          <select
            aria-label="Filtrar por departamento"
            className="inline-select"
            value={departmentId}
            onChange={e => setDepartmentId(e.target.value)}
          >
            <option value="">Todos los departamentos</option>
            {departments.map(d => (
              <option key={d.id} value={d.id}>{d.name}</option>
            ))}
          </select>
        </div>
        <small className="tabular">
          {filtered.length} orden(es) · Monto activo: <strong>{moneyRD(filteredTotal)}</strong>
        </small>
      </div>

      <div className="table-scroll">
        <table>
          <thead>
            <tr>
              <th>Folio / Artículos</th>
              <th>Fecha</th>
              <th>Proveedor</th>
              <th>Departamento / Solicitante</th>
              <th>Estado</th>
              <th>Contabilidad</th>
              <th className="align-right">Total</th>
              <th className="align-right">Operación</th>
            </tr>
          </thead>
          <tbody>
            {filtered.map(row => (
              <tr key={row.id}>
                <td>
                  <Link to={'/orders/' + row.id} className="order-link">{row.number}</Link>
                  <small className="subcell">{summarizeLines(row)}</small>
                </td>
                <td className="tabular">{row.orderDate}</td>
                <td><strong>{row.supplier}</strong></td>
                <td>
                  {row.department}
                  <small className="subcell">{row.employee}</small>
                </td>
                <td><span className={statusPillClass(row.status)}>{row.status}</span></td>
                <td>
                  {row.externalEntryNumber
                    ? <span className="pill ok">Asiento #{row.externalEntryNumber}</span>
                    : row.accountingStatus
                      ? <span className={statusPillClass(row.accountingStatus)}>{row.accountingStatus}</span>
                      : <span className="muted">—</span>}
                </td>
                <td className="align-right"><strong>{moneyRD(row.total)}</strong></td>
                <td>
                  <div className="table-actions">
                    {canPurchase && canApprove(row.status) && (
                      <button
                        type="button"
                        className="button sm"
                        disabled={busyId === row.id}
                        onClick={() => void quickApprove(row)}
                        title="Aprobar orden para habilitar recepción en almacén"
                      >
                        <CheckCircle2 size={14}/>
                        {busyId === row.id ? 'Aprobando...' : 'Aprobar'}
                      </button>
                    )}

                    {canPurchase && canReceive(row.status) && (
                      <Link to={'/orders/' + row.id} className="button sm">
                        <PackageCheck size={14}/> Recibir stock
                      </Link>
                    )}

                    {canAccount && row.status === 'Recibida' && !row.externalEntryNumber && (
                      <Link to={'/orders/' + row.id} className="button sm">
                        <Send size={13}/> Contabilizar
                      </Link>
                    )}

                    {(!((canPurchase && (canApprove(row.status) || canReceive(row.status)))
                      || (canAccount && row.status === 'Recibida' && !row.externalEntryNumber))
                      || canApprove(row.status)) && (
                      <Link
                        to={'/orders/' + row.id}
                        className="button secondary sm"
                        aria-label={'Ver detalle ' + row.number}
                      >
                        Abrir <ArrowRight size={13}/>
                      </Link>
                    )}

                    {canPurchase && isEditable(row.status) && (
                      <Link
                        to={`/orders/${row.id}/edit`}
                        className="icon-button"
                        aria-label={'Editar ' + row.number}
                        title="Editar orden en borrador"
                      >
                        <Pencil size={15}/>
                      </Link>
                    )}

                    {canPurchase && row.status === 'Borrador' && (
                      <button
                        type="button"
                        className="icon-button red"
                        disabled={busyId === row.id}
                        aria-label={'Eliminar ' + row.number}
                        title="Eliminar borrador"
                        onClick={() => void remove(row)}
                      >
                        <Trash2 size={15}/>
                      </button>
                    )}
                  </div>
                </td>
              </tr>
            ))}
            {loading && <tr><td colSpan={8} className="loading">Cargando órdenes de compra...</td></tr>}
            {!loading && filtered.length === 0 && (
              <tr>
                <td colSpan={8} className="empty">
                  <ClipboardList size={28}/>
                  <p>
                    {rows.length === 0
                      ? 'No hay órdenes de compra registradas todavía.'
                      : 'Ninguna orden coincide con el filtro o búsqueda actual.'}
                  </p>
                  {rows.length === 0 && canPurchase && (
                    <Link to="/orders/new" className="button sm">
                      <Plus size={14}/> Emitir primera orden
                    </Link>
                  )}
                </td>
              </tr>
            )}
          </tbody>
        </table>
      </div>
    </section>
  </>;
}
