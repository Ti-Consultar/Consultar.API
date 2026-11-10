# Parametrização VP6 por accountPlanId

A integração é identificada pelo **AccountPlanId** nos três níveis do MRP. O backend consulta AccountPlans para resolver GroupId, CompanyId e SubCompanyId; o frontend não precisa enviar esses IDs. A configuração é própria do plano e não é herdada de outra configuração VP6.

| Registro em AccountPlans | Escopo |
| --- | --- |
| GroupId, CompanyId=null, SubCompanyId=null | Grupo |
| GroupId, CompanyId, SubCompanyId=null | Empresa |
| GroupId, CompanyId, SubCompanyId | Filial/subempresa |

Não basta renomear companyId no frontend: envie o ID real de AccountPlans correspondente ao escopo selecionado. O mesmo número em Companies e AccountPlans pode representar entidades diferentes.

## Persistência e DI

`dbo.AccountPlanVp6Integration`: AccountPlanId (PK/FK para AccountPlans.Id), SchemaName (nvarchar(max), obrigatório), BranchIds (nvarchar(max), lista JSON obrigatória, podendo ser vazia), Enabled, CreatedAt/UpdatedAt (datetimeoffset(7), UTC) e UpdatedByUserId (FK para Users). Uma configuração por plano; vários planos podem compartilhar um schema. FKs usam ON DELETE NO ACTION. Exclusão lógica do grupo/empresa/filial impede o acesso sem apagar a configuração. Exclusão física do plano exige tratar a configuração explicitamente.

O perfil de credenciais e os tokens continuam exclusivamente no backend. Auditoria vem do relógio do servidor e do principal JWT MRP; não é aceita no payload. PUT sem alteração funcional preserva a auditoria.

O host MRP registra `AddAccountPlanVp6Integration`, que inclui cliente HTTP/autenticação, repositório e serviço de parametrização. Esses registros não ficam na configuração compartilhada com ConsultarAuth.API. A controller de produção independe da controller de diagnóstico restrita a Development.

## Autorização

Todas as rotas exigem JWT MRP. O usuário vem da claim userId (fallback NameIdentifier). A autorização usa CompanyUsers, com a mesma hierarquia descendente dos relatórios financeiros:

- Vínculo de grupo (CompanyId e SubCompanyId nulos) permite acesso aos planos desse grupo e seus descendentes.
- Vínculo de empresa sem SubCompanyId permite acesso ao plano da empresa e às suas filiais.
- Vínculo de filial permite acesso somente ao plano dessa filial.
- Um vínculo em filho não concede acesso ao pai, a irmãos ou a outro grupo.
- GET da configuração aceita visualização. Listar organizações, testar e salvar exigem PermissionId=1 em um vínculo aplicável, além das roles usadas no cadastro: Gestor, Admin, Consultor ou Desenvolvedor.
- Grupo, empresa e filial precisam existir, estar ativos e ter uma hierarquia consistente com o plano. Plano inexistente/inativo ou sem acesso retorna o mesmo 404. Acesso com visualização mas sem edição retorna 403.

A autorização é feita antes da leitura da configuração ou de chamadas externas e é repetida dentro da transação de escrita. Não existe bypass baseado somente em role global.

## Endpoints

Prefixo: `/api/accountplans/{accountPlanId}/integrations/vp6`.
As rotas anteriores `/api/company/{companyId}/integrations/vp6` foram substituídas; não há interpretação silenciosa de companyId como accountPlanId.

| Método | Sufixo | Resultado |
| --- | --- | --- |
| GET | vazio | Configuração persistida, sem consulta externa |
| GET | `/organizations` | Array de `{ schemaName, name }` da VP6 |
| POST | `/test` | Valida uma seleção sem salvar |
| PUT | vazio | Cria/atualiza e retorna configuração com auditoria |

### GET sem configuração (200)

```json
{
  "accountPlanId": 123,
  "configured": false,
  "branchIds": [],
  "complete": false,
  "schemaName": null,
  "enabled": false,
  "createdAt": null,
  "updatedAt": null,
  "updatedByUserId": null
}
```

Não cria registro. `configured=true, enabled=false` significa vínculo existente, desabilitado.

### POST test

```json
{ "schemaName": "empresa_exemplo" }
```

Sucesso (200):

```json
{
  "success": true,
  "schemaName": "empresa_exemplo",
  "organizationName": "Empresa Exemplo",
  "versionsCount": 3,
  "message": "Conexão realizada.",
  "checkedAt": "2026-11-03T20:00:00+00:00"
}
```

Consulta organizações, confirma o schema por identidade exata e consulta versões no tenant. Zero versões é sucesso com `Conexão realizada, mas nenhuma versão disponível.` Não grava nem altera configuração ou auditoria.

### PUT

```json
{ "schemaName": "empresa_exemplo", "branchIds": [4, 5], "enabled": true }
```

Sucesso (200), também usado pelo GET configurado:

```json
{
  "accountPlanId": 123,
  "configured": true,
  "branchIds": [4, 5],
  "complete": true,
  "schemaName": "empresa_exemplo",
  "enabled": true,
  "createdAt": "2026-11-03T20:00:00+00:00",
  "updatedAt": "2026-11-03T20:00:00+00:00",
  "updatedByUserId": 7
}
```

Schema e enabled são obrigatórios; branchId é exigido para criar ou completar vínculos (ver regras de registros legados abaixo). Remove espaços externos, preserva caixa e usa a identidade canônica retornada pela VP6. Não deduz vínculos por nome. Controles internos são rejeitados por segurança do header tenant.

| Operação | Consulta organizações e versões? |
| --- | --- |
| Criar, habilitado ou desabilitado | Sim |
| Alterar schema ou filial, habilitado ou desabilitado | Sim |
| Reativar no mesmo schema | Sim |
| Desabilitar mantendo schema e filial | Não |
| Salvar sem alteração funcional | Não |

O teste anterior no frontend não substitui essas validações. Falha externa preserva integralmente a configuração anterior. Desabilitar preserva o schema e funciona durante indisponibilidade da VP6.

## Concorrência e erros

HTTP é executado antes de abrir a transação. O repositório usa SERIALIZABLE no SQL Server, revalida acesso e compara o estado relido à configuração inicial (schema, enabled e auditoria). Mudança durante a operação retorna 409; resultado já igual ao PUT é idempotente. PK protege criações concorrentes. Deadlocks e colisões de unicidade retornam 409 sem retry cego. Não há ETag: uma tela antiga antes do início do PUT não é detectada como tal.

Erros retornam ProblemDetails com code estável:

| HTTP | Code |
| --- | --- |
| 400 | AccountPlanVp6InvalidSchema / AccountPlanVp6InvalidRequest |
| 401 | Unauthenticated (sessão MRP) |
| 403 | AccountPlanVp6Forbidden |
| 404 | AccountPlanVp6NotFound |
| 409 | AccountPlanVp6Conflict |
| 422 | AccountPlanVp6SchemaNotListed |
| 502 | Vp6Authentication / Vp6Authorization / Vp6InvalidResponse / Vp6RequestRejected |
| 503 | Vp6Configuration / Vp6Unavailable |
| 504 | Vp6Timeout |
| 500 | AccountPlanVp6InternalError |

Também podem existir vp6Error, vp6StatusCode e vp6TransportError. Erros VP6 nunca viram 401/403 da sessão MRP. Middleware JWT/roles pode retornar 401/403 sem corpo; binding automático usa ValidationProblemDetails (`errors`). Não retornam tokens, credenciais, bodies externos ou stack traces. CancellationToken chega às chamadas HTTP e de banco.

## Atualização do banco

Objeto autoritativo: `Database/dbo/Tables/AccountPlanVp6Integration.sql`, incluído no Database.sqlproj e mapeado em CoreServiceDbContext. Não há migrations EF nem atualização automática no startup.

Para a atualização desta entrega, use **Database/Scripts/UpgradeVp6IntegrationToAccountPlan.sql**, após revisão e primeiro em homologação. Suspenda os escritores da versão antiga durante o upgrade; não rode as duas versões simultaneamente. O script:

1. Cria AccountPlanVp6Integration se ainda não existir.
2. Se a tabela antiga CompanyVp6Integration existir, procura um único plano de nível empresa por CompanyId e GroupId, com SubCompanyId nulo.
3. Copia schema, enabled e auditoria sem modificar valores.
4. Interrompe e desfaz a transação se faltar plano, houver mais de um candidato ou o destino já tiver valores diferentes. Não escolhe o primeiro plano nem usa um plano de grupo/filial como substituto.
5. Preserva a tabela antiga. Ela deixa de ser usada pela nova API e só deve ser removida posteriormente, após conferência e decisão explícita.

O script pode ser repetido se os dados de destino continuarem iguais aos antigos; não sobrescreve mudanças feitas na nova configuração. Sem tabela antiga, apenas cria a nova tabela. Se não houver plano de empresa único para um vínculo antigo, é necessária decisão explícita de mapeamento antes da migração.

Atualize o schema antes de publicar a API e adapte as chamadas do frontend às novas rotas e ao campo accountPlanId. Mantenha as tabelas legadas ao revisar um plano de publicação DACPAC; não aceite remoções automáticas não planejadas. Nenhum script foi executado em banco real nesta entrega.

## Validação

Build .NET aprovado. Suíte xUnit executada pelo runner instalado em processo único, com 193 testes aprovados. Inclui casos de grupo/empresa/filial, configurações independentes, herança de permissão descendente, bloqueio de pais/irmãos, hierarquia inconsistente, exclusão lógica, operações offline, auditoria, cancelamento, conflitos e registro de DI.

A tabela nova e suas dependências reais (AccountPlans, Users, Groups, Companies, SubCompanies e BusinessEntity) compilaram em projeto SSDT temporário. O DACPAC reduzido serve somente para validação, não para publicação do banco completo.

O script de atualização e seu lote SQL dinâmico interno passaram pela análise sintática do ScriptDom instalado com SSDT. Isso não substitui a execução em homologação nem verifica os mapeamentos existentes no banco de destino.

Persistem os bloqueios já identificados no build SQL completo: BalanceteData.sql (SQL71006) e referências em Interaction.sql (SQL71501). LocalDB não pôde ser acessado no ambiente; locks, FKs e migração de dados não foram exercitados contra SQL Server real. EF InMemory não valida isolamento relacional: os testes de concorrência simulam mudanças entre leitura e escrita.

Não inclui UI, vínculo entre filiais VP6 e MRP, De/Para, seleção de versão na DRE ou importação de orçamento. Identificar um plano de nível filial não implementa o vínculo de filiais externas.

## Consulta paginada de filiais VP6

`GET /api/accountplans/{accountPlanId}/integrations/vp6/branches?page=1&page_size=1000`

Exige sessão MRP, role Gestor/Admin/Consultor/Desenvolvedor e permissão de edição do escopo do plano. Sem schemaName na query, usa o schema salvo para esse accountPlanId; com schemaName, permite consultar a seleção antes de salvar. Permite consultar uma configuração desabilitada para conferência na parametrização; não altera a configuração; o vínculo da filial é persistido apenas no PUT.

`page` e `page_size` são inteiros positivos, com defaults 1 e 1000. Cada chamada retorna apenas uma página; para continuar, o frontend incrementa `page` e chama novamente o endpoint MRP, mantendo `page_size`. `next` e `previous` preservam os metadados da VP6 (links relativos ou absolutos validados contra a origem e o endpoint permitido); o frontend não deve chamar a VP6 diretamente.

Exemplo de resposta (dados ilustrativos):

```json
{
  "count": 1,
  "next": null,
  "previous": null,
  "total_pages": 1,
  "results": [
    {
      "id": 4,
      "nome": "FILIAL: 2 - EMPRESA EXEMPLO",
      "codigo": "2",
      "marca": "JEEP",
      "nome_dealernet": "EMPRESA EXEMPLO",
      "ativo_integracao": true,
      "label": "2 - FILIAL: 2 - EMPRESA EXEMPLO"
    }
  ]
}
```

Erros específicos: `409 / AccountPlanVp6NotConfigured` quando não há configuração salva; `400 / AccountPlanVp6InvalidPagination` para valores não positivos. Valores não inteiros seguem a validação padrão de model binding da API. Os erros externos usam o tratamento VP6 existente, sem expor tokens ou credenciais. Cancelamento é propagado até o transporte HTTP.

O cliente interno mantém `GetBranchesAsync` para percorrer todas as páginas e adiciona `GetBranchesPageAsync(schema, page, pageSize, cancellationToken)` para obter uma única página. Os campos de filial `nome_dealernet` e `ativo_integracao` são serializados explicitamente em snake_case, inclusive na consulta de diagnóstico existente.

## Vínculo das filiais VP6

O vínculo é accountPlanId → schemaName + branchIds. Cada ID é externo ao MRP e validado dentro do schema selecionado.

PUT /api/accountplans/{accountPlanId}/integrations/vp6:

```json
{ "schemaName": "empresa_exemplo", "branchIds": [4, 5], "enabled": true }
```

branchIds é opcional: omissão, null e [] salvam o vínculo sem filiais. O PUT substitui a lista inteira, portanto esses valores também removem a seleção anterior. IDs repetidos são deduplicados e a lista é ordenada. GET e PUT retornam branchIds como uma lista (vazia quando não há seleção), substituindo branchId. Os consumidores devem atualizar o contrato. configured e complete indicam a existência da configuração, inclusive sem filiais.

Criar, mudar schema, mudar a lista ou reativar valida organizações e versões. Quando há filiais selecionadas, todos os IDs são validados na lista completa do VP6; qualquer ID ausente rejeita toda a alteração com 422 / AccountPlanVp6BranchNotListed. Sem filiais, a consulta de filiais não é necessária. Desabilitar sem alterar schema/lista ou repetir a configuração funciona sem consultar o VP6. Concorrência e auditoria consideram a lista.

A consulta prévia continua disponível:
GET /api/accountplans/{accountPlanId}/integrations/vp6/branches?schemaName=empresa_exemplo&page=1&page_size=1000

### Publicação do banco

Executar Database/Scripts/AddVp6BranchIds.sql antes da nova API, interrompendo escritas durante a atualização. O script cria BranchIds NVARCHAR(MAX) com uma lista JSON, converte cada BranchId existente para uma lista com um item e mantém vínculos sem filial como []. É transacional e pode ser reexecutado. A coluna antiga é mantida para limpeza posterior e deixa de ser usada pela API. Não retornar à API antiga após novos vínculos com múltiplas filiais.

A definição autoritativa do projeto SQL também foi atualizada. Para preservar os dados antigos, executar o script antes de publicar o DACPAC e revisar o plano de publicação para a remoção da coluna antiga. O script está incluído como None e não é executado automaticamente. Nenhum banco remoto foi alterado.
