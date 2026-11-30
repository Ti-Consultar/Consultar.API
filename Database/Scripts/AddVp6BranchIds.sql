-- Run before deploying the API, with writes to VP6 links stopped.
-- Preserves each existing BranchId; safe to rerun. No database is changed at startup.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N'dbo.AccountPlanVp6Integration', N'U') IS NULL
    THROW 51000, 'Create AccountPlanVp6Integration before applying this script.', 1;
IF COL_LENGTH(N'dbo.AccountPlanVp6Integration', N'BranchIds') IS NULL
BEGIN
    ALTER TABLE dbo.AccountPlanVp6Integration ADD BranchIds NVARCHAR(MAX) NOT NULL
        CONSTRAINT DF_AccountPlanVp6Integration_BranchIds DEFAULT N'[]';
    IF COL_LENGTH(N'dbo.AccountPlanVp6Integration', N'BranchId') IS NOT NULL
        EXEC sys.sp_executesql N'UPDATE dbo.AccountPlanVp6Integration
            SET BranchIds = N''['' + CONVERT(nvarchar(20), BranchId) + N'']'' WHERE BranchId IS NOT NULL;';
END;
-- Keep the obsolete nullable BranchId column for a separate cleanup deployment.
-- Only BranchIds is read and written by the new API.
COMMIT TRANSACTION;
