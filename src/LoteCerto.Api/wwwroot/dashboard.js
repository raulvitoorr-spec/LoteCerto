"use strict";
const get = (id) => document.getElementById(id);
const filters = get("filters");
const dialog = get("reserve");
const reserveForm = get("reserve-form");
const integer = new Intl.NumberFormat("pt-BR");
let selectedLot;
let pendingRequest;
let activeFilters = new URLSearchParams();
let page = 1;
let stockSequence = 0;
let refreshInFlight = false;
let operationsSequence = 0;
let pickingPage = 1;
let orderFilters = new URLSearchParams();
let session;
let canManage = false;
const demo = window.loteCertoDemo;
const dateTime = new Intl.DateTimeFormat("pt-BR", { dateStyle: "short", timeStyle: "short" });

async function api(path, options) {
  if (demo) return demo.request(path, options);
  if (session?.token && options?.method === "POST") {
    options = { ...options, headers: { ...options.headers, "X-CSRF-TOKEN": session.token } };
  }
  const response = await fetch("/api" + path, options);
  if (response.status === 204) return null;
  const data = await response.json().catch(() => ({}));
  if (!response.ok) throw new Error(data.title || "Não foi possível acessar o LoteCerto.");
  return data;
}

function element(tag, label, className) {
  const result = document.createElement(tag);
  if (label !== undefined) result.textContent = label;
  if (className) result.className = className;
  return result;
}

function emptyRow(columns, label) {
  const row = element("tr");
  const cell = element("td", label);
  cell.colSpan = columns;
  row.append(cell);
  return row;
}

function action(label, handler, disabled = false) {
  const button = element("button", label, "secondary");
  button.type = "button";
  button.disabled = disabled;
  button.addEventListener("click", () => handler(button));
  return button;
}

async function loadStock() {
  const sequence = ++stockSequence;
  const query = new URLSearchParams(activeFilters);
  query.set("page", page);
  try {
    const lots = await api("/lots?" + query);
    if (sequence !== stockSequence) return;
    if (lots.length === 0 && page > 1) {
      page -= 1;
      await loadStock();
      return;
    }
    get("stock").replaceChildren(...(lots.length ? lots.map(lotRow) : [emptyRow(7, "Nenhum lote com esses filtros.")]));
    get("pager").hidden = page === 1 && lots.length < 50;
    get("previous").disabled = page === 1;
    get("next").disabled = lots.length < 50 || page === 10000;
    get("page").textContent = "Página " + page;
  } catch (_) {
    if (sequence === stockSequence) get("stock").replaceChildren(emptyRow(7, "Erro ao carregar lotes. Tente buscar novamente."));
  }
}

function lotRow(lot) {
  const row = element("tr");
  const description = element("td", lot.sku, "sku");
  description.append(element("small", lot.product));
  const controls = element("td");
  controls.append(action("Histórico", () => showHistory(lot)));
  if (canManage) {
    controls.append(action("Entrada", () => openReceipt(lot)),
      action("Reservar", () => openReserve(lot), lot.availableBoxes === 0));
  }
  row.append(description, element("td", lot.batch, "code"), element("td", lot.tone),
    element("td", lot.caliber), element("td", lot.location),
    element("td", integer.format(lot.availableBoxes) + " de " + integer.format(lot.totalBoxes)), controls);
  return row;
}

const labels = { queued: "Aguardando envio", ready: "A separar", collected: "Separado", cancelled: "Cancelada" };

function pickingRow(reservation) {
  const row = element("tr");
  const status = element("td");
  status.append(element("span", labels[reservation.status], "status " + reservation.status));
  const controls = element("td");
  if (reservation.status === "ready") {
    controls.append(action("Confirmar separação", async (button) => {
      button.disabled = true;
      try {
        await api("/reservations/" + reservation.id + "/collect", { method: "POST" });
        showOperation("Separação confirmada para " + reservation.orderNumber + ".");
        await loadOperations();
      } catch (error) {
        showOperation(error.message, true);
      } finally {
        button.disabled = false;
      }
    }));
  }
  if (canManage && (reservation.status === "queued" || reservation.status === "ready")) {
    controls.append(action("Cancelar reserva", async (button) => {
      if (!await confirmAction("Cancelar reserva?", "As caixas voltarão ao saldo disponível.", "Cancelar reserva")) return;
      button.disabled = true;
      try {
        await api("/reservations/" + reservation.id + "/cancel", { method: "POST" });
        showOperation("Reserva " + reservation.orderNumber + " cancelada. Saldo devolvido ao lote.");
        await Promise.all([loadStock(), loadOperations()]);
      } catch (error) {
        showOperation(error.message, true);
      } finally {
        button.disabled = false;
      }
    }));
  }
  row.append(element("td", reservation.orderNumber, "code"), element("td", reservation.batch),
    element("td", integer.format(reservation.boxes)), element("td", reservation.location || "—"), status, controls);
  return row;
}

function showOperation(message, error = false) {
  const note = get("operation");
  note.hidden = false;
  note.classList.toggle("error", error);
  note.textContent = message;
}

let lastRows;
async function loadOperations(force = false) {
  if (refreshInFlight && !force) return;
  const sequence = ++operationsSequence;
  refreshInFlight = true;
  const query = new URLSearchParams(orderFilters);
  query.set("page", pickingPage);
  try {
    const [summary, reservations] = await Promise.all([api("/summary"), api("/reservations?" + query)]);
    if (sequence !== operationsSequence) return;
    if (!reservations.length && pickingPage > 1) {
      pickingPage -= 1;
      await loadOperations(true);
      return;
    }
    for (const metric of ["lots", "available", "pending", "picking"]) {
      get("metric-" + metric).textContent = integer.format(summary[metric]);
    }
    const snapshot = JSON.stringify(reservations);
    if (snapshot !== lastRows) {
      get("picking").replaceChildren(...(reservations.length ? reservations.map(pickingRow)
        : [emptyRow(6, orderFilters.size ? "Nenhuma reserva com esses filtros." : "As reservas aparecerão aqui.")]));
      lastRows = snapshot;
    }
    get("picking-pager").hidden = pickingPage === 1 && reservations.length < 30;
    get("picking-previous").disabled = pickingPage === 1;
    get("picking-next").disabled = reservations.length < 30 || pickingPage === 10000;
    get("picking-page").textContent = "Página " + pickingPage;
  } catch (_) {
    if (sequence !== operationsSequence) return;
    lastRows = undefined;
    get("picking").replaceChildren(emptyRow(6, "Erro ao consultar a expedição. Tente atualizar."));
  } finally {
    if (sequence === operationsSequence) refreshInFlight = false;
  }
}

function openReserve(lot) {
  selectedLot = lot;
  pendingRequest = undefined;
  reserveForm.reset();
  reserveForm.elements.boxes.max = lot.availableBoxes;
  get("lot-info").textContent = [lot.product, lot.batch, lot.tone, lot.caliber].join(" · ");
  get("reserve-error").hidden = true;
  dialog.showModal();
}

reserveForm.addEventListener("submit", async (event) => {
  event.preventDefault();
  const submit = event.submitter;
  const close = get("close");
  const fields = new FormData(reserveForm);
  const body = JSON.stringify({ lotId: selectedLot.id, orderNumber: fields.get("orderNumber").trim(), boxes: Number(fields.get("boxes")) });
  if (pendingRequest?.body !== body) pendingRequest = { body, key: crypto.randomUUID() };
  const note = get("reserve-error");
  note.hidden = true;
  submit.disabled = close.disabled = true;
  try {
    await api("/reservations", { method: "POST", headers: {
      "Content-Type": "application/json", "Idempotency-Key": pendingRequest.key
    }, body });
    dialog.close();
    showOperation("Reserva registrada. A expedição recebe a tarefa em seguida.");
    await Promise.all([loadStock(), loadOperations()]);
  } catch (error) {
    note.hidden = false;
    note.textContent = error.message;
  } finally {
    submit.disabled = close.disabled = false;
  }
});

filters.addEventListener("submit", (event) => {
  event.preventDefault();
  activeFilters = new URLSearchParams(new FormData(filters));
  page = 1;
  loadStock();
});
filters.addEventListener("reset", () => {
  activeFilters = new URLSearchParams();
  page = 1;
  loadStock();
});
get("previous").addEventListener("click", () => { page -= 1; loadStock(); });
get("next").addEventListener("click", () => { page += 1; loadStock(); });
const pickingFilters = get("picking-filters");
pickingFilters.addEventListener("submit", event => {
  event.preventDefault();
  orderFilters = new URLSearchParams([...new FormData(pickingFilters)].filter(([, val]) => val.trim()));
  pickingPage = 1;
  lastRows = undefined;
  loadOperations(true);
});
pickingFilters.addEventListener("reset", () => {
  orderFilters = new URLSearchParams();
  pickingPage = 1;
  lastRows = undefined;
  loadOperations(true);
});
get("picking-previous").addEventListener("click", () => { pickingPage -= 1; loadOperations(true); });
get("picking-next").addEventListener("click", () => { pickingPage += 1; loadOperations(true); });
get("refresh").addEventListener("click", () => Promise.all([loadStock(), loadOperations(true)]));
get("close").addEventListener("click", () => dialog.close());
dialog.addEventListener("cancel", (event) => {
  if (get("close").disabled) event.preventDefault();
});
function post(body, key) {
  const headers = { "Content-Type": "application/json" };
  if (key) headers["Idempotency-Key"] = key;
  return { method: "POST", headers, body: JSON.stringify(body) };
}

function showStockNote(message) {
  const note = get("stock-note");
  note.hidden = false;
  note.textContent = message;
}

function refresh() {
  return Promise.all([loadStock(), loadOperations()]);
}

async function editForm(form, submit, perform) {
  const errorNote = form.querySelector(".form-error");
  errorNote.hidden = true;
  submit.disabled = true;
  for (const close of form.querySelectorAll("[data-close]")) close.disabled = true;
  try {
    await perform(Object.fromEntries(new FormData(form)));
    form.closest("dialog").close();
    await refresh();
  } catch (error) {
    errorNote.textContent = error.message;
    errorNote.hidden = false;
  } finally {
    submit.disabled = false;
    for (const close of form.querySelectorAll("[data-close]")) close.disabled = false;
  }
}

function openForm(id) {
  const formDialog = get(id);
  formDialog.querySelector("form").reset();
  formDialog.querySelector(".form-error").hidden = true;
  formDialog.showModal();
}

get("create-lot").addEventListener("click", () => openForm("new-lot"));
get("lot-form").addEventListener("submit", event => {
  event.preventDefault();
  editForm(event.currentTarget, event.submitter, async fields => {
    const lot = await api("/lots", post({ ...fields, boxes: Number(fields.boxes) }));
    filters.reset();
    showStockNote("Lote " + lot.batch + " cadastrado.");
  });
});

let receiptLot;
let pendingReceipt;
function openReceipt(lot) {
  receiptLot = lot;
  pendingReceipt = null;
  get("receive-info").textContent = lot.product + " · " + lot.batch;
  openForm("receive");
}

get("receive-form").addEventListener("submit", event => {
  event.preventDefault();
  editForm(event.currentTarget, event.submitter, async fields => {
    const body = { reference: fields.reference, boxes: Number(fields.boxes) };
    const signature = JSON.stringify(body);
    if (pendingReceipt?.signature !== signature) pendingReceipt = { signature, key: crypto.randomUUID() };
    await api("/lots/" + receiptLot.id + "/receipts", post(body, pendingReceipt.key));
    showStockNote("Entrada registrada no lote " + receiptLot.batch + ".");
  });
});

const movementLabels = { receipt: "Entrada", reserved: "Reserva", cancelled: "Cancelamento", collected: "Separação" };
let historySequence = 0;
async function showHistory(lot) {
  const sequence = ++historySequence;
  get("history-info").textContent = lot.product + " · " + lot.batch;
  get("history-rows").replaceChildren(emptyRow(5, "Carregando…"));
  get("history").showModal();
  try {
    const history = await api("/lots/" + lot.id + "/history");
    if (sequence !== historySequence) return;
    const movements = history.movements.map(change => historyRow(
      movementLabels[change.kind], change.reference,
      change.boxes ? (change.boxes > 0 ? "+" : "") + integer.format(change.boxes) : "—", change.at, change.actor));
    if (movements.length < 50) movements.push(historyRow(
      "Saldo inicial", lot.batch, "+" + integer.format(history.openingBoxes), history.openedAt, history.openedBy));
    get("history-rows").replaceChildren(...movements);
  } catch (error) {
    if (sequence === historySequence) get("history-rows").replaceChildren(emptyRow(5, error.message));
  }
}

function historyRow(label, reference, amount, at, actor) {
  const row = element("tr");
  row.append(element("td", label), element("td", reference), element("td", amount),
    element("td", at ? dateTime.format(new Date(at)) : "—"), element("td", actor || "—"));
  return row;
}

function confirmAction(title, note, proceed) {
  const confirmation = get("confirmation");
  get("confirmation-title").textContent = title;
  get("confirmation-note").textContent = note;
  get("confirmation-yes").textContent = proceed;
  confirmation.returnValue = "no";
  confirmation.showModal();
  return new Promise(resolve => confirmation.addEventListener("close",
    () => resolve(confirmation.returnValue === "yes"), { once: true }));
}

document.querySelectorAll("[data-close]").forEach(button =>
  button.addEventListener("click", () => button.closest("dialog").close()));
for (const id of ["new-lot", "receive"]) {
  get(id).addEventListener("cancel", event => {
    if (get(id).querySelector("[data-close]").disabled) event.preventDefault();
  });
}

async function start() {
  try {
    session = await api("/session");
    const signedOut = session.required && !session.user;
    canManage = !session.required || session.role === "estoque";
    get("login-panel").hidden = !signedOut;
    get("workspace").hidden = signedOut;
    get("create-lot").hidden = !canManage;
    get("logout").hidden = !session.user;
    if (session.user) get("environment-label").textContent =
      session.user + " · " + (session.role === "estoque" ? "Estoque" : "Expedição");
    if (demo) {
      get("environment-label").textContent = "Demonstração no navegador";
      get("demo-controls").hidden = false;
      get("api-link").textContent = "Código ↗";
      get("api-link").href = "https://github.com/raulvitoorr-spec/LoteCerto";
      await updateBrokerButton();
    }
    if (!signedOut) {
      lastRows = undefined;
      await refresh();
    }
  } catch (error) {
    get("start-error").textContent = error.message;
    get("start-error").hidden = false;
  }
}

get("login-form").addEventListener("submit", async event => {
  event.preventDefault();
  const form = event.currentTarget;
  const note = get("login-error");
  note.hidden = true;
  event.submitter.disabled = true;
  try {
    await api("/session/login", post(Object.fromEntries(new FormData(form))));
    form.reset();
    await start();
  } catch (error) {
    note.textContent = error.message;
    note.hidden = false;
  } finally {
    event.submitter.disabled = false;
  }
});

get("logout").addEventListener("click", async () => {
  try {
    await api("/session/logout", { method: "POST" });
    await start();
  } catch (error) {
    showOperation(error.message, true);
  }
});

async function updateBrokerButton() {
  const paused = await demo.isPaused();
  get("pause-broker").textContent = paused ? "Retomar expedição" : "Pausar expedição";
  get("pause-broker").setAttribute("aria-pressed", String(paused));
}

get("pause-broker").addEventListener("click", async event => {
  const button = event.currentTarget;
  button.disabled = true;
  try {
    await demo.setPaused(!await demo.isPaused());
    await updateBrokerButton();
    await refresh();
  } catch (error) {
    showOperation(error.message, true);
  } finally {
    button.disabled = false;
  }
});

get("reset-demo").addEventListener("click", async () => {
  if (!await confirmAction("Restaurar demonstração?", "Os lotes e pedidos que você criou neste navegador serão apagados.", "Restaurar dados")) return;
  try {
    await demo.reset();
    filters.reset();
    get("operation").hidden = true;
    showStockNote("Dados iniciais restaurados.");
    await updateBrokerButton();
    await refresh();
  } catch (error) {
    showOperation(error.message, true);
  }
});

get("stock-race").addEventListener("click", async event => {
  const button = event.currentTarget;
  button.disabled = true;
  try {
    const result = await demo.runStockRace();
    filters.reset();
    pickingFilters.reset();
    const approved = result.orders.filter(order => order.accepted).length;
    get("race-summary").textContent = approved + " de 2 pedidos conseguiram reservar as últimas " +
      result.boxes + " caixas do lote " + result.batch + ". Saldo final: " + result.available + ".";
    get("race-orders").replaceChildren(...result.orders.map(order =>
      element("li", order.name + " · " + (order.accepted ? "Reserva registrada" : order.reason))));
    get("race-result").showModal();
    await refresh();
  } catch (error) {
    showOperation(error.message, true);
  } finally {
    button.disabled = false;
  }
});

start();
setInterval(() => {
  if (!document.hidden && !get("workspace").hidden) {
    loadOperations();
    if (demo) updateBrokerButton().catch(() => {});
  }
}, 3000);

