# LoteCerto

**Reserva de revestimentos por lote, tonalidade e calibre, com separação assíncrona.**

Um pedido de reposição de obra chega com a etiqueta da caixa em mãos. No depósito, a mesma referência pode ter várias combinações de tonalidade e calibre. O LoteCerto permite localizar a combinação pedida, comprometer caixas de um único lote e informar a expedição onde separar o material.

![Painel do LoteCerto](docs/painel.png)

## Rode em poucos minutos

Requisitos de demonstração: Docker com Compose v2, containers Linux e arquitetura x86-64 para a imagem do SQL Server. O primeiro build baixa as imagens e os pacotes.

```bash
docker compose up -d --build
docker compose logs -f api worker
```

| Serviço | Acesso local |
| --- | --- |
| Painel de estoque e expedição | [http://localhost:8080](http://localhost:8080) |
| Swagger UI e OpenAPI | [http://localhost:8080/swagger/](http://localhost:8080/swagger/) |
| Verificação de disponibilidade do SQL | [http://localhost:8080/health/ready](http://localhost:8080/health/ready) |
| RabbitMQ Management | [http://localhost:15672](http://localhost:15672), usuário `lotecerto`, senha `lotecerto-local` |

O projeto cria o banco e aplica as migrações ao iniciar a API. A migração inicial carrega cinco lotes fictícios para a demonstração. Os acessos publicados pelo Compose são restritos a loopback. O arquivo `.env.example` mostra como alterar portas e credenciais.

1. Pesquise a referência `URB-9090`, tonalidade `T02` e calibre `C04`. O painel deve mostrar o lote `LT-26041` e o endereço de depósito.
2. Reserve duas caixas para `OBRA-142`. A reserva começa aguardando a tarefa da expedição.
3. Quando o worker processar o evento, confirme a separação no painel. O saldo já foi debitado na etapa 2.
4. Para simular a queda do broker, rode `docker compose stop rabbit`, registre outra reserva e observe o contador **Eventos a publicar**. Rode `docker compose start rabbit` e acompanhe a reserva mudar para **A separar**.

Use `docker compose down` para parar o ambiente preservando os volumes. Para apagar os dados de demonstração, use `docker compose down -v`.

## Arquitetura

```mermaid
flowchart LR
    UI["Painel e Swagger"] --> API["ASP.NET Core API"]
    API -->|"Debita, reserva e grava evento"| SQL[("SQL Server")]
    SQL -->|"Outbox pendente"| P["Worker · publicador"]
    P -->|"Publicação persistente com confirmação"| R["RabbitMQ"]
    R -->|"Entrega e reentrega"| C["Worker · consumidor"]
    C -->|"Insere tarefa com ID da reserva"| SQL
    R -->|"Evento inválido ou limite de entregas"| DLQ["Fila de falhas"]
```

- **Concorrência no estoque.** A API usa um UPDATE condicional com predicado de saldo. O SQL Server decide qual pedido vence a disputa e garante saldo entre zero e o total do lote. Reserva, débito e Outbox compartilham a transação.
- **Idempotência da API.** O cliente envia um UUID no cabeçalho `Idempotency-Key`. A primeira execução retorna 201 e o replay com os mesmos dados retorna 200. Reusar a chave com outro conteúdo gera 409. Uma chave repetida em requisições simultâneas é protegida pela chave primária e pelo rollback.
- **Entrega pelo menos uma vez.** O publicador marca o evento como enviado após a confirmação do RabbitMQ. Se o processo cair entre a confirmação e a atualização do SQL, o evento pode ser publicado novamente. O consumidor usa o ID da reserva como chave primária da tarefa e envia ACK depois do commit.
- **Operação.** Há liveness, readiness do banco, logs com o ID da reserva, indicadores de Outbox e expedição e DLQ para investigação. O worker reabre conexões após falhas. O broker pode ficar indisponível sem tirar a API do ar.
- **Escopo.** O modelo acompanha estoque, reserva e confirmação da separação. Endereços e catálogo são dados iniciais. Cadastro produtivo de lotes, cancelamento, autenticação, integração com ERP e implantação em nuvem são extensões. A demo usa um banco compartilhado por API e worker, um nó RabbitMQ e credenciais locais.

## API

| Método | Rota | Uso |
| --- | --- | --- |
| GET | `/api/lots?sku=URB-9090&tone=T02&caliber=C04` | Filtra lotes por referência, tonalidade, calibre e lote. Use `page` para navegar. |
| POST | `/api/reservations` | Recebe `lotId`, `orderNumber` e `boxes`, com `Idempotency-Key`. |
| GET | `/api/reservations/{id}` | Consulta a fase `queued`, `ready` ou `collected`. |
| GET | `/api/reservations` | Lista as 30 reservas mais recentes. |
| POST | `/api/reservations/{id}/collect` | Confirma a separação após a tarefa ser criada. |
| GET | `/api/summary` | Resume saldo disponível, pendências e tarefas a separar. |

## Testes

Com o SDK .NET 10 ou compatível instalado:

```bash
dotnet test LoteCerto.slnx -c Release
```

Os testes ponta a ponta precisam de Python 3 e de **uma stack nova com dados descartáveis**. Eles reservam estoque, param o RabbitMQ temporariamente e enviam um evento inválido para verificar a DLQ. Rode com outro nome de projeto e portas livres para preservar a demo.

PowerShell:

```powershell
$env:COMPOSE_PROJECT_NAME = "lotecerto-e2e"
$env:API_PORT = "18080"
$env:RABBIT_UI_PORT = "15682"
docker compose up -d --build
python -B -m unittest discover -s tests/e2e -v
docker compose down -v
```

Bash:

```bash
export COMPOSE_PROJECT_NAME=lotecerto-e2e API_PORT=18080 RABBIT_UI_PORT=15682
docker compose up -d --build
python3 -B -m unittest discover -s tests/e2e -v
docker compose down -v
```

A suíte verifica filtros, fluxo reserva–separação, idempotência sob concorrência, disputa pelas últimas caixas, recuperação após queda do broker, rejeição de entrada inválida e chegada de mensagem inválida à DLQ. O workflow de GitHub Actions compila, executa os testes unitários e sobe a stack para a suíte de ponta a ponta.

## Referências

- A escolha de API, SQL Server, Docker e pipeline de testes acompanha requisitos de vagas brasileiras de back-end .NET. [Capgemini](https://careers.capgemini.com/job/Barueri-Desenvolvedor%28a%29-Backend-_NET-Pleno-C%2C-_NET/1464340933/), [FCamara](https://fcamara.gupy.io/jobs/12959415), [Softplan, vaga republicada](https://www.netvagas.com.br/empresa/anuncios/a2579823/vaga-pessoa-desenvolvedora-net-senior-remoto-6791/).
- A versão .NET 10 tem suporte LTS. O worker usa o cliente oficial RabbitMQ. [Microsoft .NET](https://learn.microsoft.com/en-us/dotnet/articles/core/versions/lts-current), [RabbitMQ Publisher Confirms](https://www.rabbitmq.com/tutorials/tutorial-seven-dotnet).

