# Parametrização VP6 por accountPlanId

A integração é identificada pelo **AccountPlanId** nos três níveis do MRP. O backend consulta AccountPlans para resolver GroupId, CompanyId e SubCompanyId; o frontend não precisa enviar esses IDs. A configuração é própria do plano e não é herdada de outra configuração VP6.

| Registro em AccountPlans | Escopo |
| --- | --- |
| GroupId, CompanyId=null, SubCompanyId=null | Grupo |
| GroupId, CompanyId, SubCompanyId=null | Empresa |
| GroupId, CompanyId, SubCompanyId | Filial/subempresa |

Não basta renomear companyId no frontend: envie o ID real de AccountPlans correspondente ao escopo selecionado. O mesmo número em Companies e AccountPlans pode representar entidades diferentes.

## Persistência e DI

`dbo.AccountPlanVp6Integration`: AccountPlanId (PK/FK para AccountPlans.Id), SchemaName (nvarchar(max), obrigatório), BranchId (bigint, nullable para registros legados), Enabled, CreatedAt/UpdatedAt (datetimeoffset(7), UTC) e UpdatedByUserId (FK para Users). Uma configuração por plano; vários planos podem compartilhar um schema. FKs usam ON DELETE NO ACTION. Exclusão lógica do grupo/empresa/filial impede o acesso sem apagar a configuração. Exclusão física do plano exige tratar a configuração explicitamente.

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
  "branchId": null,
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
{ "schemaName": "empresa_exemplo", "branchId": 4, "enabled": true }
```

Sucesso (200), também usado pelo GET configurado:

```json
{
  "accountPlanId": 123,
  "configured": true,
  "branchId": 4,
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

## Vínculo da filial VP6 (contrato atualizado)

O vínculo persistido é `accountPlanId → schemaName + branchId`. `branchId` é o ID externo da filial VP6, não o código nem o SubCompanyId do MRP. Não é globalmente único nem uma FK para tabelas locais; é validado dentro do schema selecionado. Não há importação de orçamento nesta entrega.

PUT `/api/accountplans/{accountPlanId}/integrations/vp6`:

```json
{ "schemaName": "empresa_exemplo", "branchId": 4, "enabled": true }
```

GET e PUT retornam os campos anteriores acrescidos de `branchId` (número ou null) e `complete` (booleano). `configured` continua indicando existência do registro; `complete` indica que esse registro tem filial selecionada, não uma garantia de disponibilidade atual da VP6. Novos vínculos exigem filial mesmo quando desabilitados. O PUT é uma representação completa: enviar sempre branchId; omiti-lo não preserva silenciosamente uma filial existente.

Criar, mudar schema, mudar filial ou reativar valida organizações, acesso às versões e a presença do ID na lista completa/paginada de filiais daquele schema. Chamadas externas precedem a transação. Uma falha mantém todos os campos anteriores; a verificação de concorrência inclui BranchId. Desabilitar preservando schema e filial ou repetir a mesma configuração não consulta a VP6.

Configurações antigas permanecem com BranchId=null e complete=false, sem backfill ou escolha automática. Podem ser salvas sem mudanças ou desabilitadas sem filial; para trocar schema ou reativar, é necessário selecionar uma filial. Uma filial já preenchida não pode ser apagada por omissão/null.

Para selecionar uma filial ANTES de salvar:

`GET /api/accountplans/{accountPlanId}/integrations/vp6/branches?schemaName=empresa_exemplo&page=1&page_size=1000`

O parâmetro opcional schemaName é validado contra as organizações acessíveis ao perfil VP6 após autorização de edição do plano. A consulta não persiste dados. Sem o parâmetro, mantém-se a consulta ao schema salvo. O envelope continua count/next/previous/total_pages/results. Ao trocar o schema na modal, limpar a filial anterior. O teste de conexão existente continua testando o schema; a validação da filial é feita novamente no PUT.

Erros adicionais: `400 / AccountPlanVp6BranchRequired` e `422 / AccountPlanVp6BranchNotListed`. Os demais códigos e regras de autorização permanecem.

### Publicação do banco

A definição autoritativa em Database/dbo/Tables/AccountPlanVp6Integration.sql inclui BranchId BIGINT NULL. Publicar a alteração revisada via projeto SQL/DACPAC antes da API. Como alternativa aditiva para uma tabela existente, revisar e executar Database/Scripts/AddVp6BranchId.sql pelo processo da equipe. O script está incluído como None no projeto, não é executado no startup nem automaticamente no publish. O script de upgrade de CompanyId para AccountPlanId também inclui a coluna na criação de novas tabelas. Para tabelas já existentes, aplicar a alteração adicional. Nenhum banco remoto foi alterado; não há migration EF.
