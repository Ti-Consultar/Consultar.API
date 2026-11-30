-- Run in the selected MRP database before deploying the accountPlanId-based API.
-- Creates the new table and copies unambiguous company-level links. No data is deleted.
-- Stop old API writers while applying this one-time upgrade; do not run both API versions together.
SET XACT_ABORT ON;
SET TRANSACTION ISOLATION LEVEL SERIALIZABLE;
BEGIN TRY
    BEGIN TRANSACTION;

    IF OBJECT_ID(N'dbo.AccountPlanVp6Integration', N'U') IS NULL
    BEGIN
        CREATE TABLE [dbo].[AccountPlanVp6Integration]
        (
            [AccountPlanId] INT NOT NULL,
            [SchemaName] NVARCHAR(MAX) NOT NULL,
            [BranchIds] NVARCHAR(MAX) NOT NULL DEFAULT N'[]',
            [Enabled] BIT NOT NULL,
            [CreatedAt] DATETIMEOFFSET(7) NOT NULL,
            [UpdatedAt] DATETIMEOFFSET(7) NOT NULL,
            [UpdatedByUserId] INT NOT NULL,
            CONSTRAINT [PK_AccountPlanVp6Integration] PRIMARY KEY ([AccountPlanId]),
            CONSTRAINT [CK_AccountPlanVp6Integration_SchemaName] CHECK (LEN([SchemaName]) > 0),
            CONSTRAINT [FK_AccountPlanVp6Integration_AccountPlan] FOREIGN KEY ([AccountPlanId])
                REFERENCES [dbo].[AccountPlans] ([Id]) ON DELETE NO ACTION,
            CONSTRAINT [FK_AccountPlanVp6Integration_UpdatedByUser] FOREIGN KEY ([UpdatedByUserId])
                REFERENCES [dbo].[Users] ([Id]) ON DELETE NO ACTION
        );
    END;

    IF OBJECT_ID(N'dbo.CompanyVp6Integration', N'U') IS NOT NULL
    BEGIN
        -- Dynamic batch also supports fresh installations where the legacy table never existed.
        EXEC sys.sp_executesql N'
            IF EXISTS (
                SELECT legacy.CompanyId
                FROM dbo.CompanyVp6Integration AS legacy
                LEFT JOIN dbo.Companies AS c ON c.Id = legacy.CompanyId
                LEFT JOIN dbo.AccountPlans AS ap ON ap.CompanyId = c.Id
                    AND ap.GroupId = c.GroupId AND ap.SubCompanyId IS NULL
                GROUP BY legacy.CompanyId
                HAVING COUNT(ap.Id) <> 1
            )
                THROW 51000, ''Vinculo VP6 sem plano de empresa unico. Resolva o mapeamento antes de executar novamente.'', 1;

            DECLARE @Mapping TABLE (CompanyId INT PRIMARY KEY, AccountPlanId INT NOT NULL);
            INSERT INTO @Mapping (CompanyId, AccountPlanId)
            SELECT legacy.CompanyId, ap.Id
            FROM dbo.CompanyVp6Integration AS legacy
            JOIN dbo.Companies AS c ON c.Id = legacy.CompanyId
            JOIN dbo.AccountPlans AS ap ON ap.CompanyId = c.Id
                AND ap.GroupId = c.GroupId AND ap.SubCompanyId IS NULL;

            IF EXISTS (
                SELECT 1
                FROM dbo.CompanyVp6Integration AS legacy
                JOIN @Mapping AS m ON m.CompanyId = legacy.CompanyId
                JOIN dbo.AccountPlanVp6Integration AS target ON target.AccountPlanId = m.AccountPlanId
                WHERE CONVERT(VARBINARY(MAX), target.SchemaName) <> CONVERT(VARBINARY(MAX), legacy.SchemaName)
                    OR target.Enabled <> legacy.Enabled
                    OR target.CreatedAt <> legacy.CreatedAt
                    OR target.UpdatedAt <> legacy.UpdatedAt
                    OR target.UpdatedByUserId <> legacy.UpdatedByUserId
            )
                THROW 51001, ''Destino VP6 ja possui configuracao diferente. Nenhum vinculo sera sobrescrito.'', 1;

            INSERT INTO dbo.AccountPlanVp6Integration
                (AccountPlanId, SchemaName, Enabled, CreatedAt, UpdatedAt, UpdatedByUserId)
            SELECT m.AccountPlanId, legacy.SchemaName, legacy.Enabled,
                legacy.CreatedAt, legacy.UpdatedAt, legacy.UpdatedByUserId
            FROM dbo.CompanyVp6Integration AS legacy
            JOIN @Mapping AS m ON m.CompanyId = legacy.CompanyId
            WHERE NOT EXISTS (
                SELECT 1 FROM dbo.AccountPlanVp6Integration AS target WHERE target.AccountPlanId = m.AccountPlanId
            );
        ';
    END;

    COMMIT TRANSACTION;
    SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
    THROW;
END CATCH;
