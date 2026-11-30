-- Informe o plano de contas desejado.
DECLARE @AccountPlanId INT = NULL;

SELECT
    apc.Id,
    apc.AccountPlanId,
    apc.Name,
    apc.TypeOrder,
    apc.TypeClassification,
    apc.TotalizerClassificationId,
    apc.BalancoReclassificadoId
FROM dbo.AccountPlanClassification apc
WHERE apc.AccountPlanId = @AccountPlanId
ORDER BY apc.TypeOrder, apc.Id;
