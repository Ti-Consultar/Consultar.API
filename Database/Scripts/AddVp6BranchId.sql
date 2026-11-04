-- Alternative additive deployment for an existing installation. Review before execution.
-- Publish the Database DACPAC OR this script before deploying the new API.
-- Legacy rows remain NULL: the user must select the branch, never infer a mapping.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N'dbo.AccountPlanVp6Integration', N'U') IS NULL
    THROW 51000, 'Publish AccountPlanVp6Integration before adding BranchId.', 1;
IF COL_LENGTH(N'dbo.AccountPlanVp6Integration', N'BranchId') IS NULL
    ALTER TABLE [dbo].[AccountPlanVp6Integration] ADD [BranchId] BIGINT NULL;
ELSE IF NOT EXISTS (
    SELECT 1 FROM sys.columns
    WHERE object_id = OBJECT_ID(N'dbo.AccountPlanVp6Integration') AND name = N'BranchId'
      AND system_type_id = TYPE_ID(N'bigint') AND is_nullable = 1)
    THROW 51001, 'BranchId differs from the expected nullable BIGINT. Review the schema.', 1;
COMMIT TRANSACTION;
