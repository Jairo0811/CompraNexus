import { useEffect, useMemo, useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import {
  ArrowLeft, Plus, Trash2, Search, CheckCircle2, Save, Scale, Building2, AlertTriangle, Package,
} from 'lucide-react';
import { api, errorMessage, isoDate, moneyRD } from '../api';
import { isEditable } from '../orderRules';
import type { Lookup, Order, OrderInput } from '../types';

type CatalogLists = {
  departments: Lookup[];
  employees: Lookup[];
  suppliers: Lookup[];
  articles: Lookup[];
  units: Lookup[];
  inventoryTypes: Lookup[];
};

const EMPTY_LISTS: CatalogLists = {
  departments: [],
  employees: [],
  suppliers: [],
  articles: [],
  units: [],
  inventoryTypes: [],
};

function nextConsecutiveNumber(existing: Order[]): string {
  const year = new Date().getFullYear();
  const prefix = `OC-${year}-`;
  let maxSeq = 0;
  for (const o of existing) {
    if (o.number.startsWith(prefix)) {
      const tail = Number.parseInt(o.number.slice(prefix.length), 10);
      if (!Number.isNaN(tail) && tail > maxSeq) maxSeq = tail;
    }
  }
  return `${prefix}${String(maxSeq + 1).padStart(4, '0')}`;
}

export function OrderComposer() {
  const { id } = useParams();
  const editingId = id ? Number(id) : null;
  const navigate = useNavigate();

  const [lists, setLists] = useState<CatalogLists>(EMPTY_LISTS);
  const [lastCosts, setLastCosts] = useState<Record<number, number>>({});
  const [supplierFilter, setSupplierFilter] = useState('');
  const [quickArticleQuery, setQuickArticleQuery] = useState('');
  const [quickOpen, setQuickOpen] = useState(false);

  const [form, setForm] = useState<OrderInput>({
    number: `OC-${new Date().getFullYear()}-0001`,
    orderDate: isoDate(),
    status: 'Borrador',
    departmentId: 0,
    employeeId: 0,
    supplierId: 0,
    lines: [{ articleId: 0, quantity: 1, unitCost: 0 }],
  });

  const [lockedStatus, setLockedStatus] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);
  const [busyIntent, setBusyIntent] = useState<'Borrador' | 'Aprobada' | null>(null);
  const [error, setError] = useState('');

  useEffect(() => {
    let active = true;
    async function init() {
      try {
        const [departments, employees, suppliers, articles, units, inventoryTypes, existingOrders] = await Promise.all([
          api<Lookup[]>('/departments'),
          api<Lookup[]>('/employees'),
          api<Lookup[]>('/suppliers'),
          api<Lookup[]>('/articles'),
          api<Lookup[]>('/units').catch(() => [] as Lookup[]),
          api<Lookup[]>('/inventory-types').catch(() => [] as Lookup[]),
          api<Order[]>('/purchase-orders').catch(() => [] as Order[]),
        ]);
        if (!active) return;

        setLists({ departments, employees, suppliers, articles, units, inventoryTypes });

        const costMap: Record<number, number> = {};
        for (const ord of existingOrders) {
          for (const line of ord.lines) {
            if (line.articleId && line.unitCost > 0 && !(line.articleId in costMap)) {
              costMap[line.articleId] = line.unitCost;
            }
          }
        }
        setLastCosts(costMap);

        if (editingId) {
          const order = await api<Order>('/purchase-orders/' + editingId);
          if (!active) return;
          if (!isEditable(order.status)) {
            setLockedStatus(order.status);
            return;
          }
          setForm({
            number: order.number,
            orderDate: order.orderDate,
            status: order.status,
            departmentId: order.departmentId,
            employeeId: order.employeeId,
            supplierId: order.supplierId,
            lines: order.lines.map(l => ({
              articleId: l.articleId,
              quantity: l.quantity,
              unitCost: l.unitCost,
            })),
          });
        } else {
          setForm(prev => ({
            ...prev,
            number: nextConsecutiveNumber(existingOrders),
          }));
        }
      } catch (e) {
        if (active) setError(errorMessage(e));
      } finally {
        if (active) setLoading(false);
      }
    }
    void init();
    return () => { active = false; };
  }, [editingId]);

  const activeOnly = (items: Lookup[], currentId = 0) =>
    items.filter(x => x.status !== 'Inactivo' || x.id === currentId);

  const unitById = useMemo(
    () => new Map(lists.units.map(u => [u.id, u.description ?? 'Unidad'])),
    [lists.units],
  );

  const invTypeById = useMemo(
    () => new Map(lists.inventoryTypes.map(t => [t.id, t])),
    [lists.inventoryTypes],
  );

  const articleById = useMemo(
    () => new Map(lists.articles.map(a => [a.id, a])),
    [lists.articles],
  );

  const selectedSupplier = useMemo(
    () => lists.suppliers.find(s => s.id === form.supplierId) ?? null,
    [lists.suppliers, form.supplierId],
  );

  const selectedDepartment = useMemo(
    () => lists.departments.find(d => d.id === form.departmentId) ?? null,
    [lists.departments, form.departmentId],
  );

  const selectedEmployee = useMemo(
    () => lists.employees.find(e => e.id === form.employeeId) ?? null,
    [lists.employees, form.employeeId],
  );

  const availableSuppliers = useMemo(() => {
    const base = activeOnly(lists.suppliers, form.supplierId);
    const term = supplierFilter.trim().toLowerCase();
    if (!term) return base;
    return base.filter(s =>
      (s.commercialName ?? '').toLowerCase().includes(term)
      || (s.taxId ?? '').toLowerCase().includes(term)
      || s.id === form.supplierId);
  }, [lists.suppliers, form.supplierId, supplierFilter]);

  const departmentEmployees = useMemo(
    () => activeOnly(lists.employees.filter(e => e.departmentId === form.departmentId), form.employeeId),
    [lists.employees, form.departmentId, form.employeeId],
  );

  const quickArticles = useMemo(() => {
    const term = quickArticleQuery.trim().toLowerCase();
    const activeArticles = lists.articles.filter(a => a.status !== 'Inactivo');
    if (!term) return activeArticles.slice(0, 8);
    return activeArticles.filter(a =>
      (a.description ?? '').toLowerCase().includes(term)
      || (a.brand ?? '').toLowerCase().includes(term)).slice(0, 10);
  }, [lists.articles, quickArticleQuery]);

  function handleDepartmentChange(depId: number) {
    const matchingEmployees = lists.employees.filter(
      e => e.departmentId === depId && e.status !== 'Inactivo',
    );
    setForm(f => ({
      ...f,
      departmentId: depId,
      employeeId: matchingEmployees.length === 1 ? matchingEmployees[0].id : 0,
    }));
  }

  function handleArticleSelect(index: number, articleId: number) {
    const suggestedCost = lastCosts[articleId] ?? 0;
    setForm(f => ({
      ...f,
      lines: f.lines.map((line, i) => {
        if (i !== index) return line;
        return {
          ...line,
          articleId,
          unitCost: line.unitCost > 0 ? line.unitCost : suggestedCost,
        };
      }),
    }));
  }

  function addArticleFromPicker(article: Lookup) {
    const suggestedCost = lastCosts[article.id] ?? 0;
    setForm(f => {
      const existingIdx = f.lines.findIndex(l => l.articleId === article.id);
      if (existingIdx >= 0) {
        return {
          ...f,
          lines: f.lines.map((l, i) => (i === existingIdx ? { ...l, quantity: l.quantity + 1 } : l)),
        };
      }
      const emptyIdx = f.lines.findIndex(l => l.articleId === 0);
      if (emptyIdx >= 0) {
        return {
          ...f,
          lines: f.lines.map((l, i) => (
            i === emptyIdx ? { articleId: article.id, quantity: 1, unitCost: suggestedCost } : l
          )),
        };
      }
      return {
        ...f,
        lines: [...f.lines, { articleId: article.id, quantity: 1, unitCost: suggestedCost }],
      };
    });
    setQuickArticleQuery('');
    setQuickOpen(false);
  }

  function updateLine(index: number, patch: Partial<OrderInput['lines'][number]>) {
    setForm(f => ({
      ...f,
      lines: f.lines.map((l, i) => (i === index ? { ...l, ...patch } : l)),
    }));
  }

  function removeLine(index: number) {
    setForm(f => ({
      ...f,
      lines: f.lines.length === 1
        ? [{ articleId: 0, quantity: 1, unitCost: 0 }]
        : f.lines.filter((_, i) => i !== index),
    }));
  }

  const grandTotal = useMemo(
    () => form.lines.reduce((sum, l) => sum + (Number(l.quantity) || 0) * (Number(l.unitCost) || 0), 0),
    [form.lines],
  );

  const totalUnits = useMemo(
    () => form.lines.reduce((sum, l) => sum + (l.articleId > 0 ? (Number(l.quantity) || 0) : 0), 0),
    [form.lines],
  );

  const debitPreview = useMemo(() => {
    const groups = new Map<string, { accountLabel: string; invName: string; amount: number }>();
    for (const line of form.lines) {
      if (!line.articleId || line.quantity <= 0 || line.unitCost <= 0) continue;
      const art = articleById.get(line.articleId);
      const inv = art?.inventoryTypeId ? invTypeById.get(art.inventoryTypeId) : undefined;
      const label = inv?.debitAccountLabel ?? '80 - Compra de Mercancias';
      const invName = inv?.name ?? 'Mercancías';
      const prev = groups.get(label);
      const subtotal = line.quantity * line.unitCost;
      if (prev) prev.amount += subtotal;
      else groups.set(label, { accountLabel: label, invName, amount: subtotal });
    }
    return Array.from(groups.values());
  }, [form.lines, articleById, invTypeById]);

  const missingRequirements = useMemo(() => {
    const issues: string[] = [];
    if (!form.number.trim()) issues.push('Indica el número de folio de la orden.');
    if (!form.supplierId) issues.push('Selecciona el proveedor comercial.');
    if (!form.departmentId) issues.push('Selecciona el departamento solicitante.');
    if (form.departmentId && !form.employeeId) issues.push('Selecciona el empleado solicitante.');
    if (form.lines.some(l => !l.articleId)) issues.push('Completa o elimina los renglones sin artículo.');
    if (form.lines.some(l => l.articleId > 0 && (l.quantity <= 0 || !Number.isInteger(l.quantity)))) {
      issues.push('La cantidad por renglón debe ser un entero mayor a 0.');
    }
    if (form.lines.some(l => l.articleId > 0 && l.unitCost <= 0)) {
      issues.push('Ingresa un costo unitario mayor a RD$ 0.00 en cada artículo.');
    }
    return issues;
  }, [form]);

  async function saveWithIntent(targetStatus: 'Borrador' | 'Aprobada') {
    if (busyIntent) return;
    if (missingRequirements.length > 0) {
      setError(missingRequirements[0]);
      return;
    }
    setBusyIntent(targetStatus);
    setError('');
    const payload: OrderInput = {
      ...form,
      number: form.number.trim(),
      status: targetStatus,
      lines: form.lines.map(l => ({
        articleId: l.articleId,
        quantity: Math.trunc(l.quantity),
        unitCost: Math.round(l.unitCost * 100) / 100,
      })),
    };
    try {
      if (editingId) {
        await api('/purchase-orders/' + editingId, { method: 'PUT', body: JSON.stringify(payload) });
        navigate('/orders/' + editingId);
      } else {
        const created = await api<{ id: number }>('/purchase-orders', {
          method: 'POST',
          body: JSON.stringify(payload),
        });
        navigate('/orders/' + created.id);
      }
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusyIntent(null);
    }
  }

  if (loading) {
    return <div className="panel loading">Preparando compositor de orden de compra...</div>;
  }

  if (lockedStatus && editingId) {
    return (
      <div className="panel" style={{ padding: 24 }}>
        <div className="alert error" role="alert">
          Esta orden se encuentra en estado <strong>{lockedStatus}</strong> y ya no admite edición de líneas.
        </div>
        <Link to={'/orders/' + editingId} className="button secondary">
          <ArrowLeft size={15}/> Ir al documento de la orden
        </Link>
      </div>
    );
  }

  return <>
    <div className="detail-nav">
      <Link to={editingId ? `/orders/${editingId}` : '/orders'} className="button secondary">
        <ArrowLeft size={15}/> {editingId ? 'Volver al documento' : 'Volver a órdenes'}
      </Link>
      <span className="muted" style={{ fontSize: 12.5 }}>
        {editingId ? `Editando borrador #${editingId}` : 'Emisión de orden interna de compra'}
      </span>
    </div>

    {error && <div className="alert error" role="alert">{error}</div>}

    <div className="composer-layout">
      {/* Columna izquierda: Documento Comercial */}
      <div className="doc-sheet">
        <div className="doc-header">
          <div>
            <span className="doc-kicker">Documento de Compra</span>
            <h2>{editingId ? `Editar ${form.number}` : 'Nueva orden de compra'}</h2>
            <p>Define el suplidor, el área solicitante y los artículos requeridos con su costo pactado.</p>
          </div>
          <div className="doc-folio-fields">
            <label className="field">
              <span>Folio OC *</span>
              <input
                required
                maxLength={40}
                className="mono"
                value={form.number}
                onChange={e => setForm(f => ({ ...f, number: e.target.value }))}
              />
            </label>
            <label className="field">
              <span>Fecha emisión *</span>
              <input
                required
                type="date"
                value={form.orderDate}
                onChange={e => setForm(f => ({ ...f, orderDate: e.target.value }))}
              />
            </label>
          </div>
        </div>

        {/* Sección 1: Proveedor y Área Solicitante */}
        <div className="doc-section">
          <div className="doc-section-head">
            <h3 className="doc-section-title">1. Proveedor y origen de la solicitud</h3>
            <Link to="/catalogs/suppliers" className="order-link" style={{ fontSize: 12 }}>
              Gestionar proveedores
            </Link>
          </div>

          <div className="doc-parties-grid">
            <label className="field">
              <span>Proveedor comercial *</span>
              <select
                required
                value={form.supplierId || ''}
                onChange={e => setForm(f => ({ ...f, supplierId: Number(e.target.value) }))}
              >
                <option value="">Seleccionar proveedor...</option>
                {availableSuppliers.map(s => (
                  <option key={s.id} value={s.id}>
                    {s.commercialName}{s.taxId ? ` (${s.taxId})` : ''}
                  </option>
                ))}
              </select>
              {lists.suppliers.length > 5 && (
                <input
                  placeholder="Filtrar proveedor por nombre o RNC..."
                  value={supplierFilter}
                  onChange={e => setSupplierFilter(e.target.value)}
                  style={{ height: 30, fontSize: 12, marginTop: 4 }}
                />
              )}
            </label>

            <label className="field">
              <span>Departamento solicitante *</span>
              <select
                required
                value={form.departmentId || ''}
                onChange={e => handleDepartmentChange(Number(e.target.value))}
              >
                <option value="">Seleccionar departamento...</option>
                {activeOnly(lists.departments, form.departmentId).map(d => (
                  <option key={d.id} value={d.id}>{d.name}</option>
                ))}
              </select>
            </label>

            <label className="field">
              <span>Empleado solicitante *</span>
              <select
                required
                disabled={!form.departmentId}
                value={form.employeeId || ''}
                onChange={e => setForm(f => ({ ...f, employeeId: Number(e.target.value) }))}
              >
                <option value="">
                  {form.departmentId ? 'Seleccionar empleado...' : 'Elige primero departamento'}
                </option>
                {departmentEmployees.map(emp => (
                  <option key={emp.id} value={emp.id}>{emp.name}</option>
                ))}
              </select>
            </label>
          </div>

          {selectedSupplier && (
            <div className="supplier-card">
              <div>
                <strong>{selectedSupplier.commercialName}</strong>
                <span className="muted"> · RNC / Cédula: </span>
                <span className="mono">{selectedSupplier.taxId || 'Registrado'}</span>
              </div>
              <span className="pill ok">Proveedor habilitado</span>
            </div>
          )}
        </div>

        {/* Sección 2: Renglones de Artículos */}
        <div className="doc-section">
          <div className="doc-section-head">
            <h3 className="doc-section-title">2. Renglones de artículos y costos</h3>
            <span className="muted" style={{ fontSize: 12 }}>
              Al recibir la orden aprobada, las cantidades se sumarán al stock actual.
            </span>
          </div>

          {/* Buscador rápido para insertar artículos */}
          <div className="quick-picker">
            <label className="searchbox" style={{ maxWidth: '100%' }}>
              <Search size={16}/>
              <input
                aria-label="Buscador rápido de artículos"
                placeholder="Búsqueda rápida: escribe nombre o marca de un artículo para agregarlo a la orden..."
                value={quickArticleQuery}
                onFocus={() => setQuickOpen(true)}
                onBlur={() => setTimeout(() => setQuickOpen(false), 160)}
                onChange={e => { setQuickArticleQuery(e.target.value); setQuickOpen(true); }}
                onKeyDown={e => {
                  if (e.key === 'Enter' && quickArticles.length > 0 && quickArticleQuery.trim()) {
                    e.preventDefault();
                    addArticleFromPicker(quickArticles[0]);
                  }
                }}
              />
            </label>
            {quickOpen && quickArticleQuery.trim() !== '' && (
              <div className="quick-picker-results" role="listbox">
                {quickArticles.length > 0 ? quickArticles.map(art => {
                  const unitName = art.unitMeasureId ? unitById.get(art.unitMeasureId) : 'Unidad';
                  const inv = art.inventoryTypeId ? invTypeById.get(art.inventoryTypeId) : undefined;
                  return (
                    <button
                      key={art.id}
                      type="button"
                      className="quick-picker-option"
                      onMouseDown={e => { e.preventDefault(); addArticleFromPicker(art); }}
                    >
                      <div>
                        <strong>{art.description}</strong>
                        {art.brand && <span className="muted"> · {art.brand}</span>}
                        <small className="subcell">
                          {unitName} · {inv?.name ?? 'Inventario'} ({inv?.debitAccountLabel ?? 'Cta DB'})
                        </small>
                      </div>
                      <div className="align-right">
                        <span className={'pill ' + ((art.stock ?? 0) <= 3 ? 'warn' : 'draft')}>
                          Stock: {art.stock ?? 0}
                        </span>
                        {lastCosts[art.id] && (
                          <small className="subcell tabular">Ref: {moneyRD(lastCosts[art.id])}</small>
                        )}
                      </div>
                    </button>
                  );
                }) : (
                  <div style={{ padding: '12px 14px', fontSize: 12.5 }} className="muted">
                    No se encontraron artículos activos con «{quickArticleQuery}».
                  </div>
                )}
              </div>
            )}
          </div>

          <div className="table-scroll">
            <table className="composer-lines-table">
              <thead>
                <tr>
                  <th style={{ width: '44%' }}>Artículo / Clasificación</th>
                  <th className="align-right" style={{ width: '14%' }}>Cantidad</th>
                  <th className="align-right" style={{ width: '20%' }}>Costo unit. (RD$)</th>
                  <th className="align-right" style={{ width: '16%' }}>Subtotal</th>
                  <th className="align-right" style={{ width: '6%' }}></th>
                </tr>
              </thead>
              <tbody>
                {form.lines.map((line, index) => {
                  const art = articleById.get(line.articleId);
                  const unitName = art?.unitMeasureId ? unitById.get(art.unitMeasureId) : null;
                  const inv = art?.inventoryTypeId ? invTypeById.get(art.inventoryTypeId) : null;
                  const currentStock = art?.stock ?? 0;
                  const subtotal = (Number(line.quantity) || 0) * (Number(line.unitCost) || 0);

                  return (
                    <tr key={index}>
                      <td>
                        <select
                          aria-label={`Artículo línea ${index + 1}`}
                          required
                          value={line.articleId || ''}
                          onChange={e => handleArticleSelect(index, Number(e.target.value))}
                        >
                          <option value="">Seleccionar artículo...</option>
                          {activeOnly(lists.articles, line.articleId).map(x => (
                            <option key={x.id} value={x.id}>
                              {x.description}{x.brand ? ` — ${x.brand}` : ''} (Stock: {x.stock ?? 0})
                            </option>
                          ))}
                        </select>
                        {art && (
                          <div className="article-meta">
                            {unitName && <span className="meta-tag"><Package size={11}/> {unitName}</span>}
                            <span className={'meta-tag ' + (currentStock <= 3 ? 'low-stock' : '')}>
                              Stock: {currentStock} → {currentStock + (Number(line.quantity) || 0)}
                            </span>
                            {inv && <span className="meta-tag">{inv.debitAccountLabel}</span>}
                          </div>
                        )}
                      </td>
                      <td>
                        <input
                          aria-label={`Cantidad línea ${index + 1}`}
                          className="num-input"
                          type="number"
                          min={1}
                          step={1}
                          required
                          value={line.quantity || ''}
                          onChange={e => updateLine(index, { quantity: Number(e.target.value) })}
                        />
                      </td>
                      <td>
                        <input
                          aria-label={`Costo unitario línea ${index + 1}`}
                          className="num-input"
                          type="number"
                          min={0.01}
                          step="0.01"
                          placeholder="0.00"
                          required
                          value={line.unitCost || ''}
                          onChange={e => updateLine(index, { unitCost: Number(e.target.value) })}
                        />
                        {art && lastCosts[art.id] && line.unitCost !== lastCosts[art.id] && (
                          <button
                            type="button"
                            onClick={() => updateLine(index, { unitCost: lastCosts[art.id] })}
                            style={{
                              marginTop: 4, border: 0, background: 'transparent', padding: 0,
                              fontSize: 11, color: 'var(--brand)', textAlign: 'right', width: '100%',
                            }}
                          >
                            Usar ref. {moneyRD(lastCosts[art.id])}
                          </button>
                        )}
                      </td>
                      <td className="align-right tabular" style={{ paddingTop: 18 }}>
                        <strong>{moneyRD(subtotal)}</strong>
                      </td>
                      <td className="align-right" style={{ paddingTop: 13 }}>
                        <button
                          type="button"
                          className="icon-button red"
                          aria-label={`Quitar línea ${index + 1}`}
                          title="Quitar renglón"
                          onClick={() => removeLine(index)}
                        >
                          <Trash2 size={14}/>
                        </button>
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>

          <div className="composer-add-row">
            <button
              type="button"
              className="button secondary sm"
              onClick={() => setForm(f => ({
                ...f,
                lines: [...f.lines, { articleId: 0, quantity: 1, unitCost: 0 }],
              }))}
            >
              <Plus size={14}/> Añadir renglón vacío
            </button>
            <Link to="/catalogs/articles" className="order-link" style={{ fontSize: 12 }}>
              ¿Falta un artículo en el catálogo?
            </Link>
          </div>
        </div>
      </div>

      {/* Columna derecha: Resumen Financiero, Impacto Contable y Emisión */}
      <aside className="composer-aside">
        <div className="summary-card">
          <h3>Resumen del documento</h3>
          <dl className="summary-dl">
            <div>
              <dt>Folio</dt>
              <dd className="mono">{form.number || '—'}</dd>
            </div>
            <div>
              <dt>Proveedor</dt>
              <dd>{selectedSupplier?.commercialName ?? 'Sin seleccionar'}</dd>
            </div>
            <div>
              <dt>Área / Solicitante</dt>
              <dd>
                {selectedDepartment?.name ?? '—'}
                {selectedEmployee ? ` · ${selectedEmployee.name}` : ''}
              </dd>
            </div>
            <div>
              <dt>Renglones válidos</dt>
              <dd className="tabular">
                {form.lines.filter(l => l.articleId > 0).length} ({totalUnits} uds.)
              </dd>
            </div>
          </dl>

          <div className="composer-grand-total">
            <span>Total orden</span>
            <strong>{moneyRD(grandTotal)}</strong>
          </div>
        </div>

        <div className="summary-card">
          <h3><Scale size={14} style={{ verticalAlign: '-2px', marginRight: 6 }}/>Pre-chequeo contable</h3>
          {debitPreview.length > 0 ? (
            <div className="ledger-preview-list">
              {debitPreview.map(item => (
                <div key={item.accountLabel} className="ledger-preview-row">
                  <div>
                    <span className="pill info no-dot" style={{ marginRight: 6 }}>DB</span>
                    <strong>{item.accountLabel}</strong>
                    <small>{item.invName}</small>
                  </div>
                  <strong className="tabular">{moneyRD(item.amount)}</strong>
                </div>
              ))}
              <div className="ledger-preview-row">
                <div>
                  <span className="pill ok no-dot" style={{ marginRight: 6 }}>CR</span>
                  <strong>82 - Cuentas x Pagar</strong>
                  <small>Auxiliar #7 · Compras</small>
                </div>
                <strong className="tabular">{moneyRD(grandTotal)}</strong>
              </div>
            </div>
          ) : (
            <p className="muted" style={{ margin: 0, fontSize: 12 }}>
              Selecciona artículos y costos para previsualizar las cuentas de partida doble (DB = CR) que se generarán al recibir la orden.
            </p>
          )}
        </div>

        <div className="summary-card">
          {missingRequirements.length > 0 && (
            <ul className="composer-checklist" aria-label="Requisitos pendientes">
              {missingRequirements.map(msg => (
                <li key={msg}><AlertTriangle size={12} style={{ verticalAlign: '-1px', marginRight: 5 }}/>{msg}</li>
              ))}
            </ul>
          )}

          <div className="composer-actions-stack">
            <button
              type="button"
              className="button"
              disabled={!!busyIntent || missingRequirements.length > 0}
              onClick={() => void saveWithIntent('Aprobada')}
            >
              <CheckCircle2 size={16}/>
              {busyIntent === 'Aprobada'
                ? 'Procesando aprobación...'
                : editingId ? 'Guardar y aprobar orden' : 'Emitir y aprobar orden'}
            </button>

            <button
              type="button"
              className="button secondary"
              disabled={!!busyIntent || missingRequirements.length > 0}
              onClick={() => void saveWithIntent('Borrador')}
            >
              <Save size={15}/>
              {busyIntent === 'Borrador'
                ? 'Guardando borrador...'
                : editingId ? 'Guardar cambios en borrador' : 'Guardar como borrador'}
            </button>
          </div>

          <small className="field-hint" style={{ display: 'block', marginTop: 10, textAlign: 'center' }}>
            <Building2 size={12} style={{ verticalAlign: '-2px', marginRight: 4 }}/>
            Los borradores pueden editarse libremente antes de su aprobación.
          </small>
        </div>
      </aside>
    </div>
  </>;
}
