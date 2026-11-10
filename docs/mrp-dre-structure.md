# Linhas da DRE MRP

`GET /api/v2/dre/structure?accountPlanId=16025`

Requer JWT MRP e acesso de leitura ao escopo do plano. Não exige integração VP6,
ano, orçamento, balancete ou lançamentos. Não calcula valores financeiros.

Fonte: `DreRowCatalog` define os códigos estáveis, ordem, nomes de apresentação,
hierarquia e tipos da DRE V2. `TotalizerClassification` e
`AccountPlanClassification` fornecem os IDs efetivos do plano. A consulta usa o
mesmo intervalo de totalizadores DRE (TypeOrder 11 a 30) e tipo DRE (3) do
relatório. `DreV2Mapper.BindStructure` compartilha a associação com o relatório,
sem construir meses fictícios ou executar a consulta financeira.

Exemplo abreviado (IDs ilustrativos):

```json
{
  "accountPlanId": 16025,
  "rows": [
    {
      "code": "GROSS_REVENUE",
      "name": "Receita Operacional Bruta",
      "rowType": "section",
      "valueType": "currency",
      "displayOrder": 10,
      "level": 0,
      "parentCode": null,
      "canMap": false,
      "source": {
        "sourceType": "totalizer",
        "totalizerId": 100,
        "classificationId": null,
        "sourceParentTotalizerId": null
      }
    },
    {
      "code": "PRODUCT_SALES",
      "name": "Vendas de Produtos",
      "rowType": "classification",
      "valueType": "currency",
      "displayOrder": 20,
      "level": 1,
      "parentCode": "GROSS_REVENUE",
      "canMap": true,
      "source": {
        "sourceType": "classification",
        "totalizerId": null,
        "classificationId": 200,
        "sourceParentTotalizerId": 100
      }
    }
  ]
}
```

`rows` é uma lista ordenada, compatível com a representação da DRE V2. O cliente
pode montar uma árvore usando `parentCode`. Não usar nomes ou posições como
identificadores. `code` identifica a ocorrência visual; `source.classificationId`
identifica a classificação física dentro do `accountPlanId`.

`canMap=true` identifica classificações de entrada. Totalizadores, percentuais,
linhas calculadas e o ajuste de depreciação do EBITDA retornam false. Essa flag
prepara a seleção de candidatos; não implementa persistência nem regras de De/Para.
A depreciação aparece duas vezes no relatório: despesa e ajuste EBITDA, com códigos
distintos e o mesmo ID físico. O serviço reproduz esse alias estrutural sem cálculos.

Permissões compartilhadas em `AccountPlanAccessRepository`, extraídas sem alteração
de regra da integração VP6: grupo autoriza descendentes; filial não autoriza pais
nem irmãs. O endpoint VP6 continua usando a mesma regra.

- 200 com `rows: []`: plano acessível sem totalizadores DRE configurados.
- 400 `DreInvalidRequest`: accountPlanId inválido.
- 401 `Unauthenticated`: sessão ou identificador de usuário inválido.
- 404 `DreAccountPlanNotFound`: plano ausente, excluído ou sem acesso.
- 409 `DreStructureNotConfigured`: estrutura parcial, incompatível ou ambígua.

Linhas opcionais ausentes são omitidas, conforme o catálogo do relatório. Fontes
obrigatórias ausentes geram conflito em vez de devolver IDs inventados. Nomes de
fontes duplicados no mesmo contexto são rejeitados. Classificações personalizadas
fora do catálogo não são linhas da DRE V2 e não são adicionadas silenciosamente.
Uma futura mudança de nomenclatura precisa atualizar a associação do próprio
relatório, pois o modelo existente associa catálogo e fontes por nome/contexto.

Testes cobrem consistência com o relatório, IDs, ordenação, linhas opcionais,
ausência de valores financeiros, plano sem lançamentos/VP6, depreciação, escopos
de grupo/empresa/subempresa, configuração incompleta e metadados ambíguos.
