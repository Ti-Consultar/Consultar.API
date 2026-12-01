# Perfil de apresentação da DRE Dinauto

A DRE V2 pode reorganizar Outros Resultados Operacionais sem modificar o plano,
os vínculos de contas ou os cálculos legados. A configuração do backend ativa o
perfil somente quando **AccountPlanId e GroupId** coincidem com o plano no banco.
Não há seleção por nome da empresa, parâmetro enviado pelo frontend ou mudança
no catálogo global. Os controles de acesso existentes continuam sendo aplicados.

## Ativação e reversão

Em `ConsultarMRP.API/appsettings.json`, a configuração autorizada para a Dinauto é:

```json
{
  "DreLayout": {
    "OtherOperatingResultsV2": [
      { "GroupId": 6006, "AccountPlanId": 7006 }
    ]
  }
}
```

O plano 7006 precisa pertencer ao grupo 6006 no banco do ambiente. Os outros
planos, inclusive os do mesmo grupo, usam o comportamento anterior. A ausência
da seção ou uma lista vazia mantém o layout padrão para todos. Para reverter,
remova a entrada da configuração efetiva e reinicie a API. Verifique overrides
de ambiente/variáveis: listas de configuração .NET são combinadas por índice;
um array vazio em outro arquivo não necessariamente apaga uma entrada herdada.
Não é necessária migração SQL. A mudança local de configuração não publica a API.

## Contrato e alcance

- `GET /api/v2/dre`, `GET /api/v2/dre/structure` e os detalhes de linhas utilizam
  o perfil. Fontes MRP, VP6 completo e orçamento VP6 com realizado MRP estão cobertas.
- `OTHER_OPERATING_RESULTS_TOTAL` é uma seção calculada, não mapeável, de nível
  zero, anterior ao Lucro Operacional. Seu valor soma as três classificações filhas,
  com os sinais originais e sem transformar valores desconhecidos em zero.
- `OTHER_OPERATING_RESULTS`, `CAPITAL_GAINS_AND_LOSSES` e
  `OTHER_NON_OPERATING_INCOME` mantêm seus códigos, IDs e fontes originais.
  Apenas a última recebe o nome de apresentação `Outras Receitas Operacionais`.
- Os três filhos ficam dentro do novo grupo. Despesas Operacionais mantém as
  quatro classificações de despesa. O detalhamento dos grupos acompanha essa
  organização, sem incluir Outros Resultados no detalhamento das despesas.
- Valores existentes, inclusive percentuais, EBITDA, NOPAT e Lucro Líquido, são
  preservados. O perfil é aplicado depois dos cálculos, em todos os períodos e
  colunas disponíveis: meses, acumulado, orçamento, realizado, variação e Rolling.
- Tela, Excel e dashboards que consomem a DRE V2 devem respeitar `name`,
  `displayOrder`, `level` e `parentCode`, incluindo a nova seção. Este repositório
  não contém a implementação dessas telas/exportações. Endpoints legados e
  relatórios com estruturas próprias permanecem com o comportamento anterior.

## Dados incompatíveis

A especificação exige manter Lucro Operacional e Lucro Antes do Resultado
Financeiro sem alterações. Para o perfil ativo, cada célula conhecida é validada:

`Margem de Contribuição + Despesas Operacionais + novo subtotal = Lucro Operacional`

`Lucro Antes do Resultado Financeiro = Lucro Operacional`

Diferenças em centavos provocam `DreV2MappingException` (HTTP 400 no relatório),
com cenário e período. Isso pode ocorrer se Ganhos e Perdas de Capital, Outras
Receitas ou o bloco opcional Outros Resultados tiverem valores incompatíveis com
essas igualdades. A API não recalcula os indicadores nem oculta a diferença.
A estrutura continua consultável para diagnóstico. Células desconhecidas VP6
permanecem nulas; não constituem confirmação de reconciliação.

## Validação antes de publicar

Comparar o plano 7006 antes/depois em todos os meses, acumulado e ano, inclusive
no orçamento. Outubro de 2026: 1.684.364,61 - 1.676.828,32 + 220.752,28 =
228.288,57. Verificar também os detalhes, a exportação Excel e consumidores da
DRE V2. Consultar pelo menos um plano não habilitado e confirmar a resposta
original. Os testes automatizados usam dados locais sintéticos; não substituem
essa conferência com os dados reais da Dinauto.
