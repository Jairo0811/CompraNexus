using Microsoft.EntityFrameworkCore;

namespace CompraNexus.Api.Data;

/// <summary>
/// Ajustes aditivos e idempotentes para bases creadas con EnsureCreated (sin historial de migraciones).
/// Permite actualizar volúmenes Docker existentes de CompraNexus al modelo de integración contable real sin borrar datos.
/// </summary>
public static class SchemaPatches
{
    public const string AppUsersSql = """
        IF OBJECT_ID(N'dbo.AppUsers', N'U') IS NULL
        BEGIN
            CREATE TABLE dbo.AppUsers (
                Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_AppUsers PRIMARY KEY,
                Email nvarchar(180) NOT NULL,
                NormalizedEmail nvarchar(180) NOT NULL,
                PasswordHash nvarchar(512) NOT NULL,
                Role nvarchar(40) NOT NULL,
                IsActive bit NOT NULL CONSTRAINT DF_AppUsers_IsActive DEFAULT (1),
                FailedAttempts int NOT NULL CONSTRAINT DF_AppUsers_FailedAttempts DEFAULT (0),
                LockoutEndUtc datetimeoffset(7) NULL,
                SecurityStamp nvarchar(64) NOT NULL
            );
        END;
        IF OBJECT_ID(N'dbo.AppUsers', N'U') IS NOT NULL
           AND NOT EXISTS (SELECT 1 FROM sys.indexes
                           WHERE name = N'IX_AppUsers_NormalizedEmail'
                             AND object_id = OBJECT_ID(N'dbo.AppUsers'))
            CREATE UNIQUE INDEX IX_AppUsers_NormalizedEmail ON dbo.AppUsers(NormalizedEmail);
        """;

    public const string InventoryTypesAndArticlesSql = """
        IF OBJECT_ID(N'dbo.InventoryTypes', N'U') IS NULL
        BEGIN
            CREATE TABLE dbo.InventoryTypes (
                Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_InventoryTypes PRIMARY KEY,
                Name nvarchar(120) NOT NULL,
                DebitAccountId int NOT NULL,
                DebitAccountLabel nvarchar(160) NOT NULL,
                Status nvarchar(20) NOT NULL CONSTRAINT DF_InventoryTypes_Status DEFAULT (N'Activo')
            );
            CREATE UNIQUE INDEX IX_InventoryTypes_Name ON dbo.InventoryTypes(Name);
        END;

        IF NOT EXISTS (SELECT 1 FROM dbo.InventoryTypes)
        BEGIN
            INSERT INTO dbo.InventoryTypes (Name, DebitAccountId, DebitAccountLabel, Status)
            VALUES
                (N'Mercancías Comerciales', 80, N'80 - Compra de Mercancias', N'Activo'),
                (N'Inventario Operativo y Equipos', 6, N'6 - Inventario', N'Activo'),
                (N'Suministros y Gastos de Oficina', 50, N'50 - Gastos Generales', N'Activo');
        END;

        IF OBJECT_ID(N'dbo.Articles', N'U') IS NOT NULL
           AND COL_LENGTH(N'dbo.Articles', N'InventoryTypeId') IS NULL
        BEGIN
            ALTER TABLE dbo.Articles ADD InventoryTypeId int NOT NULL CONSTRAINT DF_Articles_InventoryTypeId DEFAULT (1);
            ALTER TABLE dbo.Articles WITH CHECK ADD CONSTRAINT FK_Articles_InventoryTypes_InventoryTypeId
                FOREIGN KEY (InventoryTypeId) REFERENCES dbo.InventoryTypes(Id);
        END;
        """;

    public const string PurchaseOrdersLifecycleSql = """
        IF OBJECT_ID(N'dbo.PurchaseOrders', N'U') IS NOT NULL
        BEGIN
            IF COL_LENGTH(N'dbo.PurchaseOrders', N'CreatedAtUtc') IS NULL
                ALTER TABLE dbo.PurchaseOrders ADD CreatedAtUtc datetimeoffset(7) NOT NULL CONSTRAINT DF_PurchaseOrders_CreatedAtUtc DEFAULT (SYSUTCDATETIME());
            IF COL_LENGTH(N'dbo.PurchaseOrders', N'ApprovedAtUtc') IS NULL
                ALTER TABLE dbo.PurchaseOrders ADD ApprovedAtUtc datetimeoffset(7) NULL;
            IF COL_LENGTH(N'dbo.PurchaseOrders', N'ReceivedAtUtc') IS NULL
                ALTER TABLE dbo.PurchaseOrders ADD ReceivedAtUtc datetimeoffset(7) NULL;
            IF COL_LENGTH(N'dbo.PurchaseOrders', N'AccountedAtUtc') IS NULL
                ALTER TABLE dbo.PurchaseOrders ADD AccountedAtUtc datetimeoffset(7) NULL;
            IF COL_LENGTH(N'dbo.PurchaseOrders', N'CancelledAtUtc') IS NULL
                ALTER TABLE dbo.PurchaseOrders ADD CancelledAtUtc datetimeoffset(7) NULL;

            UPDATE dbo.PurchaseOrders
            SET Status = N'Aprobada', ApprovedAtUtc = COALESCE(ApprovedAtUtc, CreatedAtUtc)
            WHERE Status = N'Confirmada';
        END;
        """;

    public const string AccountingBatchesAndEntriesSql = """
        IF OBJECT_ID(N'dbo.AccountingBatches', N'U') IS NULL
        BEGIN
            CREATE TABLE dbo.AccountingBatches (
                Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_AccountingBatches PRIMARY KEY,
                BatchGuid uniqueidentifier NOT NULL,
                PurchaseOrderId int NOT NULL,
                AuxiliarySystemId int NOT NULL CONSTRAINT DF_AccountingBatches_Aux DEFAULT (7),
                Description nvarchar(200) NOT NULL,
                EntryDate date NOT NULL,
                TotalDebit decimal(18,2) NOT NULL,
                TotalCredit decimal(18,2) NOT NULL,
                Status nvarchar(20) NOT NULL,
                ExternalEntryNumber int NULL,
                HttpStatusCode int NULL,
                RequestPayloadJson nvarchar(max) NULL,
                ResponsePayloadJson nvarchar(max) NULL,
                ErrorMessage nvarchar(2000) NULL,
                Attempts int NOT NULL CONSTRAINT DF_AccountingBatches_Attempts DEFAULT (0),
                CreatedAtUtc datetimeoffset(7) NOT NULL CONSTRAINT DF_AccountingBatches_CreatedAtUtc DEFAULT (SYSUTCDATETIME()),
                LastAttemptAtUtc datetimeoffset(7) NULL,
                SentAtUtc datetimeoffset(7) NULL,
                CONSTRAINT FK_AccountingBatches_PurchaseOrders_PurchaseOrderId
                    FOREIGN KEY (PurchaseOrderId) REFERENCES dbo.PurchaseOrders(Id)
            );
            CREATE UNIQUE INDEX IX_AccountingBatches_BatchGuid ON dbo.AccountingBatches(BatchGuid);
            CREATE UNIQUE INDEX IX_AccountingBatches_PurchaseOrderId ON dbo.AccountingBatches(PurchaseOrderId);
        END;

        IF OBJECT_ID(N'dbo.AccountingEntries', N'U') IS NOT NULL
           AND COL_LENGTH(N'dbo.AccountingEntries', N'AccountingBatchId') IS NULL
        BEGIN
            -- Migra esquema provisional (sin lotes) al esquema auditable por lote.
            -- Si la tabla provisional no tiene asientos enviados externamente, se reemplaza limpiamente.
            IF NOT EXISTS (SELECT 1 FROM dbo.AccountingEntries WHERE Status = N'Enviado')
            BEGIN
                DROP TABLE dbo.AccountingEntries;
                CREATE TABLE dbo.AccountingEntries (
                    Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_AccountingEntries PRIMARY KEY,
                    JournalId uniqueidentifier NOT NULL,
                    AccountingBatchId int NOT NULL,
                    PurchaseOrderId int NOT NULL,
                    Description nvarchar(200) NOT NULL,
                    InventoryTypeId int NOT NULL,
                    InventoryTypeName nvarchar(120) NOT NULL,
                    AccountId int NOT NULL,
                    AccountLabel nvarchar(160) NOT NULL,
                    Movement nvarchar(2) NOT NULL,
                    EntryDate date NOT NULL,
                    Amount decimal(18,2) NOT NULL,
                    Status nvarchar(20) NOT NULL,
                    ExternalLineId int NULL,
                    PostBalance decimal(18,2) NULL,
                    CONSTRAINT FK_AccountingEntries_AccountingBatches_AccountingBatchId
                        FOREIGN KEY (AccountingBatchId) REFERENCES dbo.AccountingBatches(Id) ON DELETE CASCADE,
                    CONSTRAINT FK_AccountingEntries_PurchaseOrders_PurchaseOrderId
                        FOREIGN KEY (PurchaseOrderId) REFERENCES dbo.PurchaseOrders(Id)
                );
                CREATE UNIQUE INDEX IX_AccountingEntries_JournalId ON dbo.AccountingEntries(JournalId);
                CREATE UNIQUE INDEX IX_AccountingEntries_AccountingBatchId_Movement_AccountId_InventoryTypeId
                    ON dbo.AccountingEntries(AccountingBatchId, Movement, AccountId, InventoryTypeId);
            END;
        END;
        """;

    public static async Task ApplyAsync(CompraNexusDbContext db, ILogger logger)
    {
        await db.Database.ExecuteSqlRawAsync(AppUsersSql);
        try
        {
            await db.Database.ExecuteSqlRawAsync(InventoryTypesAndArticlesSql);
            await db.Database.ExecuteSqlRawAsync(PurchaseOrdersLifecycleSql);
            await db.Database.ExecuteSqlRawAsync(AccountingBatchesAndEntriesSql);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Advertencia al aplicar parches de esquema de integración contable.");
        }
    }
}
