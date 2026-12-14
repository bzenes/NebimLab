import { connectOrderDraft } from "./order-draft.js";
import { goToLogin, send, signOut } from "./session.js";

const layout = document.querySelector("#order-layout");
const notice = document.querySelector("#order-page-feedback");
const filter = document.querySelector("#order-filter");
const recent = document.querySelector("#recent-orders");
const listStatus = document.querySelector("#order-list-status");
const more = document.querySelector("#more-orders");
const detail = document.querySelector("#order-details");
const heading = document.querySelector("#order-detail-heading");
const detailFeedback = document.querySelector("#detail-feedback");
const detailRows = document.querySelector("#order-detail-rows");
const badge = document.querySelector("#detail-badge");
const actions = document.querySelector("#order-actions");
const cancel = document.querySelector("#cancel-order");
const fulfill = document.querySelector("#fulfill-order");
const confirm = document.querySelector("#confirm-order-action");
const logout = document.querySelector("#order-logout");
const newOrder = document.querySelector("#new-order");
const date = new Intl.DateTimeFormat("tr-TR", { dateStyle: "medium", timeStyle: "short" });
const price = new Intl.NumberFormat("tr-TR", { minimumFractionDigits: 2, maximumFractionDigits: 2 });
const statusNames = { Reserved: "Rezerve", Cancelled: "İptal edildi", Fulfilled: "Tamamlandı" };
const pageSize = 12;
let access;
let selected;
let summaries = [];
let cursor;
let activeList;
let activeDetail;
let busy = false;
let command;

function message(element, text = "", error = false) {
    element.textContent = text;
    element.dataset.error = String(error);
    element.hidden = !text;
}

function statusText(order) {
    return expired(order) ? "Süre doldu" : statusNames[order.status] ?? order.status;
}

function expired(order) {
    return order.status === "Reserved" && Date.parse(order.expiresAtUtc) <= Date.now();
}

function showStatus(element, order) {
    element.textContent = statusText(order);
    element.dataset.state = expired(order) ? "expired" : order.status.toLowerCase();
}

function renderList() {
    recent.replaceChildren();
    for (const order of summaries) {
        const button = document.createElement("button");
        button.type = "button";
        button.className = "order-row";
        if (order.id === selected?.id) {
            button.setAttribute("aria-current", "true");
        }
        const content = document.createElement("span");
        const name = document.createElement("strong");
        name.textContent = `Sipariş #${order.id}`;
        const description = document.createElement("small");
        description.textContent = `${date.format(new Date(order.createdAtUtc))} · ${order.itemCount} kalem`;
        content.append(name, description);
        const status = document.createElement("span");
        status.className = "status-badge";
        showStatus(status, order);
        button.append(content, status);
        button.addEventListener("click", () => selectOrder(order.id, true));
        recent.append(button);
    }
}

async function loadOrders(append = false) {
    activeList?.abort();
    const request = new AbortController();
    activeList = request;
    const query = new URLSearchParams({ pageSize: pageSize + 1 });
    if (filter.value) query.set("status", filter.value);
    if (append && cursor != null) query.set("beforeId", cursor);
    if (!append) {
        summaries = [];
        cursor = undefined;
        recent.replaceChildren();
        more.parentElement.hidden = true;
    }
    more.disabled = true;
    message(listStatus, "Siparişler yükleniyor…");
    try {
        const response = await send(`/api/orders?${query}`, { signal: request.signal });
        if (request.signal.aborted) return;
        if (response.status === 401) return goToLogin("expired");
        if (!response.ok) throw new Error("Order list unavailable.");
        const orders = await response.json();
        if (request.signal.aborted) return;
        const page = orders.slice(0, pageSize);
        summaries.push(...page);
        cursor = page.at(-1)?.id;
        more.parentElement.hidden = orders.length <= pageSize;
        renderList();
        message(listStatus, summaries.length === 0 ? "Bu durum için sipariş bulunamadı." : "");
    } catch {
        if (!request.signal.aborted) message(listStatus, "Sipariş listesi alınamadı.", true);
    } finally {
        if (!request.signal.aborted) more.disabled = false;
    }
}

function updateActions() {
    const reserved = selected?.status === "Reserved";
    cancel.hidden = !reserved || !access.canPlaceOrders;
    fulfill.hidden = !reserved || !access.canFulfillOrders || expired(selected);
    actions.hidden = cancel.hidden && fulfill.hidden;
    cancel.disabled = busy;
    fulfill.disabled = busy;
}

function renderDetail(order) {
    selected = order;
    heading.textContent = `Sipariş #${order.id}`;
    showStatus(badge, order);
    badge.hidden = false;
    detail.hidden = false;
    document.querySelector("#order-created").textContent = date.format(new Date(order.createdAtUtc));
    document.querySelector("#order-expires").textContent = date.format(new Date(order.expiresAtUtc));
    detailRows.replaceChildren();
    for (const item of order.items) {
        const row = detailRows.insertRow();
        row.insertCell().textContent = `Ürün #${item.productId}`;
        const quantity = row.insertCell();
        quantity.className = "numeric";
        quantity.textContent = item.quantity;
        const unitPrice = row.insertCell();
        unitPrice.className = "numeric";
        unitPrice.textContent = price.format(item.unitPrice);
    }
    message(detailFeedback, expired(order) ? "Rezervasyon süresi doldu. İptal işlemi stoğu geri verir." : "");
    updateActions();
    renderList();
}

async function selectOrder(id, reveal = false) {
    if (busy) return;
    activeDetail?.abort();
    const request = new AbortController();
    activeDetail = request;
    selected = undefined;
    renderList();
    detail.hidden = true;
    actions.hidden = true;
    badge.hidden = true;
    message(detailFeedback, "Sipariş yükleniyor…");
    window.history.replaceState(null, "", `?id=${id}`);
    try {
        const response = await send(`/api/orders/${id}`, { signal: request.signal });
        if (request.signal.aborted) return;
        if (response.status === 401) return goToLogin("expired");
        if (response.status === 404) {
            heading.textContent = "Sipariş ayrıntısı";
            message(detailFeedback, "Sipariş bulunamadı.", true);
            return;
        }
        if (!response.ok) throw new Error("Order unavailable.");
        const order = await response.json();
        if (request.signal.aborted) return;
        renderDetail(order);
        if (reveal && window.matchMedia("(max-width: 880px)").matches) {
            heading.scrollIntoView({ block: "start" });
        }
    } catch {
        if (!request.signal.aborted) message(detailFeedback, "Sipariş ayrıntısı alınamadı.", true);
    }
}

async function changeStatus() {
    const action = command;
    const id = selected.id;
    busy = true;
    updateActions();
    message(detailFeedback, "İşlem kaydediliyor…");
    try {
        const response = await send(`/api/orders/${id}/${action}`, { method: "POST" });
        if (response.status === 401) return goToLogin("expired");
        if (!response.ok) {
            const problem = await response.json().catch(() => null);
            message(detailFeedback, problem?.detail || "Sipariş durumu değiştirilemedi.", true);
            return;
        }
        renderDetail(await response.json());
        await loadOrders();
        message(detailFeedback, action === "cancel" ? "Rezervasyon iptal edildi." : "Sipariş tamamlandı.");
    } catch {
        message(detailFeedback, "İşlem sonucu doğrulanamadı. Siparişi yeniden açıp durumunu kontrol et.", true);
    } finally {
        busy = false;
        updateActions();
    }
}

function ask(action) {
    command = action;
    const cancelling = action === "cancel";
    document.querySelector("#confirm-order-title").textContent = cancelling ? "Rezervasyonu iptal et" : "Siparişi tamamla";
    document.querySelector("#confirm-order-message").textContent = cancelling
        ? `Sipariş #${selected.id} iptal edilecek ve ayrılan stok kullanılabilir bakiyeye dönecek.`
        : `Sipariş #${selected.id} tamamlanacak ve ayrılan stok tüketilecek.`;
    document.querySelector("#confirm-order-button").textContent = cancelling ? "İptali onayla" : "Tamamlamayı onayla";
    confirm.returnValue = "dismiss";
    confirm.showModal();
}

filter.addEventListener("change", () => loadOrders());
more.addEventListener("click", () => loadOrders(true));
cancel.addEventListener("click", () => ask("cancel"));
fulfill.addEventListener("click", () => ask("fulfill"));
confirm.addEventListener("close", () => {
    if (confirm.returnValue === "confirm") changeStatus();
});
logout.addEventListener("click", async () => {
    logout.disabled = true;
    try { await signOut(); }
    catch {
        message(notice, "Çıkış yapılamadı. Tekrar dene.", true);
        logout.disabled = false;
    }
});

async function start() {
    try {
        const session = await send("/api/panel/session");
        if (session.status === 401) return goToLogin();
        if (!session.ok) throw new Error("Session unavailable.");
        access = await session.json();
        const connection = document.querySelector("#order-session");
        connection.textContent = access.userName ?? "";
        connection.dataset.connected = "true";
        logout.hidden = false;
        if (!access.canReadOrders) {
            message(notice, "Bu hesabın siparişleri görme yetkisi yok.", true);
            return;
        }
        layout.hidden = false;
        document.querySelector("#admin-link").hidden = !access.canWrite;
        newOrder.hidden = !access.canPlaceOrders;
        if (access.canPlaceOrders) {
            const draft = connectOrderDraft({
                userName: access.userName ?? "local",
                onSaved(order) {
                    activeDetail?.abort();
                    filter.value = "";
                    window.history.replaceState(null, "", `?id=${order.id}`);
                    renderDetail(order);
                    message(notice, `Sipariş #${order.id} kaydedildi.`);
                    loadOrders();
                }
            });
            newOrder.addEventListener("click", () => draft.open());
            if (draft.hasPending()) draft.open();
        }
        const id = new URLSearchParams(window.location.search).get("id");
        const validId = /^[1-9]\d{0,18}$/.test(id ?? "") && BigInt(id) <= 9223372036854775807n;
        await Promise.all([loadOrders(), validId ? selectOrder(id) : null]);
        window.setInterval(() => {
            recent.querySelectorAll(".status-badge").forEach((item, index) => showStatus(item, summaries[index]));
            if (selected && !detail.hidden) {
                showStatus(badge, selected);
                updateActions();
            }
        }, 1000);
    } catch {
        message(notice, "Sipariş ekranı açılmadı. Yerel API’yi kontrol et.", true);
    } finally {
        document.body.classList.remove("checking-session");
    }
}

start();
