import { useEffect, useMemo, useState } from 'react';
import { Link } from 'react-router-dom';
import {
  Building2, Boxes, Truck, ClipboardList, ArrowRight, Plus, Link2, Search, AlertCircle,
} from 'lucide-react';
import { api, errorMessage, moneyRD } from '../api';
import { statusPillClass } from '../orderRules';
import type { Order } from '../types';

type Counts = {
  departments: number;
  articles: number;
  suppliers: number;
  orders: number;
  receivedOrders?: number;
  accountedOrders?: number;
  pendingAccountingBatches?: number;
};

function nextStepLabel(status: string): string {
  if (status === 'Borrador') return 'Revisar / Aprobar';
  if (status === 'Aprobada') return 'Recibir almacén';
  if (status === 'Recibida') return 'Contabilizar WS';
  return 'Ver documento';
}

export function Dashboard({ canPurchase = true, canAccount = true }: { canPurchase?: boolean; canAccount?: boolean }) {
  const [stats, setStats] = useState<Counts | null>(null);
  const [orders, setOrders] = useState<Order[]>([]);
  const [error, setError] = useState('');

  useEffect(() => {
    api<Counts>('/dashboard').then(setStats).catch(e => setError(errorMessage(e)));
    api<Order[]>('/purchase-orders').then(setOrders).catch(() => setOrders([]));
  }, []);

  const actionableOrders = useMemo(
    () => orders.filter(o => o.status === 'Borrador' || o.status === 'Aprobada' || o.status === 'Recibida'),
    [orders],
  );

  const activeVolume = useMemo(
    () => orders.filter(o => o.status !== 'Anulada').reduce((sum, o) => sum + o.total, 0),
    [orders],
  );

  const queueToDisplay = actionableOrders.length > 0 ? actionableOrders.slice(0, 6) : orders.slice(0, 6);

  const pendingCount = orders.length > 0
    ? actionableOrders.length
    : (stats?.receivedOrders ?? 0) + (stats?.pendingAccountingBatches ?? 0);

  return <>
    <section className="exec-bar">
      <div>
        <h2>Centro Operativo de Compras</h2>
        <p>Compras conectadas. Emisión de órdenes, recepción de inventario e integración con WS Contabilidad.</p>
      </div>
      <div className="hero-actions">
        {canPurchase && (
          <Link className="button" to="/orders/new">
            <Plus size={16}/> Nueva orden de compra
          </Link>
        )}
        <Link className="button secondary" to="/orders">
          <ClipboardList size={15}/> Bandeja de órdenes
        </Link>
        {canAccount && (
          <Link className="button secondary" to="/accounting">
            <Link2 size={15}/> Auditoría WS
          </Link>
        )}
      </div>
    </section>

    {error && <div className="alert error" role="alert">{error}</div>}

    <div className="stat-grid">
      <Link to="/orders" className="stat-card">
        <div className="stat-card-top">
          <span className="stat-label">Órdenes registradas</span>
          <span className="stat-icon accent"><ClipboardList size={17}/></span>
        </div>
        <strong>{stats?.orders ?? '—'}</strong>
        <small>
          {orders.length > 0
            ? `Volumen activo: ${moneyRD(activeVolume)}`
            : stats?.accountedOrders !== undefined
              ? `${stats.accountedOrders} contabilizada(s)`
              : 'Documentos emitidos'}
        </small>
      </Link>

      <Link to="/orders" className="stat-card">
        <div className="stat-card-top">
          <span className="stat-label">Requieren acción</span>
          <span className="stat-icon"><AlertCircle size={17}/></span>
        </div>
        <strong>{stats ? pendingCount : '—'}</strong>
        <small>
          {orders.length > 0
            ? `${orders.filter(o => o.status === 'Borrador').length} borrador · ${orders.filter(o => o.status === 'Aprobada').length} por recibir · ${orders.filter(o => o.status === 'Recibida').length} por contabilizar`
            : `${stats?.receivedOrders ?? 0} pendiente(s) de contabilizar`}
        </small>
      </Link>

      <Link to="/catalogs/suppliers" className="stat-card">
        <div className="stat-card-top">
          <span className="stat-label">Proveedores</span>
          <span className="stat-icon"><Truck size={17}/></span>
        </div>
        <strong>{stats?.suppliers ?? '—'}</strong>
        <small>Suplidores registrados en catálogo</small>
      </Link>

      <Link to="/catalogs/articles" className="stat-card">
        <div className="stat-card-top">
          <span className="stat-label">Artículos e inventario</span>
          <span className="stat-icon"><Boxes size={17}/></span>
        </div>
        <strong>{stats?.articles ?? '—'}</strong>
        <small>{stats?.departments ?? '—'} departamentos solicitantes</small>
      </Link>
    </div>

    <div className="dashboard-split">
      <section className="panel">
        <div className="panel-title">
          <div>
            <h2>{actionableOrders.length > 0 ? 'Cola de trabajo pendiente' : 'Órdenes de compra recientes'}</h2>
            <p>
              {actionableOrders.length > 0
                ? 'Órdenes que esperan aprobación, recepción física en almacén o envío contable'
                : 'Últimos documentos procesados en el ciclo de compras'}
            </p>
          </div>
          <Link to="/orders" className="button secondary sm">
            Ver todas <ArrowRight size={14}/>
          </Link>
        </div>

        {queueToDisplay.length > 0 ? (
          <div className="table-scroll">
            <table>
              <thead>
                <tr>
                  <th>Folio</th>
                  <th>Proveedor / Área</th>
                  <th>Estado</th>
                  <th className="align-right">Monto</th>
                  <th className="align-right">Siguiente paso</th>
                </tr>
              </thead>
              <tbody>
                {queueToDisplay.map(o => (
                  <tr key={o.id}>
                    <td>
                      <Link to={'/orders/' + o.id} className="order-link">{o.number}</Link>
                      <small className="subcell">{o.orderDate} · {o.lines.length} renglón(es)</small>
                    </td>
                    <td>
                      <strong>{o.supplier}</strong>
                      <small className="subcell">{o.department} · {o.employee}</small>
                    </td>
                    <td><span className={statusPillClass(o.status)}>{o.status}</span></td>
                    <td className="align-right"><strong>{moneyRD(o.total)}</strong></td>
                    <td className="align-right">
                      <Link to={'/orders/' + o.id} className="button secondary sm">
                        {nextStepLabel(o.status)} <ArrowRight size={13}/>
                      </Link>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        ) : (
          <div className="empty">
            <ClipboardList size={28}/>
            <p>Aún no hay órdenes activas en cola.</p>
            {canPurchase && (
              <Link to="/orders/new" className="button sm">
                <Plus size={14}/> Emitir orden de compra
              </Link>
            )}
          </div>
        )}
      </section>

      <section className="panel">
        <div className="panel-title">
          <div>
            <h2>Módulos y maestros</h2>
            <p>Acceso directo a consultas y catálogos</p>
          </div>
        </div>
        <div className="directory-list">
          <Link to="/orders" className="directory-item">
            <div className="directory-item-left">
              <span className="stat-icon accent"><ClipboardList size={16}/></span>
              <div>
                <strong>Órdenes de compra</strong>
                <span>Bandeja operativa, recepción y asientos</span>
              </div>
            </div>
            <ArrowRight size={15} className="muted"/>
          </Link>
          {canAccount && (
            <Link to="/accounting" className="directory-item">
              <div className="directory-item-left">
                <span className="stat-icon"><Link2 size={16}/></span>
                <div>
                  <strong>Integración Contable WS</strong>
                  <span>Lotes enviados, catálogo remoto y verificación</span>
                </div>
              </div>
              <ArrowRight size={15} className="muted"/>
            </Link>
          )}
          <Link to="/reports" className="directory-item">
            <div className="directory-item-left">
              <span className="stat-icon"><Search size={16}/></span>
              <div>
                <strong>Consulta por criterios</strong>
                <span>Reporte por fechas, departamento y proveedor</span>
              </div>
            </div>
            <ArrowRight size={15} className="muted"/>
          </Link>
          {canPurchase && <>
            <Link to="/catalogs/departments" className="directory-item">
              <div className="directory-item-left">
                <span className="stat-icon"><Building2 size={16}/></span>
                <div>
                  <strong>Departamentos ({stats?.departments ?? '—'})</strong>
                  <span>Unidades organizativas solicitantes</span>
                </div>
              </div>
              <ArrowRight size={15} className="muted"/>
            </Link>
            <Link to="/catalogs/articles" className="directory-item">
              <div className="directory-item-left">
                <span className="stat-icon"><Boxes size={16}/></span>
                <div>
                  <strong>Artículos ({stats?.articles ?? '—'})</strong>
                  <span>Existencias, marcas y tipos de inventario</span>
                </div>
              </div>
              <ArrowRight size={15} className="muted"/>
            </Link>
            <Link to="/catalogs/suppliers" className="directory-item">
              <div className="directory-item-left">
                <span className="stat-icon"><Truck size={16}/></span>
                <div>
                  <strong>Proveedores ({stats?.suppliers ?? '—'})</strong>
                  <span>Directorio comercial con RNC / Cédula</span>
                </div>
              </div>
              <ArrowRight size={15} className="muted"/>
            </Link>
          </>}
        </div>
      </section>
    </div>
  </>;
}
