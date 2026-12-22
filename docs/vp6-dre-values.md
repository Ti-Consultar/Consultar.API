# Valores VP6 na DRE V2

O endpoint existente aceita `source` e inclui avisos não bloqueantes em `warnings`:

| source | Orçado | Realizado |
|---|---|---|
| `mrp` (padrão) | MRP | MRP |
| `vp6-budget` | VP6 | MRP |
| `vp6-full` | VP6 | VP6 |

Exemplo: `GET /api/v2/dre?accountPlanId=20&year=2026&source=vp6-budget`.
A tela deve enviar a mesma seleção para
`GET /api/v2/dre/rows/{rowCode}/details?accountPlanId=20&year=2026&scenario=realizado&period=2026-01&source=vp6-budget`.
O backend não persiste valores financeiros nem muda a configuração ao consultar.
Não há fallback automático para MRP quando um modo VP6 falha.

## Pré-condições

JWT e acesso de leitura ao plano; integração habilitada; De/Para não vazio,
com contexto tenant/filiais atualizado, versão e visão salvas. A origem é identificada por tipo + ID,
nunca pelo nome. O backend consulta o ano solicitado com as filiais salvas,
contas incluídas e sem ano anterior. Revalida contexto e revisão após a chamada.

## Conversão e cálculos

O contrato VP6 utilizado é `meses: ["yyyy-MM", ...]` e valores decimais nos
campos `yyyy-MM_plan` e `yyyy-MM_real`. Esses nomes precisam ser conferidos na
homologação com o retorno real do tenant. Datas inválidas, anos diferentes,
origens ausentes/duplicadas e valores não numéricos não são convertidos em zero.

Várias origens independentes podem ser somadas no mesmo destino. A classificação
sem vínculo, ou com algum componente ausente/nulo, recebe `null`. No modo mesclado,
isso não altera o realizado MRP. Zero explícito é um valor disponível.
Meses com todos os valores nulos no cenário não são considerados disponíveis
para o rolling; meses com zero são considerados disponíveis.

Totalizadores e indicadores são calculados no MRP, sem importar resultados
calculados VP6 diretamente como totalizadores. Fórmulas seguem o catálogo DRE:
receitas, deduções, custos, resultado operacional, financeiro, impostos, EBITDA
e NOPAT. O ajuste do EBITDA inverte a classificação de depreciação uma única vez.
Sinais dos demais valores VP6 são preservados.

Os modos `mrp` e `vp6-budget` calculam o realizado com os vínculos entre os
códigos do balancete e as classificações DRE do plano. O De/Para VP6 não cria
esses vínculos. Se um mês com balancete não tiver nenhuma conta correspondente
e todos os totais estiverem zerados, a API retorna `MrpDreNoMatchedAccounts`
em `warnings` com os meses afetados e `destinationClassificationId` nulo.
Uma conta vinculada com movimento líquido zero é uma correspondência válida.

Os totais VP6 refletem o escopo do De/Para. Classificações sem vínculo ficam
em branco e não participam das fórmulas. Uma seção sem vínculos fica em branco.
Sem receita bruta mapeada, a receita líquida e os resultados dependentes ficam
nulos. Se faltar um valor de **origem mapeada**, o destino e todos os totais
que dependem dele ficam nulos no período. Confira a cobertura do De/Para antes
de interpretar os resultados como a DRE completa.
Acumulado soma os meses disponíveis; margens são recalculadas sobre os totais.
Rolling usa realizado até o último mês disponível e orçamento posterior,
reutilizando a seleção de períodos do MRP. Componentes ausentes permanecem nulos.
Variação monetária é realizado menos orçado (rolling menos orçado no anual).
Percentuais de variação seguem a convenção atual MRP: razão dos valores de
variação, não subtração em pontos percentuais.

## Detalhes

VP6 fornece agregados, não lançamentos contábeis. Em `vp6-full`,
`details.available=false`. Seções ainda podem ser expansíveis pela hierarquia.
No modo mesclado, `details.available` pode ser true porque o realizado tem
detalhes; somente `details.data.realizado` e `details.counts.realizado` são
mantidos. O frontend deve verificar o cenário ao oferecer detalhes.
Consultas de detalhes VP6 e de variação retornam `entries: []`.

## Erros previsíveis

Erros de domínio usam ProblemDetails, com `code` prefixado por `Vp6DreMapping`.

| HTTP | Sufixo | Ação |
|---|---|---|
| 400 | InvalidSourceMode / InvalidRequest | Corrigir origem, plano ou ano |
| 404 | NotFound | Plano inexistente ou sem acesso |
| 409 | NotConfigured / Disabled | Configurar e habilitar integração/De/Para |
| 409 | ContextChanged / Conflict | Recarregar e revisar configuração |
| 409 | SourceNotFound / AmbiguousSource | Revisar origens da versão selecionada |
| 409 | SourceOverlap | Remover agregado ou descendente sobreposto |
| 409 | AmbiguousReference / InvalidHierarchy | Revisar estrutura/referências VP6 |
| 502/503/504 | códigos Vp6 existentes | Tratar falha externa, sem trocar a origem |

A sobreposição é verificada na leitura financeira, inclusive para De/Para já
salvo. O cadastro continua aceitando suas origens atuais. São detectados filhos
aninhados, relações `grupo_id`/`subgrupo_id`, referências numéricas e agregados
com descendentes compartilhados, inclusive quando os destinos são diferentes.
Referências numéricas ambíguas não têm seu tipo adivinhado.

Exemplo de conflito:

```json
{
  "status": 409,
  "title": "Origens VP6 sobrepostas: (GRUPO, 1) e (CONTA, 2). Remova o vínculo do agregado ou de seus descendentes.",
  "code": "Vp6DreMappingSourceOverlap"
}
```

## Avisos de destino

Nos modos VP6, classificações mapeadas fora do catálogo fixo entram na seção
correspondente pelo ID do totalizador do plano, com código `CLASSIFICATION_{id}`.
Isso vale para receita bruta, deduções, despesas operacionais e outros resultados.
O nome da conta não determina a seção. Sem um totalizador compatível, o vínculo
continua gerando aviso.

Destinos indisponíveis ou não representados na DRE V2 não bloqueiam a consulta.
A resposta retorna a tabela normalmente e um array `warnings` com `code`,
`message` e `destinationClassificationId`. Os códigos são
`Vp6DreMappingDestinationChanged` e `Vp6DreMappingUnsupportedDestination`.
Somente os vínculos afetados são desconsiderados, sem alterar o De/Para salvo.
Mesmo se todos os vínculos forem desconsiderados, a tabela é retornada com
valores VP6 nulos. O frontend deve exibir esses avisos e orientar a revisão em
Verificar integração, mantendo a tabela visível. Sem pendências, `warnings` é `[]`.

## Homologação

Testes automatizados usam cliente simulado e EF InMemory, sem rede ou banco real.
Comparar com a VP6 real os nomes dos campos, sinais de despesas/depreciação,
meses nulos versus zero, filtros de versão/filiais e totais dos três modos.
A implementação desta etapa é de backend; a seleção visual de origem deve ser
conectada pelo frontend ao parâmetro `source`.
