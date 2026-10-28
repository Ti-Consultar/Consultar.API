/*
    Extracao para conferencia: balancete bruto e classificacoes de um plano.
    SQL Server. Apenas leitura das tabelas da aplicacao.

    Preencha @AccountPlanId, @Year e @Month (obrigatorios).
    O plano pode pertencer a grupo, empresa ou subempresa.
    Cada importacao do periodo permanece identificada separadamente.

    Se voce so tem o GroupId, localize o plano antes de executar:
      SELECT Id AS AccountPlanId, GroupId, CompanyId, SubCompanyId
      FROM dbo.AccountPlans
      WHERE GroupId = <GroupId>
      ORDER BY Id;
    Um grupo pode ter varios planos: escolha o AccountPlanId desejado.

    Resultados:
      1. Planos e importacoes do periodo (inclusive planos sem importacao).
      2. Linhas originais do balancete, sem joins com classificacoes.
      3. Classificacoes e vinculos por CostCenter usados pelo fluxo legado.
      4. Cadastro AccountPlanAccount, se a tabela existir.

    Classificacoes representam o cadastro atual, nao um historico mensal.
    Nenhum saldo e recalculado, somado ou tem seu sinal alterado.
*/
SET NOCOUNT ON;

DECLARE @AccountPlanId INT = NULL;   -- OBRIGATORIO: Id em dbo.AccountPlans.
DECLARE @Year INT = 2026;
DECLARE @Month INT = 1;

IF @AccountPlanId IS NULL OR @AccountPlanId <= 0
BEGIN
    THROW 50001, 'Informe um @AccountPlanId valido.', 1;
END;

IF @Year IS NULL OR @Year NOT BETWEEN 1 AND 9999
   OR @Month IS NULL OR @Month NOT BETWEEN 1 AND 12
BEGIN
    THROW 50002, 'Informe @Year e @Month validos.', 1;
END;

DECLARE @SelectedPlans TABLE (AccountPlanId INT PRIMARY KEY);
DECLARE @SelectedBalances TABLE
(
    BalanceteId INT PRIMARY KEY,
    AccountPlanId INT NOT NULL
);

INSERT INTO @SelectedPlans (AccountPlanId)
SELECT ap.Id
FROM dbo.AccountPlans AS ap
WHERE ap.Id = @AccountPlanId;

IF NOT EXISTS (SELECT 1 FROM @SelectedPlans)
BEGIN
    THROW 50003, 'AccountPlanId nao encontrado.', 1;
END;

INSERT INTO @SelectedBalances (BalanceteId, AccountPlanId)
SELECT b.Id, b.AccountPlansId
FROM dbo.Balancete AS b
INNER JOIN @SelectedPlans AS p ON p.AccountPlanId = b.AccountPlansId
WHERE b.DateYear = @Year AND b.DateMonth = @Month;

-- 1. Identificacao e quantidade de importacoes/linhas no periodo.
SELECT
    ap.Id AS AccountPlanId,
    ap.GroupId,
    g.Name AS GroupName,
    ap.CompanyId AS PlanCompanyId,
    company.Name AS PlanCompanyName,
    ap.SubCompanyId,
    sc.Name AS SubCompanyName,
    ap.SourceMode,
    @Year AS RequestedYear,
    @Month AS RequestedMonth,
    b.Id AS BalanceteId,
    b.Status AS BalanceteStatus,
    b.DateCreate,
    (SELECT COUNT(*) FROM @SelectedBalances AS sb
     WHERE sb.AccountPlanId = ap.Id) AS ImportsInPeriod,
    (SELECT COUNT(*) FROM dbo.BalanceteData AS bd
     WHERE bd.BalanceteId = b.Id) AS ImportedRows
FROM @SelectedPlans AS p
INNER JOIN dbo.AccountPlans AS ap ON ap.Id = p.AccountPlanId
LEFT JOIN dbo.Groups AS g ON g.Id = ap.GroupId
LEFT JOIN dbo.Companies AS company ON company.Id = ap.CompanyId
LEFT JOIN dbo.SubCompanies AS sc ON sc.Id = ap.SubCompanyId
LEFT JOIN @SelectedBalances AS selectedBalance ON selectedBalance.AccountPlanId = ap.Id
LEFT JOIN dbo.Balancete AS b ON b.Id = selectedBalance.BalanceteId
ORDER BY ap.Id, b.Id;

-- 2. Balancete bruto. Nao elimina sinteticas, duplicatas ou saldos zero.
-- HasDescendantsInImport e apenas uma inferencia pela hierarquia pontuada
-- do CostCenter; nao e um indicador contabil cadastrado no banco.
SELECT
    sb.AccountPlanId,
    b.Id AS BalanceteId,
    b.DateYear,
    b.DateMonth,
    bd.Id AS BalanceteDataId,
    bd.CostCenter,
    bd.Name,
    bd.InitialValue,
    bd.Debit,
    bd.Credit,
    bd.FinalValue,
    COUNT(*) OVER (PARTITION BY bd.BalanceteId, bd.CostCenter) AS RowsWithSameCode,
    CAST(CASE WHEN EXISTS
    (
        SELECT 1
        FROM dbo.BalanceteData AS child
        WHERE child.BalanceteId = bd.BalanceteId
          AND NULLIF(RTRIM(bd.CostCenter), '') IS NOT NULL
          AND CHARINDEX(RTRIM(bd.CostCenter) + '.', child.CostCenter) = 1
    ) THEN 1 ELSE 0 END AS BIT) AS HasDescendantsInImport
FROM @SelectedBalances AS sb
INNER JOIN dbo.Balancete AS b ON b.Id = sb.BalanceteId
INNER JOIN dbo.BalanceteData AS bd ON bd.BalanceteId = b.Id
ORDER BY sb.AccountPlanId, b.Id, bd.CostCenter, bd.Id;

-- 3. Todas as classificacoes atuais, inclusive sem contas vinculadas.
-- O vinculo legado usa AccountPlanId + CostCenter, nao BalanceteDataId.
SELECT
    apc.AccountPlanId,
    apc.TypeClassification,
    CASE apc.TypeClassification
        WHEN 1 THEN 'Ativo'
        WHEN 2 THEN 'Passivo'
        WHEN 3 THEN 'DRE'
        ELSE 'Nao informado ou desconhecido'
    END AS ClassificationTypeName,
    apc.Id AS AccountPlanClassificationId,
    apc.Name AS ClassificationName,
    apc.TypeOrder AS ClassificationOrder,
    apc.TotalizerClassificationId,
    tc.AccountPlanId AS TotalizerAccountPlanId,
    tc.Name AS TotalizerName,
    tc.TypeOrder AS TotalizerOrder,
    apc.BalancoReclassificadoId,
    br.AccountPlanId AS ReclassifiedGroupAccountPlanId,
    br.Name AS ReclassifiedGroupName,
    br.TypeOrder AS ReclassifiedGroupOrder,
    bond.Id AS ClassificationLinkId,
    bond.CostCenter,
    CASE WHEN bond.Id IS NOT NULL THEN
        (SELECT COUNT(*)
         FROM dbo.BalanceteDataAccountPlanClassification AS otherBond
         WHERE otherBond.AccountPlanClassificationId = apc.Id
           AND otherBond.CostCenter = bond.CostCenter)
    END AS IdenticalLinkCount,
    CASE WHEN bond.Id IS NOT NULL THEN
        (SELECT COUNT(*)
         FROM @SelectedBalances AS sb
         INNER JOIN dbo.BalanceteData AS bd ON bd.BalanceteId = sb.BalanceteId
         WHERE sb.AccountPlanId = apc.AccountPlanId
           AND bd.CostCenter = bond.CostCenter)
    END AS MatchingRowsInPeriod
FROM @SelectedPlans AS p
INNER JOIN dbo.AccountPlanClassification AS apc ON apc.AccountPlanId = p.AccountPlanId
LEFT JOIN dbo.TotalizerClassification AS tc ON tc.Id = apc.TotalizerClassificationId
LEFT JOIN dbo.BalancoReclassificado AS br ON br.Id = apc.BalancoReclassificadoId
LEFT JOIN dbo.BalanceteDataAccountPlanClassification AS bond
    ON bond.AccountPlanClassificationId = apc.Id
ORDER BY apc.AccountPlanId, apc.TypeClassification, br.TypeOrder,
    tc.TypeOrder, apc.TypeOrder, apc.Id, bond.CostCenter, bond.Id;

-- 4. Cadastro atual de contas, para comparar com os vinculos legados.
IF OBJECT_ID(N'dbo.AccountPlanAccount', N'U') IS NOT NULL
BEGIN
    SELECT
        apa.AccountPlanId,
        apa.Id AS AccountPlanAccountId,
        apa.CostCenter,
        apa.Name,
        apa.Status,
        apa.Origin,
        apa.AccountPlanClassificationId,
        apc.AccountPlanId AS ClassificationAccountPlanId,
        apc.Name AS ClassificationName,
        apc.TypeClassification,
        apc.TotalizerClassificationId,
        apc.BalancoReclassificadoId,
        apa.CreatedAt,
        apa.UpdatedAt
    FROM @SelectedPlans AS p
    INNER JOIN dbo.AccountPlanAccount AS apa ON apa.AccountPlanId = p.AccountPlanId
    LEFT JOIN dbo.AccountPlanClassification AS apc ON apc.Id = apa.AccountPlanClassificationId
    ORDER BY apa.AccountPlanId, apa.CostCenter, apa.Id;
END;
