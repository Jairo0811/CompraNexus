export const ORDER_STATUSES = ['Borrador', 'Aprobada', 'Recibida', 'Contabilizada', 'Anulada'] as const;

/** Espejo de OrderRules.cs: estados seleccionables al crear (current = null) o editar un borrador. */
export function allowedStatuses(current: string | null): string[] {
  if (current === null) return ['Borrador', 'Aprobada'];
  if (current === 'Borrador') return ['Borrador', 'Aprobada', 'Anulada'];
  return [];
}

export const isEditable = (status: string) => status === 'Borrador';
export const canApprove = (status: string) => status === 'Borrador';
export const canReceive = (status: string) => status === 'Aprobada';
export const canAccount = (status: string) => status === 'Recibida';
export const canCancel = (status: string) => status === 'Borrador' || status === 'Aprobada';

export function statusPillClass(status: string): string {
  switch (status) {
    case 'Contabilizada':
    case 'Enviado':
    case 'Activo':
      return 'pill ok';
    case 'Recibida':
      return 'pill received';
    case 'Aprobada':
      return 'pill info';
    case 'Borrador':
      return 'pill draft';
    case 'Pendiente':
    case 'Enviando':
    case 'PorVerificar':
      return 'pill warn';
    case 'Anulada':
    case 'Error':
    case 'Rechazado':
    case 'Inactivo':
      return 'pill off';
    default:
      return 'pill';
  }
}
