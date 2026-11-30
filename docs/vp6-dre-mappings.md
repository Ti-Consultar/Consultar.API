# De/Para VP6 → MRP

Esta etapa persiste associações. Não importa valores, não calcula a DRE, não
altera suas tabelas nem implementa frontend. Todas as rotas exigem JWT MRP.

## Preparação do banco

Executar `Database/Scripts/AddVp6DreMapping.sql` no banco do ambiente **antes** de
publicar a API. O script é transacional, pode ser repetido e cria apenas
`dbo.Vp6DreMapping` e `dbo.Vp6DreMappingItem`. Requer a tabela de integração
existente e a atualização `AddVp6BranchIds.sql`. Não é executado no startup.
As definições também estão incluídas no projeto SQL. Não executar o script e
um publish SQL concorrentes. Não há dados de demonstração inseridos.

## Modelo e regras

- Um conjunto por integração canônica (hoje a chave da integração é AccountPlanId).
- `Vp6DreMapping`: revisão GUID, hash do contexto tenant/filiais, versão e visão
  usadas na validação, data UTC e usuário da última gravação.
- `Vp6DreMappingItem`: origem por tipo + ID original VP6, destino por ID da
  classificação persistida MRP. Nome e código VP6 são snapshots informativos,
  obtidos do servidor externo, nunca chaves de associação.
- Várias origens podem apontar para o mesmo destino. Há índice único para
  plano + tipo + ID de origem; não há unicidade no destino.
- São aceitas origens `CONTA`, `GRUPO`, `SUBGRUPO`, `AGREGADOR` e `INDICADOR`,
  com ID positivo e combinação tipo + ID presente uma única vez na estrutura
  consultada. Grupos e calculados podem ter filhos e referências e podem ser
  vinculados junto com seus descendentes. Contas devem ser analíticas, sem filhos
  nem referências. Linhas sem ID não são aceitas. Não há rateio.
- Destino precisa ser uma `AccountPlanClassification` do plano e de tipo DRE (3).
  Totalizadores, percentuais e códigos visuais do catálogo não são destinos.
  O ID da classificação de depreciação é selecionado uma única vez; o ajuste
  visual do EBITDA não é uma classificação adicional.
- O De/Para se aplica ao conjunto de filiais vinculado. Não há regras distintas
  por filial dentro desse conjunto nem combinação de tenants.
- Há um conjunto atual, não um conjunto independente por versão/visão. Alterar
  versão/visão no PUT revalida e substitui o conjunto atual. Não se presume que
  IDs se mantenham entre versões. Datas servem apenas à consulta de validação;
  não são vigência do De/Para e não são persistidas.
- Edição exige role Gestor/Admin/Consultor/Desenvolvedor **e** permissão Edit no
  escopo organizacional. Leitura aceita View. Herança grupo → empresa → filial
  usa `AccountPlanAccessRepository`; escopos não autorizados retornam 404.
- Persistência usa transação serializable no SQL Server e revisão otimista.
  Permissões, contexto, revisão e destinos são novamente conferidos depois da
  chamada HTTP, dentro da transação. Não há chamada HTTP durante a transação.

## Rotas

Prefixo: `/api/accountplans/{accountPlanId}/integrations/vp6/dre`

| Método | Rota relativa | Uso |
|---|---|---|
| GET | `/structure?versao=2&incluirContas=true&data_inicio=2026-01-01&data_fim=2026-12-01` | Estrutura VP6 existente; usa todas as filiais vinculadas |
| GET | `/mappings/destinations` | Classificações DRE reais do plano; não depende do catálogo V2 nem exige VP6 configurada |
| GET | `/mappings` | Estado salvo, revisão e chave atual de contexto; não chama a VP6 |
| POST | `/mappings/validate` | Valida o formulário sem gravar |
| PUT | `/mappings` | Substitui o conjunto completo, validando novamente |

Não há DELETE separado: excluir vínculos significa omiti-los no próximo PUT.
Para limpar todos, enviar `items: []`. A revisão e a auditoria permanecem.
O PUT não é patch: nunca enviar somente a página ou as linhas filtradas da tela.
Itens recebem novos IDs em cada salvamento; use tipo + ID VP6 como chave da UI.

### Leitura inicial

`GET /api/accountplans/16025/integrations/vp6/dre/mappings`

```json
{
  "accountPlanId": 16025,
  "contextKey": "<hash retornado pelo servidor>",
  "contextChanged": false,
  "integrationEnabled": true,
  "revision": null,
  "versao": null,
  "visao": null,
  "updatedAt": null,
  "updatedByUserId": null,
  "items": []
}
```

Quando houver vínculos, cada item retorna `id`, `sourceType`, `sourceId`,
`sourceName`, `sourceCode`, `destinationClassificationId`, `destinationName` e
`destinationAvailable`. Um destino que deixou de ser DRE ou saiu do plano é
marcado indisponível, sem revelar o nome do destino fora do escopo.

`contextChanged=true` significa que tenant ou filiais diferem do contexto no
qual o conjunto foi salvo. A tela deve sinalizar isso e recarregar as origens;
nunca tratar os vínculos antigos como válidos automaticamente. A chave atual
é enviada ao validar/salvar, com seleção revisada pelo usuário. Reordenação
ou duplicação de IDs de filiais não altera a identidade do contexto.

### Destinos

`GET /api/accountplans/16025/integrations/vp6/dre/mappings/destinations`

```json
[
  { "id": 801, "name": "Vendas de Mercadorias", "displayOrder": 10,
    "totalizerId": 100, "totalizerName": "Receita Operacional Bruta" }
]
```

IDs ilustrativos. Nomes personalizados são aceitos; não há correspondência
obrigatória com `DreRowCatalog`. Totalizador serve apenas para agrupar destinos
na tela. Este endpoint resolve a necessidade do De/Para sem alterar a rota de
estrutura visual da DRE V2 ou as tabelas da DRE.

### Validar e salvar

POST `/mappings/validate` e PUT `/mappings` recebem o mesmo corpo:

```json
{
  "expectedRevision": null,
  "contextKey": "<copiar do GET /mappings>",
  "versao": 2,
  "visao": "contabil",
  "dataInicio": "2026-01-01",
  "dataFim": "2026-12-01",
  "items": [
    { "sourceType": "CONTA", "sourceId": 252, "destinationClassificationId": 801 },
    { "sourceType": "CONTA", "sourceId": 253, "destinationClassificationId": 801 }
  ]
}
```

Os IDs são ilustrativos. `expectedRevision=null` é aceito somente na primeira
gravação. Depois, copiar a revisão GUID do último GET/PUT. Nunca gerar revisões
no frontend. ContextKey não é autorização nem credencial; é um controle de
contexto. Alterações entre carregar e salvar produzem 409.

Defaults: `versao=1`, `visao=contabil`. As datas são opcionais, mas devem ser
informadas juntas e em ordem crescente. Usar a versão/período que funciona na
VP6 do tenant, em vez de assumir que a versão 1 existe. A validação força
`incluir_contas=1`; filiais vêm do vínculo, não do corpo do formulário.

Resposta POST (200):

```json
{
  "valid": false,
  "issues": [
    { "code": "DuplicateSource", "message": "Uma origem só pode ter um destino.", "itemIndex": 1 }
  ]
}
```

`itemIndex` é base zero na lista enviada. POST com seleção válida retorna
`valid: true, issues: []`. Não cria revisão, não reserva seleção e não garante
que uma futura gravação terá sucesso: o PUT sempre revalida.
Seleção inválida no PUT retorna 422 ProblemDetails com `issues` no mesmo formato;
nenhum vínculo é salvo parcialmente. Sucesso retorna 200 com o mesmo contrato do
GET, nova revisão e snapshots das origens. Enviar lista vazia não exige HTTP VP6,
mas mantém as verificações de permissão, integração habilitada e concorrência.

## Fluxo sugerido de tela

1. Abrir a aba De/Para no plano selecionado. Carregar configuração VP6, GET
   mappings e GET destinations. Sem integração, mostrar ação de configuração;
   desabilitada, permitir consultar o salvo, mantendo edição bloqueada.
2. Selecionar versão/visão/período e consultar `/structure` com contas incluídas.
   Renderizar grupos, subgrupos, calculados e contas analíticas como origens selecionáveis.
3. Associar uma ou várias origens selecionadas a um destino. Mostrar as origens
   agrupadas por destino e permitir remover ou trocar o destino localmente.
4. Cruzar tipo + ID entre estrutura atual e itens salvos. Sinalizar conta ausente,
   destino indisponível e contexto alterado. Não apagar essas pendências silenciosamente.
5. POST validate para revisão dos erros. O frontend pode mostrar contagens locais
   de mapeadas/pendentes; não considerar cobertura parcial como erro obrigatório.
6. Salvar a seleção completa via PUT. Após sucesso, atualizar revisão e estado
   local com a resposta. Em 409, preservar alterações locais e oferecer recarga/
   revisão; nunca repetir automaticamente com revisão nova.
7. Cancelar descarta apenas alterações locais; não há gravação automática.

## Erros

Prefixo de código de domínio: `Vp6DreMapping`.

| HTTP | Sufixo/código | Tratamento |
|---|---|---|
| 400 | InvalidRequest | Parâmetros inválidos ou mais de 10000 vínculos |
| 401 | Unauthenticated | Sessão MRP inválida |
| 403 | Forbidden | Sem permissão de edição (ou role recusada pelo middleware) |
| 404 | NotFound | Plano inexistente/inacessível |
| 409 | NotConfigured / Disabled | Revisar configuração VP6 |
| 409 | ContextChanged | Recarregar tenant/filiais e origens |
| 409 | Conflict | Revisão desatualizada/conflito de persistência |
| 409 | DestinationChanged | Destino alterado durante a validação |
| 422 | ValidationFailed | Revisar `issues` por item |
| 502/503/504 | códigos VP6 existentes | Erro externo; seleção não persistida |

Issues incluem InvalidSource, DuplicateSource, InvalidDestination, SourceNotFound,
AmbiguousSource, NonLeafSource e InvalidSourceMetadata. Os erros não expõem
credenciais, payload financeiro nem nomes de entidades fora do plano autorizado.

## Limites desta etapa

Sem importação, rateio, inversão de sinal, regras de bônus, ajuste para fechar
totais, sincronização ou histórico de revisões. Auditoria é da última gravação.
Cobertura parcial é permitida. Nomes/códigos duplicados entre contas são aceitos
quando os IDs são distintos. Não existe validade automática permanente: origens
são revalidadas no POST/PUT; GET lê snapshots sem fazer chamada externa.

Testes usam EF InMemory e cliente VP6 simulado, sem rede. Verificam múltiplas
origens no mesmo destino, criação/edição/limpeza, validação sem gravação,
destinos de outro plano, tipos inválidos, permissões, mudança durante HTTP,
revisão obsoleta, contexto alterado, indisponibilidade e metadados SQL Server.
A execução do DDL e a concorrência entre processos devem ser validadas no
SQL Server do ambiente de homologação; o script não foi aplicado a banco real.
