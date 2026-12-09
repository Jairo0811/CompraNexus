import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { Building2, Boxes, Truck, ClipboardList, ArrowRight, Plus, Network, Link2 } from 'lucide-react';
import { api, errorMessage } from '../api';

type Counts = {
  departments: number;
  articles: number;
  suppliers: number;
  orders: number;
  receivedOrders?: number;
  accountedOrders?: number;
  pendingAccountingBatches?: number;
};

export function Dashboard() {
  const [stats, setStats] = useState<Counts | null>(null);
  const [error, setError] = useState('');

  useEffect(() => {
    api<Counts>('/dashboard').then(setStats).catch(e => setError(errorMessage(e)));
  }, []);

  const items = [
    { label: 'Departamentos', value: stats?.departments, Icon: Building2, path: '/catalogs/departments', help: 'Áreas registradas' },
    { label: 'Artículos', value: stats?.articles, Icon: Boxes, path: '/catalogs/articles', help: 'Catálogo e inventario' },
    { label: 'Proveedores', value: stats?.suppliers, Icon: Truck, path: '/catalogs/suppliers', help: 'Empresas proveedoras' },
    {
      label: 'Órdenes de compra',
      value: stats?.orders,
      Icon: ClipboardList,
      path: '/orders',
      help: stats?.accountedOrders !== undefined
        ? `${stats.accountedOrders} contabilizada(s) · ${stats.receivedOrders ?? 0} por contabilizar`
        : 'Documentos registrados',
    },
  ];

  return <>
    <section className="hero">
      <div>
        <span className="hero-eyebrow">CENTRO DE OPERACIONES</span>
        <h2>Compras conectadas.<br/>Procesos inteligentes.</h2>
        <p>Gestiona proveedores, artículos, recepción de inventario e integración contable auditable con WS Contabilidad.</p>
        <div className="hero-actions">
          <Link className="button white" to="/orders"><Plus size={16}/> Gestionar compras</Link>
          <Link className="button ghost-white" to="/accounting"><Link2 size={16}/> Panel contable WS</Link>
        </div>
      </div>
      <div className="hero-shape"><Network size={110} strokeWidth={1.2}/></div>
    </section>
    {error && <div className="alert error" role="alert">{error}</div>}
    <div className="stat-grid">
      {items.map(({ label, value, Icon, path, help }) => (
        <Link to={path} key={label} className="stat-card">
          <div className="stat-icon"><Icon size={21}/></div>
          <div className="stat-label">{label}</div>
          <strong>{value ?? '—'}</strong>
          <small>{help}</small>
        </Link>
      ))}
    </div>
    <section className="panel">
      <div className="panel-title"><div><h2>Accesos rápidos</h2><p>Los módulos principales del flujo operativo</p></div></div>
      <div className="shortcut-grid">
        <Link to="/orders"><ClipboardList/><strong>Órdenes de compra</strong><span>Aprobar, recibir stock y contabilizar</span><ArrowRight size={16}/></Link>
        <Link to="/accounting"><Link2/><strong>Integración Contable</strong><span>Auditoría JSON, catálogo y verificación WS</span><ArrowRight size={16}/></Link>
        <Link to="/reports"><Boxes/><strong>Consulta por criterios</strong><span>Filtros por departamento, proveedor y fechas</span><ArrowRight size={16}/></Link>
      </div>
    </section>
  </>;
}
