import { FormEvent, useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { Search, RotateCcw } from 'lucide-react';
import { api, errorMessage, moneyRD } from '../api';
import { ORDER_STATUSES, statusPillClass } from '../orderRules';
import type { Lookup, Order } from '../types';

export function Reports() {
  const [orders, setOrders] = useState<Order[]>([]);
  const [departments, setDepartments] = useState<Lookup[]>([]);
  const [employees, setEmployees] = useState<Lookup[]>([]);
  const [suppliers, setSuppliers] = useState<Lookup[]>([]);
  const [dep, setDep] = useState('');
  const [emp, setEmp] = useState('');
  const [sup, setSup] = useState('');
  const [status, setStatus] = useState('');
  const [dateFrom, setDateFrom] = useState('');
  const [dateTo, setDateTo] = useState('');
  const [term, setTerm] = useState('');
  const [error, setError] = useState('');
  const [loading, setLoading] = useState(true);

  useEffect(() => {
    Promise.all([api<Lookup[]>('/departments'), api<Lookup[]>('/employees'), api<Lookup[]>('/suppliers')])
      .then(([d, e, s]) => { setDepartments(d); setEmployees(e); setSuppliers(s); })
      .catch(e => setError(errorMessage(e)));
  }, []);

  const search = async (filters = { dep, emp, sup, status, dateFrom, dateTo, term }) => {
    const p = new URLSearchParams();
    if (filters.dep) p.set('departmentId', filters.dep);
    if (filters.emp) p.set('employeeId', filters.emp);
    if (filters.sup) p.set('supplierId', filters.sup);
    if (filters.status) p.set('status', filters.status);
    if (filters.dateFrom) p.set('dateFrom', filters.dateFrom);
    if (filters.dateTo) p.set('dateTo', filters.dateTo);
    if (filters.term.trim()) p.set('search', filters.term.trim());
    setLoading(true);
    try {
      setOrders(await api<Order[]>('/purchase-orders?' + p));
      setError('');
    } catch (e) { setError(errorMessage(e)); }
    finally { setLoading(false); }
  };

  useEffect(() => {
    void search({ dep: '', emp: '', sup: '', status: '', dateFrom: '', dateTo: '', term: '' });
  }, []);

  const clear = () => {
    setDep(''); setEmp(''); setSup(''); setStatus(''); setDateFrom(''); setDateTo(''); setTerm('');
    void search({ dep: '', emp: '', sup: '', status: '', dateFrom: '', dateTo: '', term: '' });
  };

  return <>
    {error && <div className="alert error" role="alert">{error}</div>}
    <section className="panel">
      <div className="panel-title">
        <div>
          <h2>Consulta por criterios</h2>
          <p>Filtros combinados por departamento, empleado, proveedor, estado y rango de fechas</p>
        </div>
      </div>
      <form className="filters" onSubmit={(e: FormEvent) => { e.preventDefault(); void search(); }}>
        <label className="field"><span>Departamento</span>
          <select value={dep} onChange={e => { setDep(e.target.value); setEmp(''); }}>
            <option value="">Todos</option>
            {departments.map(d => <option key={d.id} value={d.id}>{d.name}</option>)}
          </select>
        </label>
        <label className="field"><span>Empleado</span>
          <select value={emp} onChange={e => setEmp(e.target.value)}>
            <option value="">Todos</option>
            {employees.filter(e => !dep || e.departmentId === Number(dep)).map(e => <option key={e.id} value={e.id}>{e.name}</option>)}
          </select>
        </label>
        <label className="field"><span>Proveedor</span>
          <select value={sup} onChange={e => setSup(e.target.value)}>
            <option value="">Todos</option>
            {suppliers.map(s => <option key={s.id} value={s.id}>{s.commercialName}</option>)}
          </select>
        </label>
        <label className="field"><span>Estado</span>
          <select value={status} onChange={e => setStatus(e.target.value)}>
            <option value="">Todos</option>
            {ORDER_STATUSES.map(st => <option key={st} value={st}>{st}</option>)}
          </select>
        </label>
        <label className="field"><span>Desde</span>
          <input type="date" value={dateFrom} onChange={e => setDateFrom(e.target.value)}/>
        </label>
        <label className="field"><span>Hasta</span>
          <input type="date" value={dateTo} onChange={e => setDateTo(e.target.value)}/>
        </label>
        <label className="field"><span>Número / Proveedor</span>
          <input placeholder="Ej. OC-2026..." value={term} onChange={e => setTerm(e.target.value)}/>
        </label>
        <button className="button" type="submit"><Search size={16}/> Consultar</button>
        <button className="button secondary" type="button" onClick={clear}><RotateCcw size={16}/> Limpiar</button>
      </form>
      <div className="table-scroll">
        <table>
          <thead>
            <tr>
              <th>Número</th>
              <th>Fecha</th>
              <th>Departamento</th>
              <th>Empleado</th>
              <th>Proveedor</th>
              <th>Estado</th>
              <th>Asiento WS</th>
              <th className="align-right">Total</th>
            </tr>
          </thead>
          <tbody>
            {orders.map(o => (
              <tr key={o.id}>
                <td><Link to={'/orders/' + o.id} className="order-link"><strong>{o.number}</strong></Link></td>
                <td>{o.orderDate}</td>
                <td>{o.department}</td>
                <td>{o.employee}</td>
                <td>{o.supplier}</td>
                <td><span className={statusPillClass(o.status)}>{o.status}</span></td>
                <td>{o.externalEntryNumber ? <span className="pill ok">#{o.externalEntryNumber}</span> : <span className="muted">—</span>}</td>
                <td className="align-right"><strong>{moneyRD(o.total)}</strong></td>
              </tr>
            ))}
            {loading && <tr><td colSpan={8} className="loading">Consultando órdenes...</td></tr>}
            {!loading && orders.length === 0 && (
              <tr><td colSpan={8} className="empty">No se encontraron órdenes para los criterios seleccionados.</td></tr>
            )}
          </tbody>
        </table>
      </div>
      <div className="panel-bottom">
        {orders.length} resultado(s) · Total: <strong>{moneyRD(orders.reduce((sum, o) => sum + o.total, 0))}</strong>
      </div>
    </section>
  </>;
}
