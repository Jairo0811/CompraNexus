import { describe, expect, it } from 'vitest';
import { allowedStatuses, canAccount, canApprove, canCancel, canReceive, isEditable } from './orderRules';

describe('order status rules (mirror of OrderRules.cs)', () => {
  it('new orders can only start as Borrador or Aprobada', () => {
    expect(allowedStatuses(null)).toEqual(['Borrador', 'Aprobada']);
  });
  it('only Borrador orders are directly editable', () => {
    expect(isEditable('Borrador')).toBe(true);
    expect(isEditable('Aprobada')).toBe(false);
    expect(isEditable('Recibida')).toBe(false);
    expect(isEditable('Contabilizada')).toBe(false);
    expect(isEditable('Anulada')).toBe(false);
  });
  it('enforces the sequential workflow Borrador -> Aprobada -> Recibida -> Contabilizada', () => {
    expect(canApprove('Borrador')).toBe(true);
    expect(canApprove('Aprobada')).toBe(false);
    expect(canReceive('Aprobada')).toBe(true);
    expect(canReceive('Borrador')).toBe(false);
    expect(canAccount('Recibida')).toBe(true);
    expect(canAccount('Aprobada')).toBe(false);
    expect(canCancel('Borrador')).toBe(true);
    expect(canCancel('Aprobada')).toBe(true);
    expect(canCancel('Recibida')).toBe(false);
    expect(canCancel('Contabilizada')).toBe(false);
  });
});
