# Cliente VP6 e autenticação

Implementação em `2 - Application/1-Services/Integrations/Vp6`, registrada somente no host MRP por `AddVp6` em `ConsultarMRP.API/Program.cs`. Usa .NET 8, `IHttpClientFactory`, `System.Text.Json`, `ILogger` e a infraestrutura xUnit existente; não adiciona pacotes.

## Configuração

Configuração não secreta (exemplo, incorporar à configuração do ambiente):

```json
{
  "Vp6": {
    "BaseUrl": "https://consultar.vp6.com.br/api/",
    "TimeoutSeconds": 30,
    "RenewalMarginSeconds": 60,
    "FailureBackoffSeconds": 15
  }
}
```

URL deve ser HTTPS, terminar em `/` e incluir o prefixo da API. Não pode conter credenciais, query ou fragmento. Os caminhos relativos preservam `/api/`. Timeout e backoff devem ser positivos; margem não negativa. A validação é feita no uso, sem derrubar o host na inicialização.

Credenciais: definir `Vp6__Email` e `Vp6__Password` nas variáveis de ambiente/App Service (ou referências ao secret store já utilizado pelo ambiente). Em desenvolvimento, o projeto da API já possui UserSecretsId:

```powershell
dotnet user-secrets set 'Vp6:Email' 'usuario@example.test' --project ConsultarMRP.API
dotnet user-secrets set 'Vp6:Password' '<senha-configurada-localmente>' --project ConsultarMRP.API
```

Os valores acima são placeholders. Não guardar valores reais em arquivos versionados nem compartilhar saída do secret store. Alterações de credenciais/configuração deste perfil exigem reinício do processo.

## Consumo

Injetar `IVp6Client` no construtor do serviço consumidor e propagar o CancellationToken recebido:

```csharp
using _2___Application._1_Services.Integrations.Vp6;

public sealed class ConsultaVp6Service(IVp6Client vp6)
{
    public Task<IReadOnlyList<Vp6Branch>> ConsultarFiliaisAsync(
        string schemaName, CancellationToken cancellationToken) =>
        vp6.GetBranchesAsync(schemaName, cancellationToken);
}
```

Métodos disponíveis: `GetOrganizationsAsync`, `GetVersionsAsync`, `GetBranchesAsync`, `GetCostCentersAsync`, `GetDreAsync`. Empresas não envia header tenant; os demais exigem schema explícito. O `public` do login nunca é usado implicitamente. O chamador é responsável pela autorização do usuário MRP para o schema consultado; esta etapa não cria vínculos ou endpoints públicos.

Filiais e centros de custo retornam todas as páginas. `next` aceita URL absoluta ou relativa apenas na mesma origem e no mesmo caminho do endpoint solicitado. Ciclos de URL são rejeitados. Redirects automáticos e cookies estão desabilitados no transporte, inclusive para login e refresh.

`Vp6DreQuery` recebe versão, datas (`DateOnly`), visão textual e inclusão de contas. Datas são enviadas em `yyyy-MM-dd`, `incluir_contas` em `1`/`0` e os demais booleanos em `true`/`false`, parâmetros codificados separadamente. A visão é passada sem enumeração inventada. `Filial` mantém o filtro unitário; `Filiais` aceita vários IDs, enviados como parâmetros repetidos (`filial=4&filial=1`). Os dois filtros não podem ser usados juntos. IDs devem ser positivos e duplicados são removidos. O endpoint estrutural envia todas as filiais vinculadas em uma única chamada. Centro de custo permanece unitário; a lista de valores aceitos por `visao` e o formato de múltiplos centros de custo continuam pendentes de confirmação.

Na resposta DRE, `Fields` preserva propriedades desconhecidas/dinâmicas como `JsonElement`, sem conversão para double. `GetFinancialValue("2026-01_plan")`/`GetFinancialValue("total_plan")` retornam `decimal?`; ausência e null permanecem null. `Children` preserva objetos e referências numéricas: verificar `ValueKind`, usar `Vp6DreLine.ReadChild` para objetos e `GetInt64()` para IDs. `Tipo` permanece texto para suportar GRUPO, SUBGRUPO, CONTA, AGREGADOR, NAO_MAPEADO e CONTA_INEXISTENTE.

## Sessão e falhas

- Um coordenador singleton mantém uma sessão do perfil configurado, compartilhada por todos os schemas. Cache e lock são **locais a cada instância/processo**. Não há Redis nem persistência; reiniciar exige novo login no próximo uso.
- O primeiro uso faz login multipart. `exp` é lido apenas para agendamento, sem validar assinatura. `expires_in` também é considerado; quando ambos existem, prevalece o prazo mais conservador. Sem expiração utilizável do access, a resposta é rejeitada. Refresh sem `exp` pode ser tentado, ficando a validação com a VP6.
- Antes das consultas, o coordenador verifica a margem configurada. Um `SemaphoreSlim` serializa login/refresh e o estado é reavaliado dentro do lock. Respostas de refresh sem rotação preservam o refresh anterior; com rotação, substituem-no.
- O serviço em segundo plano verifica sessões já iniciadas a cada segundo. Ele compartilha o coordenador, não inicia login sozinho, não sobrepõe ciclos e respeita o cancelamento de shutdown. Em falhas, o coordenador aplica cooldown configurável e o worker também aguarda antes de continuar.
- Refresh ausente/expirado ou rejeitado com 401 / 400 contendo código `token_not_valid` ou `invalid_token` leva a uma tentativa de login. Outros 400, 403, 5xx, timeout e falhas de rede não são interpretados como refresh inválido. Nenhum POST recebe retry genérico.
- Falha de renovação antecipada permite continuar com access ainda válido durante o backoff. Access expirado ou rejeitado em 401 não é reutilizado como fallback.
- Uma consulta com 401 solicita recuperação e repete no máximo uma vez com uma nova mensagem. Se outra consulta já atualizou o token rejeitado, usa o substituto. Segundo 401 retorna autenticação; 403 retorna autorização sem refresh.
- `Vp6Exception.Error` distingue Configuration, Authentication, Authorization, Timeout, Unavailable, InvalidResponse e RequestRejected. `StatusCode` está disponível quando aplicável. Cancelamento do chamador continua como OperationCanceledException. As exceções não retêm bodies nem inner exceptions de transporte potencialmente sensíveis.
- Headers variáveis são definidos exclusivamente por mensagem; loggers HTTP padrão foram removidos deste cliente. O worker registra somente a categoria de erro. Tokens não aparecem nos DTOs de consulta e não existe endpoint de exposição da sessão.

## Validação local

```powershell
dotnet build ConsultarMRP.Tests/ConsultarMRP.Tests.csproj --no-restore -m:1 -p:UseSharedCompilation=false
dotnet test ConsultarMRP.Tests/ConsultarMRP.Tests.csproj --no-build --no-restore
```

Os testes em `ConsultarMRP.Tests/Integrations/Vp6ClientTests.cs` usam HttpMessageHandler simulado e relógio controlado, sem credenciais reais, banco ou acesso à VP6. Incluem reutilização, expiração, rotação/preservação de refresh, concorrência, 401/403, headers, paginação segura, DRE decimal, cancelamento, cooldown e configuração/worker.

Validação em 03/11/2026: build do projeto de testes e suas referências aprovado, com avisos já existentes no repositório. O comando padrão `dotnet test` foi abortado porque o VSTest não conseguiu conectar ao processo testhost (tentativas com 90 s e 30 s). Como alternativa, a mesma assembly de testes foi executada pelo `Xunit.Runners.AssemblyRunner.WithoutAppDomain`, da distribuição xUnit já instalada, em um console temporário sem comunicação entre processos: **120 testes, zero falhas, zero ignorados**. O console auxiliar não é parte da solução nem adiciona dependências ao MRP.

O contrato implementado é o descrito na solicitação. Não foram encontrados arquivos VP6/Postman versionados no repositório; não houve validação ao vivo. Não inclui telas, migrations, vínculos, De/Para, importação de orçamento ou mudanças no cálculo/apresentação da DRE MRP.

## Controller de diagnóstico / Swagger

`Vp6DebugController` existe somente em `Development`: o feature provider remove sua descoberta, rotas e descrição Swagger nos demais ambientes. Exige JWT válido do **MRP**, sem restrição adicional de role. O token VP6 continua exclusivamente no backend.

Execute o host com `ASPNETCORE_ENVIRONMENT=Development`, configure os secrets acima e habilite `Swagger:Enabled=true`. No Swagger, use **Authorize** com seu JWT MRP. As consultas disponíveis são:

| Método | Rota | Query |
| --- | --- | --- |
| GET | `/api/debug/vp6/empresas` | Nenhuma |
| GET | `/api/debug/vp6/versoes` | `schema` |
| GET | `/api/debug/vp6/filiais` | `schema` |
| GET | `/api/debug/vp6/centros-custo` | `schema` |
| GET | `/api/debug/vp6/dre` | `schema`, `versao`, `data_inicio`, `data_fim`, `visao` |

DRE aceita também `incluir_contas` (padrão true), `filial`, `centro_custo`, `incluir_ano_anterior` e `incluir_rateio`. Datas devem ser `yyyy-MM-dd`; filtros opcionais ausentes não são enviados. Comece por empresas e use o `schemaName` retornado nas demais consultas. A serialização HTTP do MRP utiliza camelCase nos campos tipados; propriedades dinâmicas preservam seus nomes.

As respostas retornam dados, nunca tokens/credenciais. Erros de entrada retornam 400. Falhas externas retornam ProblemDetails com `vp6Error` e, quando disponível, `vp6StatusCode`: timeout 504, indisponibilidade/configuração 503, demais falhas VP6 502. Assim, um 401/403 da VP6 não é confundido com autenticação/autorização do próprio MRP. O cancelamento é propagado.

Falhas de transporte incluem `vp6TransportError`, preservado também durante o cooldown. `NameResolutionError` indica DNS, `ConnectionError` indica falha de conexão e `SecureConnectionError` indica falha ao estabelecer TLS. A categoria `Unknown` não identifica a causa. O diagnóstico não inclui mensagens internas, URLs ou credenciais. Verifique se `Vp6:BaseUrl` corresponde ao ambiente usado no Postman; não desabilite a validação de certificado para contornar erros TLS.
