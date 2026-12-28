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

async function api(path, options) {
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
  controls.append(action("Reservar", () => openReserve(lot), lot.availableBoxes === 0));
  row.append(description, element("td", lot.batch, "code"), element("td", lot.tone),
    element("td", lot.caliber), element("td", lot.location),
    element("td", integer.format(lot.availableBoxes) + " de " + integer.format(lot.totalBoxes)), controls);
  return row;
}

const labels = { queued: "Aguardando envio", ready: "A separar", collected: "Separado" };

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
async function loadOperations() {
  if (refreshInFlight) return;
  refreshInFlight = true;
  try {
    const [summary, reservations] = await Promise.all([api("/summary"), api("/reservations")]);
    for (const metric of ["lots", "available", "pending", "picking"]) {
      get("metric-" + metric).textContent = integer.format(summary[metric]);
    }
    const snapshot = JSON.stringify(reservations);
    if (snapshot !== lastRows) {
      get("picking").replaceChildren(...(reservations.length ? reservations.map(pickingRow)
        : [emptyRow(6, "As reservas aparecerão aqui.")]));
      lastRows = snapshot;
    }
  } catch (_) {
    lastRows = undefined;
    get("picking").replaceChildren(emptyRow(6, "Erro ao consultar a expedição. Tente atualizar."));
  } finally {
    refreshInFlight = false;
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
get("refresh").addEventListener("click", () => Promise.all([loadStock(), loadOperations()]));
get("close").addEventListener("click", () => dialog.close());
dialog.addEventListener("cancel", (event) => {
  if (get("close").disabled) event.preventDefault();
});
loadStock();
loadOperations();
setInterval(() => {
  if (!document.hidden) loadOperations();
}, 3000);

