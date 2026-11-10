# Estrutura DRE VP6

`GET /api/accountplans/{accountPlanId}/integrations/vp6/dre/structure`

Autenticação MRP obrigatória. Parâmetros opcionais: `integrationId`, `versao=1`,
`visao=contabil`, `incluirContas=false`, `data_inicio` e `data_fim` (yyyy-MM-dd). As datas devem ser informadas juntas e em ordem crescente. IDs e versão devem ser positivos.

Exemplo: `GET /api/accountplans/123/integrations/vp6/dre/structure?integrationId=123&versao=1&visao=contabil&incluirContas=true`

```json
{
  "accountPlanId": 123,
  "integrationId": 123,
  "versao": 1,
  "visao": "contabil",
  "incluirContas": true,
  "groups": [{
    "type": "GRUPO", "id": 9, "name": "VENDAS", "code": null,
    "parentId": null, "parentType": null, "position": 1, "format": null,
    "children": [], "referenceIds": []
  }],
  "calculatedNodes": [],
  "otherNodes": []
}
```

## Resolução e permissões

O modelo atual possui **um vínculo por plano**, com PK `AccountPlanId`; não existe
um ID independente de integração nem uma coleção de vínculos por entidade.
Por isso `integrationId`, quando fornecido, deve ser igual ao ID do plano.
A unicidade é garantida pelo banco. Não se procura a primeira empresa ou filial,
nem se herda silenciosamente a integração de planos pais ou filhos.

O serviço reutiliza `AccountPlanVp6IntegrationRepository.GetAccessAsync`, que
valida o plano, entidades não excluídas e permissões descendentes de grupo para
empresa e subempresa. Permissão de uma filial não autoriza seu pai ou irmã.
Plano ausente ou inacessível retorna 404, conforme o padrão existente.

Sem vínculo: 409 `AccountPlanVp6NotConfigured`; desabilitado: 409
`AccountPlanVp6Disabled`; seleção incompatível: 400 `AccountPlanVp6IntegrationMismatch`.
Schema ausente/inválido: 400 `AccountPlanVp6InvalidSchema`.
Erros externos reutilizam `Vp6Problems`: autenticação/resposta inválida 502,
indisponibilidade 503, timeout 504. Árvore vazia válida retorna 200.

## Consulta e helper

Reutiliza `IVp6Client.GetDreAsync`, autenticação, transporte e `x-tenant-domain`.
Datas são omitidas quando não informadas; quando fornecidas, são repassadas à VP6. Consultas financeiras existentes
continuam enviando seu período. Todas as filiais vinculadas são enviadas em uma única chamada, repetindo o parâmetro `filial` (ex.: `filial=4&filial=1&filial=3`). Sem filiais, consulta o tenant sem inventar contexto adicional.

`Vp6DreStructureHelper` percorre os objetos recursivamente, preservando ordem,
IDs opcionais, tipos, código, posição, formato e parentesco. Não usa dicionários
por ID ou código. Campos financeiros nunca entram no DTO. Referências numéricas
de linhas calculadas ficam em `referenceIds`, sem inferir o tipo do destino.
Tipos adicionais ficam preservados; raízes calculadas usam `calculatedNodes`,
outras raízes usam `otherNodes`. Filhos permanecem na posição original da árvore.
Estruturas malformadas são rejeitadas; profundidade máxima defensiva: 64 níveis.

## Limitações

- O modelo não permite múltiplas configurações por plano. Esse cenário exige
  evolução explícita do modelo e não é simulado com IDs externos.
- A VP6 recebe todas as filiais vinculadas na mesma consulta. O MRP não realiza união de árvores nem cálculos de consolidação; retorna a estrutura fornecida pela VP6.
- Não há cache de consultas DRE existente; esta implementação consulta a origem
  a cada chamada e não introduz cache. Assim, alterações no vínculo têm efeito
  imediato e não há compartilhamento de entradas entre integrações.
- Contratos derivados do cliente e documentação já presentes e do exemplo
  fornecido. Não foi realizada chamada real à VP6; validar com payload real antes
  de produção, especialmente as referências numéricas dos elementos calculados.
- Sem alterações de banco, frontend, De/Para, importação ou sincronização.

## Validação

Testes sem rede em `AccountPlanVp6IntegrationTests`, `Vp6DreStructureTests` e
`Vp6ClientTests`: defaults, seleção, parâmetros, tenant/filial, autorização,
erros de configuração, múltiplas filiais, árvore recursiva, IDs repetidos entre
tipos, códigos duplicados, ordem, IDs ausentes, referências, remoção de valores,
respostas vazias e inválidas. As regras hierárquicas também possuem testes
preexistentes no repositório de integração.


## Diagnóstico de 404 externo

Comparar tenant, versão e período com a chamada que funciona no Postman. Não substituir automaticamente a versão solicitada. Exemplo confirmado pelo usuário: versão 2, período de 2026-01-01 a 2026-12-01. O parâmetro externo incluir_contas usa 1/0, conforme esse exemplo; no MRP continua sendo um booleano true/false.

Consulta equivalente: GET /api/accountplans/16025/integrations/vp6/dre/structure?versao=2&visao=contabil&incluirContas=true&data_inicio=2026-01-01&data_fim=2026-12-01
