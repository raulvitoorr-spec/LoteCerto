const { test } = require("node:test");
const assert = require("node:assert/strict");
const { chromium } = require("playwright");

const base = process.env.BASE_URL || "http://127.0.0.1:8080";
const button = (container, name) => container.getByRole("button", { name, exact: true });

test("estoque e expedição completam o fluxo na API real pelo painel protegido", async t => {
  const browser = await chromium.launch(process.env.BROWSER_CHANNEL ? { channel: process.env.BROWSER_CHANNEL } : {});
  t.after(() => browser.close());
  const stockContext = await browser.newContext();
  const pickingContext = await browser.newContext();
  const stock = await stockContext.newPage();
  const picking = await pickingContext.newPage();
  const reference = "UI-" + Date.now().toString().slice(-7);
  const errors = [];
  stock.on("pageerror", error => errors.push(error.message));
  picking.on("pageerror", error => errors.push(error.message));

  async function login(page, account, password) {
    await page.goto(base);
    await page.getByLabel("Usuário", { exact: true }).fill(account);
    await page.getByLabel("Senha", { exact: true }).fill(password);
    await button(page, "Entrar").click();
    await page.getByRole("heading", { name: "Estoque cerâmico" }).waitFor();
  }

  await login(stock, process.env.STOCK_OPERATOR_USER || "estoque", process.env.STOCK_OPERATOR_PASSWORD);
  await login(picking, process.env.STOCK_PICKER_USER || "expedicao", process.env.STOCK_PICKER_PASSWORD);
  await button(stock, "Novo lote").waitFor();
  assert.equal(await button(picking, "Novo lote").isVisible(), false);
  const lot = stock.locator("#stock tr").filter({ hasText: "LT-26041" });
  await button(lot, "Reservar").click();
  await stock.getByLabel("Número do pedido").fill(reference);
  await stock.getByLabel("Quantidade de caixas").fill("1");
  await button(stock, "Confirmar reserva").click();
  const reserved = picking.locator("#picking tr").filter({ hasText: reference });
  await button(reserved, "Confirmar separação").click({ timeout: 20000 });
  await reserved.getByText("Separado", { exact: true }).waitFor();
  assert.equal(await button(reserved, "Cancelar reserva").count(), 0);
  await button(picking, "Sair").click();
  await picking.getByRole("heading", { name: "Entrar no LoteCerto" }).waitFor();
  assert.deepEqual(errors, []);
});

