export type Status = 'Activo' | 'Inactivo';
export type CatalogRecord = Record<string, string | number> & { id: number; status: Status };

export interface Lookup {
  id: number;
  name?: string;
  description?: string;
  brand?: string;
  taxId?: string;
  commercialName?: string;
  unitMeasureId?: number;
  departmentId?: number;
  inventoryTypeId?: number;
  debitAccountId?: number;
  debitAccountLabel?: string;
  stock?: number;
  status?: string;
}

export interface OrderLine {
  id?: number;
  articleId: number;
  article?: string;
  unitMeasureId?: number;
  unitMeasure?: string;
  inventoryTypeId?: number;
  inventoryTypeName?: string;
  currentArticleStock?: number;
  quantity: number;
  unitCost: number;
}

export interface Order {
  id: number;
  number: string;
  orderDate: string;
  status: string;
  departmentId: number;
  department: string;
  employeeId: number;
  employee: string;
  supplierId: number;
  supplier: string;
  total: number;
  createdAtUtc: string;
  approvedAtUtc: string | null;
  receivedAtUtc: string | null;
  accountedAtUtc: string | null;
  cancelledAtUtc: string | null;
  accountingStatus: string | null;
  externalEntryNumber: number | null;
  lines: OrderLine[];
}

export interface OrderInput {
  number: string;
  orderDate: string;
  status: string;
  departmentId: number;
  employeeId: number;
  supplierId: number;
  lines: { articleId: number; quantity: number; unitCost: number }[];
}

export interface StockAdjustmentItem {
  articleId: number;
  articleDescription: string;
  previousStock: number;
  quantityReceived: number;
  newStock: number;
}

export interface ReceiveOrderResult {
  purchaseOrderId: number;
  number: string;
  status: string;
  receivedAtUtc: string;
  stockAdjustments: StockAdjustmentItem[];
}

export interface AccountingLine {
  id: number;
  journalId: string;
  inventoryTypeId: number;
  inventoryTypeName: string;
  accountId: number;
  accountLabel: string;
  movement: 'DB' | 'CR' | string;
  description: string;
  entryDate: string;
  amount: number;
  status: string;
  externalLineId: number | null;
  postBalance: number | null;
}

export interface AccountingBatch {
  id: number;
  batchGuid: string;
  purchaseOrderId: number;
  purchaseOrderNumber: string;
  supplierName: string;
  auxiliarySystemId: number;
  description: string;
  entryDate: string;
  totalDebit: number;
  totalCredit: number;
  isBalanced: boolean;
  status: string;
  externalEntryNumber: number | null;
  httpStatusCode: number | null;
  requestPayloadJson: string | null;
  responsePayloadJson: string | null;
  errorMessage: string | null;
  attempts: number;
  createdAtUtc: string;
  lastAttemptAtUtc: string | null;
  sentAtUtc: string | null;
  lines: AccountingLine[];
}

export interface AccountingPreview {
  purchaseOrderId: number;
  purchaseOrderNumber: string;
  orderStatus: string;
  canSend: boolean;
  blockReason: string | null;
  configured: boolean;
  auxiliarySystemId: number;
  description: string;
  entryDate: string;
  totalDebit: number;
  totalCredit: number;
  isBalanced: boolean;
  payloadJson: string;
  lines: AccountingLine[];
  existingBatch: AccountingBatch | null;
  remotePostingEnabled: boolean;
}

export interface AccountingSendResult {
  batch: AccountingBatch;
  configured: boolean;
  alreadySent: boolean;
  message: string;
}

export interface AccountingConfigStatus {
  configured: boolean;
  baseUrl: string | null;
  hasApiKey: boolean;
  auxiliarySystemId: number;
  defaultDebitAccountId: number;
  accountsPayableAccountId: number;
  accountsPayableAccountLabel: string;
  timeoutSeconds: number;
  maxAttempts: number;
  remotePostingEnabled: boolean;
}

export interface SistemaPublico {
  id: number;
  nombre: string | null;
}

export interface CuentaPublica {
  id: number;
  descripcion: string | null;
  tipoCuenta: string | null;
  origen: string | null;
  balance: number;
}

export interface EntradaPublica {
  id: number;
  numeroAsiento: number;
  descripcion: string | null;
  sistemaAuxiliarId: number;
  sistemaAuxiliarNombre: string | null;
  cuentaContableId: number;
  cuentaContableDescripcion: string | null;
  tipoMovimiento: string | null;
  fechaAsiento: string;
  monto: number;
  estado: boolean;
  balanceCuenta: number | null;
}

export interface AccountingPreflightAccount {
  accountId: number;
  movement: string;
  localLabel: string;
  remoteDescription: string | null;
  found: boolean;
}

export interface AccountingPreflight {
  purchaseOrderId: number;
  configured: boolean;
  remotePostingEnabled: boolean;
  catalogReachable: boolean;
  canSubmitToWs: boolean;
  auxiliarySystemId: number;
  auxiliarySystemName: string | null;
  accounts: AccountingPreflightAccount[];
  issues: string[];
  warnings: string[];
}

export interface RemoteCatalog {
  connected: boolean;
  httpStatusCode: number | null;
  errorMessage: string | null;
  auxiliarySystems: SistemaPublico[];
  accounts: CuentaPublica[];
}

export interface RemoteVerification {
  connected: boolean;
  numeroAsiento: number;
  httpStatusCode: number | null;
  errorMessage: string | null;
  entries: EntradaPublica[];
}
