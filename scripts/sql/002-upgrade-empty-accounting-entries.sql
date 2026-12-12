-- CompraNexus / ISO-810 + ISO-815
-- One-time, explicit upgrade for a legacy AccountingEntries table with ZERO rows.
-- Requires a verified external backup. Does not delete, truncate or copy business data.
-- It archives the old EMPTY table and lets SchemaPatches create the current new table
-- when the API starts. NEVER run against a database with accounting entries.
-- Execute only against the intended database, with the API stopped.
-- No GO separators so SQL Server integration tests can execute this exact script.

SET NOCOUNT ON;
SET XACT_ABORT ON;

BEGIN TRY
    BEGIN TRANSACTION;

    IF DB_NAME() <> N'CompraNexus'
       AND DB_NAME() NOT LIKE N'CompraNexus[_]Test[_]%'
        THROW 51050, N'Wrong database. This script only supports CompraNexus or isolated CompraNexus_Test_* databases.', 1;

    IF OBJECT_ID(N'dbo.AccountingEntries', N'U') IS NULL
    BEGIN
        PRINT N'No old AccountingEntries table: no migration required.';
    END
    ELSE IF COL_LENGTH(N'dbo.AccountingEntries', N'AccountingBatchId') IS NOT NULL
    BEGIN
        PRINT N'AccountingEntries already uses the new batch schema: no migration required.';
    END
    ELSE
    BEGIN
        -- Acquire an exclusive lock for the duration of the transaction.
        IF EXISTS (SELECT 1 FROM dbo.AccountingEntries WITH (TABLOCKX, HOLDLOCK))
            THROW 51051, N'Legacy accounting entries exist: migration blocked. Never discard historical entries.', 1;

        IF OBJECT_ID(N'dbo.AccountingEntries_Legacy_2026', N'U') IS NOT NULL
            THROW 51052, N'AccountingEntries_Legacy_2026 already exists: inspect before proceeding.', 1;

        IF OBJECT_ID(N'dbo.AccountingBatches', N'U') IS NOT NULL
            THROW 51053, N'AccountingBatches already exists while entries are legacy: inspect the partial state manually.', 1;

        IF EXISTS (
            SELECT 1 FROM sys.foreign_keys
            WHERE referenced_object_id = OBJECT_ID(N'dbo.AccountingEntries')
        )
            THROW 51054, N'Other tables reference the legacy AccountingEntries: inspect dependencies manually.', 1;

        IF OBJECT_ID(N'dbo.PurchaseOrders', N'U') IS NULL
            THROW 51055, N'PurchaseOrders is missing: not a supported legacy CompraNexus schema.', 1;

        -- Ensure archive constraint names will not collide with existing objects.
        IF OBJECT_ID(N'dbo.PK_AccountingEntries_Legacy_2026', N'PK') IS NOT NULL
           OR OBJECT_ID(N'dbo.FK_AccountingEntries_Legacy_2026_PurchaseOrders_PurchaseOrderId', N'F') IS NOT NULL
            THROW 51056, N'Archive constraint names already exist: inspect before proceeding.', 1;

        -- SQL Server sp_rename preserves the original table, metadata, and any
        -- foreign keys it owns. Nothing is dropped.
        EXEC sys.sp_rename N'dbo.AccountingEntries', N'AccountingEntries_Legacy_2026', N'OBJECT';

        -- SQL Server constraint names are schema-scoped; free the original
        -- names so the new AccountingEntries table can be created normally.
        IF OBJECT_ID(N'dbo.PK_AccountingEntries', N'PK') IS NOT NULL
            EXEC sys.sp_rename N'dbo.PK_AccountingEntries', N'PK_AccountingEntries_Legacy_2026', N'OBJECT';

        IF OBJECT_ID(N'dbo.FK_AccountingEntries_PurchaseOrders_PurchaseOrderId', N'F') IS NOT NULL
            EXEC sys.sp_rename
                N'dbo.FK_AccountingEntries_PurchaseOrders_PurchaseOrderId',
                N'FK_AccountingEntries_Legacy_2026_PurchaseOrders_PurchaseOrderId',
                N'OBJECT';

        PRINT N'Legacy EMPTY AccountingEntries archived as AccountingEntries_Legacy_2026; original data preserved.';
        PRINT N'SchemaPatches can now create the new AccountingBatches and AccountingEntries on API startup.';
    END;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
