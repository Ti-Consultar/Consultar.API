-- Apply before deploying the API. Creates only De/Para tables; no DRE or financial data is changed.
-- Safe to rerun. Requires the existing VP6 integration table and its BranchIds upgrade.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N'dbo.AccountPlanVp6Integration', N'U') IS NULL OR COL_LENGTH(N'dbo.AccountPlanVp6Integration', N'BranchIds') IS NULL
    THROW 51000, 'Apply the AccountPlanVp6Integration and BranchIds scripts first.', 1;
IF OBJECT_ID(N'dbo.Vp6DreMapping', N'U') IS NULL
BEGIN
CREATE TABLE [dbo].[Vp6DreMapping]
(
    [AccountPlanId] INT NOT NULL,
    [Revision] UNIQUEIDENTIFIER NOT NULL,
    [ContextKey] NVARCHAR(64) NOT NULL,
    [Versao] BIGINT NOT NULL,
    [Visao] NVARCHAR(100) NOT NULL,
    [UpdatedAt] DATETIMEOFFSET(7) NOT NULL,
    [UpdatedByUserId] INT NOT NULL,
    CONSTRAINT [PK_Vp6DreMapping] PRIMARY KEY ([AccountPlanId]),
    CONSTRAINT [FK_Vp6DreMapping_Integration] FOREIGN KEY ([AccountPlanId]) REFERENCES [dbo].[AccountPlanVp6Integration] ([AccountPlanId]),
    CONSTRAINT [FK_Vp6DreMapping_User] FOREIGN KEY ([UpdatedByUserId]) REFERENCES [dbo].[Users] ([Id])
);

END;
IF OBJECT_ID(N'dbo.Vp6DreMappingItem', N'U') IS NULL
BEGIN
CREATE TABLE [dbo].[Vp6DreMappingItem]
(
    [Id] UNIQUEIDENTIFIER NOT NULL,
    [AccountPlanId] INT NOT NULL,
    [SourceType] NVARCHAR(20) NOT NULL,
    [SourceId] BIGINT NOT NULL,
    [SourceName] NVARCHAR(500) NULL,
    [SourceCode] NVARCHAR(200) NULL,
    [DestinationClassificationId] INT NOT NULL,
    CONSTRAINT [PK_Vp6DreMappingItem] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_Vp6DreMappingItem_Mapping] FOREIGN KEY ([AccountPlanId]) REFERENCES [dbo].[Vp6DreMapping] ([AccountPlanId]),
    CONSTRAINT [FK_Vp6DreMappingItem_Classification] FOREIGN KEY ([DestinationClassificationId]) REFERENCES [dbo].[AccountPlanClassification] ([Id])
);
CREATE UNIQUE INDEX [IX_Vp6DreMappingItem_AccountPlanId_SourceType_SourceId]
    ON [dbo].[Vp6DreMappingItem] ([AccountPlanId], [SourceType], [SourceId]);

END;
COMMIT TRANSACTION;
