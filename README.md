# LoteCerto

**Estoque e expedição de revestimentos cerâmicos por referência, lote, tonalidade e calibre.**

Quando uma obra precisa de reposição, a mesma referência pode ter diferenças de tonalidade ou calibre. O LoteCerto localiza a combinação informada na etiqueta, reserva caixas de um único lote e informa à expedição o endereço de separação.

[**Abrir a demonstração pública**](https://raulvitoorr-spec.github.io/LoteCerto/)

A demonstração abre sem login ou instalação. Cada visitante tem um estoque fictício e isolado, salvo no próprio navegador com IndexedDB. O painel é o mesmo da stack Docker. No link público, a expedição é simulada e pode ser pausada para experimentar o efeito de um atraso. A versão Docker roda a API ASP.NET Core, o SQL Server e o RabbitMQ reais.

![Painel do LoteCerto](docs/painel.png)

## O que experimentar

1. Abra **Novo lote** e cadastre uma referência, tonalidade, calibre, endereço e quantidade inicial.
2. Use **Entrada** para registrar uma reposição com o número do documento. Consulte **Histórico** para conferir o saldo inicial e os movimentos.
3. Pesquise `URB-9090`, tonalidade `T02` e calibre `C04`. Reserve duas caixas do lote `LT-26041` para `OBRA-142`.
4. Na **Expedição**, pesquise `OBRA-142` e confirme a separação. O saldo foi debitado quando a reserva foi registrada.
5. Faça outra reserva e cancele antes da separação. O saldo retorna ao mesmo lote. Cancelamentos repetidos devolvem as caixas uma vez.
6. No link público, pause a expedição, registre a reserva e observe a fila. Retome a expedição para liberar a tarefa. Use **Restaurar dados iniciais** para recomeçar a demo no seu navegador.
7. Use **Simular disputa pelas caixas**. O painel cadastra um lote separado com seis caixas e dispara duas reservas concorrentes. O resultado mostra qual pedido conseguiu reservar e quanto sobrou.

## Versão Docker

Requisitos: Docker Compose v2, containers Linux e arquitetura x86-64 para o SQL Server. O primeiro build baixa as imagens e os pacotes.

```bash
docker compose up -d --build
```

| Serviço | Endereço local |
| --- | --- |
| Painel | [localhost:8080](http://localhost:8080) |
| Swagger UI | [localhost:8080/swagger/](http://localhost:8080/swagger/) |
| Prontidão do banco | [localhost:8080/health/ready](http://localhost:8080/health/ready) |
| RabbitMQ Management | [localhost:15672](http://localhost:15672), usuário `lotecerto`, senha local `lotecerto-local` |

A API aplica as migrações e instala os dados fictícios na criação do banco. O worker espera a API iniciar e reconecta ao broker depois de uma queda. Para simular a queda real, rode `docker compose stop rabbit`, registre uma reserva e observe os eventos pendentes. Rode `docker compose start rabbit` e acompanhe a expedição.

`docker compose down` encerra os containers e preserva os volumes. `docker compose down -v` apaga os dados e as chaves da stack selecionada.

### Piloto com acesso restrito

Copie `.env.example` para `.env`, altere as credenciais locais do SQL Server e do RabbitMQ e defina as opções de acesso antes de iniciar os containers.

| Configuração | Valor |
| --- | --- |
| `STOCK_ACCESS_ENABLED` | `true` |
| `STOCK_ACCOUNTS_JSON` | Contas individuais com nome, perfil e hash de senha |
| `STOCK_OPERATOR_PASSWORD` | Senha do login local `estoque`, se a lista de contas individuais estiver vazia |
| `STOCK_PICKER_PASSWORD` | Senha do login local `expedicao`, se a lista de contas individuais estiver vazia |
| `STOCK_ACCESS_ALLOW_HTTP` | `true` somente para laboratório em loopback |
| `STOCK_TRUSTED_PROXY` | IP do proxy reverso autorizado a informar HTTPS |

O perfil `estoque` pode cadastrar, receber, reservar, cancelar e confirmar a separação. O perfil `expedicao` consulta os lotes, acompanha reservas e confirma separações. O histórico registra a conta que executou cada movimentação autenticada. A API usa cookies HTTP-only, proteção antifalsificação em POST e limite de tentativas de login. O volume `session-keys` preserva as chaves de sessão entre recriações da API. A remoção de uma conta individual ou a troca de seu hash ou perfil invalida suas sessões após reaplicar a configuração.

O Compose fornece um ambiente local de demonstração e piloto. O [guia de operação](docs/operacao.md) cobre contas individuais, backup verificado, recuperação e atualização. Uma implantação empresarial precisa de TLS, agendamento de backups, monitoramento e política de acesso da empresa. O catálogo inicial é fictício. A arquitetura usa um banco e um nó RabbitMQ. SSO, integração com ERP e alta disponibilidade dependem da infraestrutura de destino.

## Arquitetura

```mermaid
flowchart LR
    UI["Painel"] --> API["ASP.NET Core API"]
    API -->|"Estoque, reservas e histórico"| SQL[("SQL Server")]
    SQL -->|"Outbox pendente"| P["Worker · publicador"]
    P -->|"Mensagens persistentes com confirmação"| R["RabbitMQ"]
    R -->|"Entrega e reentrega"| C["Worker · consumidor"]
    C -->|"Tarefa com ID único da reserva"| SQL
    R --> DLQ["Fila de falhas"]
```

- **Disputa por saldo.** O UPDATE condicional do SQL Server impede saldo negativo. Débito, reserva e registro no Outbox compartilham a transação.
- **Entrada e cancelamento.** O registro de entrada e a atualização do saldo são atômicos. Cancelamento e separação competem pela mesma reserva. Só uma das transições vence. O cancelamento confirma a devolução de saldo na mesma transação.
- **Idempotência.** Reserva e entrada aceitam `Idempotency-Key`. Sucesso inicial retorna 201, replay idêntico retorna 200 e reaproveitar a chave com outros dados retorna 409. Cancelar ou confirmar novamente uma reserva no mesmo estado é idempotente.
- **Mensageria.** O worker marca a publicação após a confirmação do RabbitMQ. Uma falha entre a confirmação e a atualização do banco pode causar reenvio. A chave da tarefa permite deduplicação, e o consumidor confirma somente após persistir. Eventos inválidos ou com tentativas esgotadas chegam à DLQ.
- **Rastreabilidade.** O histórico apresenta o saldo inicial e até 50 movimentos recentes. O saldo de abertura de lotes anteriores à migração é preservado na primeira entrada. O registro da tarefa é mantido mesmo se uma reserva for cancelada após o envio do evento.

## API

| Método | Rota | Uso |
| --- | --- | --- |
| GET | `/api/lots?sku=URB-9090&tone=T02&caliber=C04` | Consulta paginada por referência, tonalidade, calibre e lote |
| POST | `/api/lots` | Cadastro de lote |
| GET | `/api/lots/{id}` | Detalhe do lote |
| POST | `/api/lots/{id}/receipts` | Entrada por documento e quantidade, com chave de idempotência |
| GET | `/api/lots/{id}/history` | Histórico de movimentação |
| POST | `/api/reservations` | Reserva de caixas, com chave de idempotência |
| GET | `/api/reservations?orderNumber=OBRA-142&status=ready` | Consulta paginada de reservas |
| GET | `/api/reservations/{id}` | Consulta a reserva e sua fase |
| POST | `/api/reservations/{id}/collect` | Confirma a separação |
| POST | `/api/reservations/{id}/cancel` | Cancela e devolve o saldo |
| GET | `/api/summary` | Resume estoque e pendências |

## Validação

O [GitHub Actions](https://github.com/raulvitoorr-spec/LoteCerto/actions) compila o código, roda xUnit, testa os fluxos com SQL Server e RabbitMQ reais, verifica autenticação e regras de acesso e roda Playwright no Chromium. A publicação no GitHub Pages depende do sucesso dessas etapas.

- **Stack real.** Filtros, cadastro, entrada e replay, histórico, reserva, separação e cancelamento, disputa das últimas caixas, queda do RabbitMQ e DLQ. A suíte de acesso verifica login, rejeição de senha inválida, CSRF, permissões e encerramento da sessão.
- **Navegador.** Cadastro, entrada, separação, cancelamento, filtros, persistência após recarga, atraso simulado de expedição, concorrência entre abas do mesmo visitante, isolamento entre visitantes e layout móvel. Na stack real, um teste conecta os dois perfis ao painel, reserva com a conta de estoque e confirma a separação com a conta de expedição.
- **Carga e operação.** Dezesseis clientes simultâneos tentam realizar 32 reservas para um saldo de 16 caixas. A validação exige 16 reservas, 16 conflitos, saldo final zero e entrega dos pedidos aceitos à expedição. O Actions guarda o relatório de latência. A suíte também gera um backup com checksum, restaura uma cópia em um banco novo, roda `DBCC CHECKDB` e compara os totais com a origem.

Para executar localmente em uma stack de teste descartável, com SDK .NET, Python 3 e Docker:

```powershell
dotnet test LoteCerto.slnx -c Release
$env:COMPOSE_PROJECT_NAME = "lotecerto-e2e"
$env:API_PORT = "18080"
$env:RABBIT_UI_PORT = "15682"
$env:BASE_URL = "http://127.0.0.1:18080"
docker compose up -d --build
python -B -m unittest discover -s tests/e2e -v
python -B -m unittest discover -s tests/ops -v
docker compose down -v
```

Para executar a demonstração estática localmente:

```bash
python demo/build.py
python -m http.server 18090 --bind 127.0.0.1 --directory dist-demo
```

Em outro terminal, execute `npm ci --prefix tests/browser`, `npx --prefix tests/browser playwright install chromium` e `npm --prefix tests/browser test`.

