-- Informe o plano de contas desejado antes de executar.
-- Consulta somente leitura: uma linha por vinculo de classificacao.
DECLARE @AccountPlanId INT = NULL;

IF @AccountPlanId IS NULL
BEGIN
    ;THROW 50001, 'Informe o AccountPlanId para consultar os vinculos de classificacao.', 1;
END;

SELECT
    bond.Id AS BondId,
    apc.AccountPlanId,
    bond.CostCenter,
    bond.AccountPlanClassificationId,
    apc.Name AS ClassificationName,
    apc.TypeOrder,
    apc.TypeClassification,
    apc.TotalizerClassificationId,
    apc.BalancoReclassificadoId
FROM dbo.BalanceteDataAccountPlanClassification bond
INNER JOIN dbo.AccountPlanClassification apc
    ON apc.Id = bond.AccountPlanClassificationId
WHERE apc.AccountPlanId = @AccountPlanId
ORDER BY apc.TypeOrder, apc.Id, bond.CostCenter, bond.Id;
