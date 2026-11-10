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
