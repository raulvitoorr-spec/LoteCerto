"use strict";
(() => {
  const initial = [
    ["0001", "URB-9090", "Urban Cinza 90 × 90", "LT-26041", "T02", "C04", "A · 02 · 03", 24],
    ["0002", "URB-9090", "Urban Cinza 90 × 90", "LT-26058", "T03", "C04", "A · 02 · 04", 36],
    ["0003", "URB-9090", "Urban Cinza 90 × 90", "LT-26063", "T02", "C05", "A · 03 · 01", 18],
    ["0004", "ARE-6060", "Areia Natural 60 × 60", "LT-26055", "T01", "C03", "B · 01 · 02", 48],
    ["0005", "TER-3060", "Terra Queimada 30 × 60", "LT-26072", "T04", "C02", "C · 04 · 01", 12]
  ];

  function newWorkspace() {
    return {
      lots: initial.map(([id, sku, product, batch, tone, caliber, location, boxes]) => ({
        id: "63000000-0000-4000-8000-00000000" + id, sku, product, batch, tone, caliber,
        location, totalBoxes: boxes, availableBoxes: boxes, openingBoxes: boxes, createdAt: null
      })),
      reservations: [], receipts: [], paused: false
    };
  }

  const database = new Promise((resolve, reject) => {
    const request = indexedDB.open("lotecerto-demo", 1);
    request.onupgradeneeded = () => request.result.createObjectStore("workspace");
    request.onsuccess = () => {
      request.result.onversionchange = () => request.result.close();
      resolve(request.result);
    };
    request.onerror = () => reject(new Error("O navegador não conseguiu abrir o armazenamento da demonstração."));
    request.onblocked = () => reject(new Error("Feche outras abas do LoteCerto e abra a demonstração novamente."));
  });

  // A single IndexedDB write transaction serializes mutations across all tabs on this device.
  async function change(action) {
    const db = await database;
    return new Promise((resolve, reject) => {
      const tx = db.transaction("workspace", "readwrite");
      const store = tx.objectStore("workspace");
      const request = store.get("stock");
      let result;
      let failure;
      request.onsuccess = () => {
        try {
          const stock = request.result ?? newWorkspace();
          if (!stock.paused) {
            const now = Date.now();
            for (const order of stock.reservations) {
              if (order.status === "queued" && order.readyAfter <= now) order.status = "ready";
            }
          }
          result = action(stock);
          store.put(stock, "stock");
        } catch (error) {
          failure = error;
          tx.abort();
        }
      };
      tx.oncomplete = () => resolve(result);
      tx.onabort = () => reject(failure ?? new Error("Não foi possível salvar os dados neste navegador."));
    });
  }

  const normal = value => String(value ?? "").trim().toUpperCase();
  const validKey = value => typeof value === "string" && /^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i.test(value)
    && value !== "00000000-0000-0000-0000-000000000000";
  const validBoxes = boxes => Number.isInteger(boxes) && boxes > 0 && boxes <= 2147483647;
  const validText = (value, length) => typeof value === "string" && value.length > 0 && value.length <= length;
  const now = () => new Date().toISOString();
  const fail = message => { throw new Error(message); };

  function getLot(stock, id) {
    return stock.lots.find(lot => lot.id === id) ?? fail("Lote não encontrado.");
  }

  function createLot(stock, body) {
    const sku = normal(body.sku), batch = normal(body.batch), tone = normal(body.tone), caliber = normal(body.caliber);
    const product = String(body.product ?? "").trim(), location = String(body.location ?? "").trim();
    if (!validText(sku, 32) || !validText(batch, 32) || !validText(tone, 16) ||
        !validText(caliber, 16) || !validText(product, 100) || !validText(location, 32) || !validBoxes(body.boxes)) {
      fail("Preencha a identificação, o endereço e a quantidade do lote.");
    }
    if (stock.lots.some(lot => lot.sku === sku && lot.batch === batch)) fail("Já existe um lote com essa referência e esse número.");
    const lot = { id: crypto.randomUUID(), sku, batch, tone, caliber, product, location,
      openingBoxes: body.boxes, totalBoxes: body.boxes, availableBoxes: body.boxes, createdAt: now(), createdBy: "Visitante" };
    stock.lots.push(lot);
    return lot;
  }

  function receive(stock, id, body, key) {
    const reference = normal(body.reference);
    if (!validKey(key) || !validBoxes(body.boxes) || !validText(reference, 40)) fail("Informe o documento e a quantidade de caixas.");
    const previous = stock.receipts.find(receipt => receipt.id === key);
    if (previous) {
      if (previous.lotId !== id || previous.reference !== reference || previous.boxes !== body.boxes) {
        fail("A chave já foi utilizada para outra entrada.");
      }
      return previous;
    }
    const lot = getLot(stock, id);
    if (!validBoxes(lot.totalBoxes + body.boxes)) fail("A entrada ultrapassa o limite de caixas do lote.");
    const receipt = { id: key, lotId: id, reference, boxes: body.boxes, createdAt: now() };
    stock.receipts.push(receipt);
    lot.totalBoxes += body.boxes;
    lot.availableBoxes += body.boxes;
    return receipt;
  }

  function reserve(stock, body, key) {
    const orderNumber = normal(body.orderNumber);
    if (!validKey(key) || !validBoxes(body.boxes) || !/^[A-Z0-9_/-]{1,40}$/.test(orderNumber)) {
      fail("Informe um número de pedido válido e uma quantidade positiva.");
    }
    const previous = stock.reservations.find(order => order.id === key);
    if (previous) {
      if (previous.lotId !== body.lotId || previous.orderNumber !== orderNumber || previous.boxes !== body.boxes) {
        fail("A chave já foi utilizada para uma reserva diferente.");
      }
      return previous;
    }
    const lot = getLot(stock, body.lotId);
    if (lot.availableBoxes < body.boxes) fail("O lote não tem caixas suficientes.");
    const order = { id: key, lotId: lot.id, orderNumber, boxes: body.boxes, createdAt: now(),
      readyAfter: Date.now() + 1200, status: "queued" };
    stock.reservations.push(order);
    lot.availableBoxes -= order.boxes;
    return order;
  }

  function transition(stock, order, action) {
    if (action === "cancel") {
      if (order.status === "cancelled") return null;
      if (order.status === "collected") fail("Uma reserva já separada não pode ser cancelada.");
      getLot(stock, order.lotId).availableBoxes += order.boxes;
      order.status = "cancelled";
      order.cancelledAt = now();
      return null;
    }
    if (order.status === "collected") return null;
    if (order.status === "cancelled") fail("Uma reserva cancelada não pode ser separada.");
    if (order.status !== "ready") fail("A expedição ainda não recebeu a tarefa de separação.");
    order.status = "collected";
    order.collectedAt = now();
    return null;
  }

  function view(stock, order) {
    const lot = getLot(stock, order.lotId);
    return { ...order, sku: lot.sku, batch: lot.batch,
      location: ["ready", "collected"].includes(order.status) ? lot.location : null };
  }

  function summary(stock) {
    return {
      lots: stock.lots.length,
      available: stock.lots.reduce((total, lot) => total + lot.availableBoxes, 0),
      pending: stock.reservations.filter(order => order.status === "queued").length,
      picking: stock.reservations.filter(order => order.status === "ready").length
    };
  }

  function history(stock, lot) {
    const movements = stock.receipts.filter(receipt => receipt.lotId === lot.id)
      .map(receipt => ({ kind: "receipt", reference: receipt.reference, boxes: receipt.boxes, at: receipt.createdAt, actor: "Visitante" }));
    for (const order of stock.reservations.filter(order => order.lotId === lot.id)) {
      movements.push({ kind: "reserved", reference: order.orderNumber, boxes: -order.boxes, at: order.createdAt, actor: "Visitante" });
      if (order.cancelledAt) movements.push({ kind: "cancelled", reference: order.orderNumber, boxes: order.boxes, at: order.cancelledAt, actor: "Visitante" });
      if (order.collectedAt) movements.push({ kind: "collected", reference: order.orderNumber, boxes: 0, at: order.collectedAt, actor: "Visitante" });
    }
    movements.sort((a, b) => b.at.localeCompare(a.at));
    return { movements: movements.slice(0, 50), openingBoxes: lot.openingBoxes, openedAt: lot.createdAt, openedBy: lot.createdBy };
  }

  function listLots(stock, query) {
    const page = Number(query.get("page") ?? 1);
    const filters = ["sku", "tone", "caliber", "batch"].map(key => [key, normal(query.get(key))]);
    if (!Number.isInteger(page) || page < 1 || page > 10000 || filters.some(([, value]) => value.length > 32)) {
      fail("Filtro ou página inválida.");
    }
    return stock.lots.filter(lot => filters.every(([key, value]) => !value || lot[key] === value))
      .sort((a, b) => a.sku.localeCompare(b.sku) || a.batch.localeCompare(b.batch)).slice((page - 1) * 50, page * 50);
  }

  function request(path, options) {
    const [route, search] = path.split("?");
    const [, type, id, action] = route.split("/");
    const method = options?.method ?? "GET";
    const body = options?.body ? JSON.parse(options.body) : {};
    const key = options?.headers?.["Idempotency-Key"];
    if (route === "/session") return Promise.resolve({ required: false, user: null, token: null });

    return change(stock => {
      if (method === "GET") {
        if (type === "summary") return summary(stock);
        if (type === "lots" && !id) return listLots(stock, new URLSearchParams(search));
        if (type === "lots" && action === "history") return history(stock, getLot(stock, id));
        if (type === "lots" && id) return getLot(stock, id);
        if (type === "reservations" && !id) {
          const query = new URLSearchParams(search);
          const page = Number(query.get("page") ?? 1);
          const orderNumber = normal(query.get("orderNumber"));
          const status = query.get("status");
          if (!Number.isInteger(page) || page < 1 || page > 10000 || orderNumber.length > 40 ||
              (status && !["queued", "ready", "collected", "cancelled"].includes(status))) fail("Filtro ou página inválida.");
          return stock.reservations.filter(order => (!orderNumber || order.orderNumber === orderNumber) &&
              (!status || order.status === status)).sort((a, b) => b.createdAt.localeCompare(a.createdAt))
            .slice((page - 1) * 30, page * 30).map(order => view(stock, order));
        }
      }
      if (method === "POST" && type === "lots" && !id) return createLot(stock, body);
      if (method === "POST" && type === "lots" && action === "receipts") return receive(stock, id, body, key);
      if (method === "POST" && type === "reservations" && !id) return reserve(stock, body, key);
      if (type === "reservations" && id) {
        const order = stock.reservations.find(item => item.id === id) ?? fail("Reserva não encontrada.");
        if (method === "GET") return view(stock, order);
        if (method === "POST" && ["collect", "cancel"].includes(action)) return transition(stock, order, action);
      }
      return fail("Operação indisponível na demonstração.");
    });
  }

  async function runStockRace() {
    const tag = crypto.randomUUID().slice(0, 8).toUpperCase();
    const boxes = 6;
    const lot = await change(stock => createLot(stock, {
      sku: "DEMO-9090", batch: "DISPUTA-" + tag, product: "Lote para teste de concorrência",
      tone: "T01", caliber: "C01", location: "DEMO", boxes
    }));
    const names = ["OBRA-A-" + tag, "OBRA-B-" + tag];
    const orders = await Promise.all(names.map(async name => {
      try {
        await change(stock => reserve(stock, { lotId: lot.id, orderNumber: name, boxes }, crypto.randomUUID()));
        return { name, accepted: true };
      } catch (error) {
        return { name, accepted: false, reason: error.message };
      }
    }));
    const current = await change(stock => getLot(stock, lot.id));
    return { orders, boxes, batch: lot.batch, available: current.availableBoxes };
  }

  window.loteCertoDemo = Object.freeze({
    request,
    isPaused: () => change(stock => stock.paused),
    setPaused: paused => change(stock => { stock.paused = paused; }),
    runStockRace,
    reset: () => change(stock => Object.assign(stock, newWorkspace()))
  });
})();

