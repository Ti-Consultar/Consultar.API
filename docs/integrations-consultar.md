# Centro de integrações — parametrização Consultar

Esta entrega disponibiliza a base de configuração no backend. A interface do cadastro
pode consultar e salvar a integração pelos endpoints abaixo. Não há login externo,
listagem remota de organizações, renovação de tokens ou importação de orçamento nesta etapa.

## Configuração compartilhada

Seção `Integrations:Consultar` de `ConsultarMRP.API/appsettings.json`:

```json
{
  "Integrations": {
    "Consultar": {
      "Enabled": false,
      "BaseUrl": "",
      "Email": "",
      "Password": "",
      "DefaultSchemaName": ""
    }
  }
}
```

O exemplo versionado fica sem credenciais. Em cada ambiente, os valores podem ser
informados por variáveis como `Integrations__Consultar__Password`. Não configurar
os JWTs de acesso/refresh como credenciais permanentes.

O tenant é o próprio `schema_name`. O valor do header `x-tenant-domain`
deve ser o schema efetivo da empresa. Exemplo: `schemaName: "automotive"`
corresponde a `x-tenant-domain: automotive`. Não existe configuração separada de tenant.

`DefaultSchemaName` é opcional e serve como fallback quando a empresa não tem
schema explícito. Para empresas de organizações diferentes, preencha seus schemas
específicos. Não use `public` automaticamente só porque foi retornado pelo login.

## Banco de dados

Antes de utilizar os endpoints de empresa, aplicar
`Database/Scripts/CreateCompanyConsultarIntegration.sql` no banco do MRP.
O script é idempotente e não foi executado automaticamente.
A definição também está incluída no projeto SQL Database.

A tabela `dbo.CompanyConsultarIntegration` guarda uma configuração por empresa
(chave primária e chave estrangeira `CompanyId`), sem credenciais ou tokens.

## Endpoints para o cadastro

Todos exigem autenticação MRP e papel Gestor, Admin, Consultor ou Desenvolvedor.
Os endpoints de empresa também exigem vínculo direto do usuário com a empresa ativa
no mesmo grupo. Vínculo apenas com subempresa não autoriza configuração da matriz.
Empresa inexistente ou sem acesso retorna 404.

| Método | Rota | Uso |
|---|---|---|
| GET | `/api/integrations` | Lista provedores e flags de preenchimento, sem credenciais |
| GET | `/api/Company/{companyId}/integrations/consultar` | Consulta configuração e valores efetivos |
| PUT | `/api/Company/{companyId}/integrations/consultar` | Substitui configuração da empresa |

Exemplo do PUT:

```json
{
  "enabled": true,
  "schemaName": "automotive"
}
```

`schemaName: null` ou vazio utiliza `DefaultSchemaName`. A resposta
`effectiveTenantDomain` é sempre igual a `effectiveSchemaName`, para uso no header.
Para ativar a empresa, é obrigatório haver um schema efetivo válido;
URL e credenciais podem continuar pendentes no ambiente.

PUT substitui os dois campos: campos omitidos voltam a false/null. GET sem configuração
salva retorna integração desativada e não cria registro.

## Status

- `disabled`: integração desativada globalmente ou na empresa.
- `pending-configuration`: empresa e provedor ativos, mas faltam URL válida, credenciais ou schema.
- `configured`: campos necessários preenchidos.

Esses status representam apenas preenchimento local. `connectionVerified` é sempre
false nesta etapa. O schema efetivo é validado também quando vem do appsettings,
pois será utilizado como valor do header de tenant.

A configuração não altera `Budget`, `BudgetData` nem cálculos da DRE.
A importação futura deve usar os vínculos e a resolução de contexto desta base,
após confirmação dos endpoints e regras de mapeamento.

## Atualização da configuração anterior

Remover a chave `TenantDomain` de appsettings ou variáveis de ambiente: o tenant
passa a ser derivado exclusivamente do schema. Se a tabela anterior já foi criada,
a coluna nullable `TenantDomain` pode permanecer sem uso; não é necessário recriar
a tabela ou apagar configurações existentes. O script de criação atualizado omite
essa coluna para novos bancos.
