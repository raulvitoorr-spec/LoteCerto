const { before, after, test } = require("node:test");
const assert = require("node:assert/strict");
const { chromium } = require("playwright");

const base = process.env.DEMO_URL || "http://127.0.0.1:18090";
let browser;

before(async () => {
  browser = await chromium.launch(process.env.BROWSER_CHANNEL ? { channel: process.env.BROWSER_CHANNEL } : {});
});
after(async () => { await browser?.close(); });

async function open(t, options) {
  const context = await browser.newContext(options);
  t.after(() => context.close());
  const page = await context.newPage();
  page.setDefaultTimeout(12000);
  await page.goto(base);
  await page.getByText("Demonstração no navegador", { exact: true }).waitFor();
  await stock(page, "LT-26041").waitFor();
  return page;
}

const stock = (page, batch) => page.locator("#stock tr").filter({ hasText: batch });
const order = (page, name) => page.locator("#picking tr").filter({ hasText: name });
const button = (container, name) => container.getByRole("button", { name, exact: true });

async function reserve(page, lot, reference, boxes) {
  await button(stock(page, lot), "Reservar").click();
  await page.getByLabel("Número do pedido").fill(reference);
  await page.getByLabel("Quantidade de caixas").fill(String(boxes));
  await button(page, "Confirmar reserva").click();
  await page.locator("#reserve").waitFor({ state: "hidden" });
}

test("filtro preciso e separação pela interface", async t => {
  const page = await open(t);
  const filters = page.locator("#filters");
  await filters.getByLabel("Referência", { exact: true }).fill("URB-9090");
  await filters.getByLabel("Tonalidade", { exact: true }).fill("T02");
  await filters.getByLabel("Calibre", { exact: true }).fill("C04");
  await button(page, "Buscar lotes").click();
  await stock(page, "LT-26058").waitFor({ state: "hidden" });
  await stock(page, "LT-26063").waitFor({ state: "hidden" });
  await reserve(page, "LT-26041", "OBRA-PUBLICA", 4);
  await button(order(page, "OBRA-PUBLICA"), "Confirmar separação").click();
  await order(page, "OBRA-PUBLICA").getByText("Separado", { exact: true }).waitFor();
  assert.match(await stock(page, "LT-26041").innerText(), /20 de 24/);
  await page.getByLabel("Buscar pedido").fill("OBRA-PUBLICA");
  await page.locator("#picking-filters").getByLabel("Status").selectOption("cancelled");
  await button(page, "Filtrar pedidos").click();
  await page.getByText("Nenhuma reserva com esses filtros.").waitFor();
  await button(page, "Limpar filtros").click();
  await order(page, "OBRA-PUBLICA").waitFor();

  if (process.env.DEMO_CAPTURE) {
    await button(page, "Limpar").click();
    await stock(page, "LT-26058").waitFor();
    await page.evaluate(() => window.scrollTo(0, 0));
    await page.screenshot({ path: process.env.DEMO_CAPTURE, fullPage: true, animations: "disabled" });
  }
});

test("cadastro, entrada, histórico e persistência após recarga", async t => {
  const page = await open(t);
  await button(page, "Novo lote").click();
  const modal = page.getByRole("dialog");
  for (const [label, value] of Object.entries({
    Produto: "Basalto polido", Referência: "BAS-6060", "Número do lote": "LT-TESTE",
    Tonalidade: "T01", Calibre: "C02", "Endereço no depósito": "D-02-04", "Caixas iniciais": "12"
  })) await modal.getByLabel(label, { exact: true }).fill(value);
  await button(modal, "Salvar lote").click();
  const lot = stock(page, "LT-TESTE");
  await lot.waitFor();
  await button(lot, "Entrada").click();
  await page.getByLabel("Documento de entrada").fill("NF-101");
  await page.getByLabel("Caixas recebidas").fill("5");
  await button(page, "Confirmar entrada").click();
  await lot.getByText("17 de 17", { exact: true }).waitFor();
  await page.reload();
  await lot.getByText("17 de 17", { exact: true }).waitFor();
  await button(lot, "Histórico").click();
  await page.getByText("NF-101", { exact: true }).waitFor();
  await page.locator("#history-rows tr").filter({ hasText: "NF-101" }).getByText("Visitante").waitFor();
  await page.getByText("Saldo inicial", { exact: true }).waitFor();
});

test("expedição pausada, cancelamento, retomada e restauração", async t => {
  const page = await open(t);
  await button(page, "Pausar expedição").click();
  await button(page, "Retomar expedição").waitFor();
  await reserve(page, "LT-26041", "OBRA-CANCELA", 4);
  const cancelled = order(page, "OBRA-CANCELA");
  await cancelled.getByText("Aguardando envio", { exact: true }).waitFor();
  await button(cancelled, "Cancelar reserva").click();
  await button(page.getByRole("dialog"), "Cancelar reserva").click();
  await cancelled.getByText("Cancelada", { exact: true }).waitFor();
  await stock(page, "LT-26041").getByText("24 de 24").waitFor();
  await reserve(page, "LT-26041", "OBRA-RETOMA", 4);
  const resumed = order(page, "OBRA-RETOMA");
  await resumed.getByText("Aguardando envio", { exact: true }).waitFor();
  await button(page, "Retomar expedição").click();
  await resumed.getByText("A separar", { exact: true }).waitFor();
  await button(page, "Restaurar dados iniciais").click();
  await button(page.getByRole("dialog"), "Restaurar dados").click();
  await resumed.waitFor({ state: "hidden" });
  await stock(page, "LT-26041").getByText("24 de 24").waitFor();
});

test("duas abas não vendem o mesmo saldo e visitantes ficam isolados", async t => {
  const a = await open(t);
  const b = await a.context().newPage();
  await b.goto(base);
  await stock(b, "LT-26072").waitFor();

  const compete = page => page.evaluate(async () => {
    const demo = window.loteCertoDemo;
    const [lot] = await demo.request("/lots?batch=LT-26072");
    try {
      await demo.request("/reservations", {
        method: "POST", headers: { "Idempotency-Key": crypto.randomUUID() },
        body: JSON.stringify({ lotId: lot.id, orderNumber: "OBRA-CORRIDA", boxes: 12 })
      });
      return "reserved";
    } catch (error) {
      if (error.message.includes("suficientes")) return "conflict";
      throw error;
    }
  });

  assert.deepEqual((await Promise.all([compete(a), compete(b)])).sort(), ["conflict", "reserved"]);
  await a.reload();
  await stock(a, "LT-26072").getByText("0 de 12").waitFor();
  const visitor = await open(t);
  await stock(visitor, "LT-26072").getByText("12 de 12").waitFor();
});

test("painel funcional em tela móvel", async t => {
  const page = await open(t, { viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true });
  assert.equal(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth), false);
  await button(page, "Novo lote").click();
  await page.getByRole("heading", { name: "Cadastrar lote" }).waitFor();
});

test("a disputa em um clique mostra as duas respostas e o saldo final", async t => {
  const page = await open(t);
  await button(page, "Simular disputa pelas caixas").click();
  const modal = page.getByRole("dialog", { name: "Disputa pelas últimas caixas" });
  await modal.getByText(/1 de 2 pedidos conseguiram reservar/).waitFor();
  await modal.getByText(/Reserva registrada/).waitFor();
  await modal.getByText(/não tem caixas suficientes/).waitFor();
  assert.match(await modal.innerText(), /Saldo final: 0/);
  await button(modal, "Fechar").click();
  await stock(page, "DISPUTA-").getByText("0 de 6").waitFor();
});

