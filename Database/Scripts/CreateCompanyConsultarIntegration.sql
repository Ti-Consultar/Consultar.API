-- Executar no banco do MRP antes de utilizar os endpoints de parametrização.
IF OBJECT_ID(N'dbo.CompanyConsultarIntegration', N'U') IS NULL
BEGIN
CREATE TABLE [dbo].[CompanyConsultarIntegration] (
    [CompanyId] INT NOT NULL,
    [Enabled] BIT NOT NULL CONSTRAINT [DF_CompanyConsultarIntegration_Enabled] DEFAULT (0),
    [SchemaName] NVARCHAR(128) NULL,
    [UpdatedAtUtc] DATETIME2(7) NOT NULL CONSTRAINT [DF_CompanyConsultarIntegration_UpdatedAtUtc] DEFAULT SYSUTCDATETIME(),
    CONSTRAINT [PK_CompanyConsultarIntegration] PRIMARY KEY ([CompanyId]),
    CONSTRAINT [FK_CompanyConsultarIntegration_Companies] FOREIGN KEY ([CompanyId])
        REFERENCES [dbo].[Companies] ([Id])
);

END;
