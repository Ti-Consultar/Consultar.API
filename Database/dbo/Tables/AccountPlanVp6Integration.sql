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
