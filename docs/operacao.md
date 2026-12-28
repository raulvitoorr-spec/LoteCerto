# Operação do LoteCerto

Este guia usa a versão Docker da aplicação. Mantenha credenciais, arquivos de backup e relatórios de produção fora do repositório.

## Acesso individual

1. Configure `STOCK_ACCESS_ENABLED=true` em `.env` antes de expor a aplicação. Em acesso via rede, mantenha `STOCK_ACCESS_ALLOW_HTTP=false` e termine TLS no proxy reverso. Informe o IP confiável do proxy em `STOCK_TRUSTED_PROXY`. SQL Server, AMQP e o painel de administração do broker devem ficar restritos à rede de operação.
2. Com a imagem do LoteCerto instalada, gere o hash de cada senha. A entrada interativa fica oculta.

   ```bash
   docker compose run --rm --no-deps --entrypoint dotnet api LoteCerto.Api.dll --hash-password
   ```

3. Configure os nomes individuais e seus respectivos hashes. Cada conta tem um perfil. Guarde o arquivo como uma configuração sensível.

   ```dotenv
   STOCK_ACCESS_ENABLED=true
   STOCK_ACCOUNTS_JSON='[{"username":"ana.estoque","role":"estoque","passwordHash":"HASH_GERADO_PARA_ANA"},{"username":"leo.expedicao","role":"expedicao","passwordHash":"HASH_GERADO_PARA_LEO"}]'
   ```

4. Recrie somente a API e confira o login e a auditoria. Para revogar acesso, retire a conta da lista e reaplique a configuração. Preserve o volume `session-keys` para as outras contas continuarem com sessões válidas.

   ```bash
   docker compose up -d --no-deps --force-recreate api
   ```

A configuração individual tem precedência sobre os dois logins de laboratório. O estoque administra lotes, entradas e reservas. A expedição consulta dados e confirma a separação. Use usuários pessoais para identificar o responsável no histórico.

## Backup e teste de restauração

Com o SQL Server em execução e Python 3 instalado:

```bash
python ops/database.py backup backups/lotecerto-antes-da-atualizacao.bak
python ops/database.py verify backups/lotecerto-antes-da-atualizacao.bak
```

O backup é `COPY_ONLY`, usa checksum e recusa sobrescrever o destino. A verificação restaura os dados em um banco temporário com nome próprio, roda `DBCC CHECKDB`, apresenta contagens de estoque, reservas, entradas e tarefas, e remove apenas a cópia temporária. Guarde o .bak verificado fora do host com armazenamento protegido. O processo cobre o banco. Chaves de sessão, configuração e volumes do RabbitMQ seguem o plano de recuperação da implantação.

## Recuperar e validar antes de trocar o banco de produção

```bash
python ops/database.py restore-new backups/lotecerto-antes-da-atualizacao.bak
```

O comando retorna o nome do novo banco e mantém a cópia verificada disponível. Pare a aquisição de novos pedidos antes de trocar a conexão da API e do worker. Defina `STOCK_DATABASE` usando o nome retornado e valide saldo, histórico, login e separação antes de reabrir o acesso. Preserve o banco anterior durante a janela de validação. Se a fila RabbitMQ for reaproveitada, confira as mensagens entregues depois do ponto de recuperação e concilie a operação antes de retomar o processamento.

Se a recuperação usar um broker novo, revise os eventos de reservas ativas que estão marcados como publicados, mas ainda não têm tarefa de separação. Com o worker parado, rode primeiro a consulta. Depois aplique o replay ao banco recuperado e inicie o worker. A fila pode entregar uma mensagem duas vezes. A chave da tarefa mantém a criação idempotente.

```bash
python ops/database.py requeue --database NOME_DO_BANCO
python ops/database.py requeue --database NOME_DO_BANCO --apply
```

Para fazer backup de um banco que já passou por recuperação:

```bash
python ops/database.py backup --database NOME_DO_BANCO backups/lotecerto-recuperado.bak
```

## Atualização e acompanhamento

- Faça backup e teste a recuperação antes de aplicar migrações a dados reais. A API termina as migrações antes de sinalizar a inicialização do worker.
- Use `/health/live` para processo e `/health/ready` para prontidão do SQL. A API mantém a entrada de pedidos durante uma indisponibilidade isolada do RabbitMQ. Acompanhe o contador do Outbox, a fila de expedição e a fila de falhas.
- Use a execução de carga do GitHub Actions como referência reproduzível. Ela mede uma disputa pequena, com 32 requisições. Dimensionamento e metas de latência exigem um ensaio com o volume e a infraestrutura da empresa.
- Valide uma operação de ponta a ponta com os dois perfis após alterar proxy, senhas ou configuração do broker.

