-- Informe o plano de contas, o ano e o mes desejados.
DECLARE @AccountPlanId INT = NULL;
DECLARE @Year INT = 2026;
DECLARE @Month INT = 1;

SELECT
    b.Id AS BalanceteId,
    b.AccountPlansId AS AccountPlanId,
    b.DateYear,
    b.DateMonth,
    bd.Id AS BalanceteDataId,
    bd.CostCenter,
    bd.Name,
    bd.InitialValue,
    bd.Debit,
    bd.Credit,
    bd.FinalValue
FROM dbo.Balancete b
INNER JOIN dbo.BalanceteData bd ON bd.BalanceteId = b.Id
WHERE b.AccountPlansId = @AccountPlanId
  AND b.DateYear = @Year
  AND b.DateMonth = @Month
ORDER BY b.Id, bd.CostCenter, bd.Id;
