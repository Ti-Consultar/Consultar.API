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
GO
CREATE UNIQUE INDEX [IX_Vp6DreMappingItem_AccountPlanId_SourceType_SourceId]
    ON [dbo].[Vp6DreMappingItem] ([AccountPlanId], [SourceType], [SourceId]);
