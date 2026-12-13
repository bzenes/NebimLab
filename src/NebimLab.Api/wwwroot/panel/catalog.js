import { createProductEditor } from "./product-editor.js";
import { goToLogin, readSessionForm, send } from "./session.js";

const logoutButton = document.querySelector("#logout");
const connectionStatus = document.querySelector("#connection-status");
const filterForm = document.querySelector("#filters");
const pageSize = document.querySelector("#page-size");
const previousButton = document.querySelector("#previous");
const nextButton = document.querySelector("#next");
const rows = document.querySelector("#rows");
const tableStatus = document.querySelector("#table-status");
const results = document.querySelector("#results");
const newProductButton = document.querySelector("#new-product");
const actionsHeading = document.querySelector("#actions-heading");
const catalogFeedback = document.querySelector("#catalog-feedback");

const number = new Intl.NumberFormat("tr-TR");
const price = new Intl.NumberFormat("tr-TR", { minimumFractionDigits: 2, maximumFractionDigits: 2 });
let canWrite = false;
let accessResolved = false;
let userName;
let currentPage = 1;
let activeRequest;
let appliedFilters = readFilters();

function readFilters() {
    const query = new URLSearchParams();
    for (const [name, value] of new FormData(filterForm)) {
        if (value.trim()) {
            query.set(name, value.trim());
        }
    }
    return query;
}

function setSession(connected) {
    const role = canWrite ? "Yönetici" : "Salt okunur";
    connectionStatus.textContent = connected ? [userName, role].filter(Boolean).join(" · ") : "Oturum kapalı";
    connectionStatus.dataset.connected = String(connected);
    logoutButton.hidden = !connected;
    newProductButton.hidden = !connected || !canWrite;
    actionsHeading.hidden = !connected || !canWrite;
}

function setStatus(message, isError = false) {
    tableStatus.textContent = message;
    tableStatus.dataset.error = String(isError);
    tableStatus.hidden = message.length === 0;
}

function clearResults() {
    rows.replaceChildren();
    results.textContent = "—";
    previousButton.disabled = true;
    nextButton.disabled = true;
}

function cell(text, className) {
    const element = document.createElement("td");
    element.textContent = text;
    if (className) {
        element.className = className;
    }
    return element;
}

function renderProducts(products) {
    const fragment = document.createDocumentFragment();
    for (const product of products) {
        const row = document.createElement("tr");
        const name = cell(product.name);
        const id = document.createElement("small");
        id.textContent = `#${product.id}`;
        name.append(id);
        row.append(name, cell(product.barcode, "barcode"), cell(price.format(product.price), "numeric"),
            cell(number.format(product.stockQuantity), product.stockQuantity > 0 ? "numeric stock-positive" : "numeric"),
            cell(product.categoryId ?? "—", "numeric"));
        if (canWrite) {
            const actions = cell("", "row-actions");
            const edit = document.createElement("button");
            edit.type = "button";
            edit.className = "table-action";
            edit.textContent = "Düzenle";
            edit.setAttribute("aria-label", `${product.name} ürününü düzenle`);
            edit.addEventListener("click", () => editor.open(product.id));
            actions.append(edit);
            row.append(actions);
        }
        fragment.append(row);
    }
    rows.replaceChildren(fragment);
}

function showRequestError(response) {
    if (response.status === 401) {
        goToLogin(accessResolved ? "expired" : undefined);
        return;
    }
    if (response.status === 403) {
        setStatus("Bu hesabın ürün kataloğunu okuma yetkisi yok.", true);
        return;
    }
    const traceId = response.headers.get("X-Trace-Id");
    const message = `Ürünler yüklenemedi (HTTP ${response.status}).`;
    setStatus(traceId ? `${message} İz kimliği: ${traceId}` : message, true);
}

async function loadProducts(page) {
    activeRequest?.abort();
    const request = new AbortController();
    activeRequest = request;
    clearResults();
    setStatus("Ürünler yükleniyor…");

    const query = new URLSearchParams(appliedFilters);
    query.set("page", page);
    query.set("pageSize", pageSize.value);

    try {
        if (!accessResolved) {
            const permissions = await send("/api/panel/session", { signal: request.signal });
            if (request.signal.aborted) {
                return;
            }
            if (!permissions.ok) {
                showRequestError(permissions);
                return;
            }
            const access = await permissions.json();
            if (request.signal.aborted) {
                return;
            }
            canWrite = access.canWrite === true;
            userName = access.userName;
            accessResolved = true;
            setSession(true);
        }

        const response = await send(`/api/products?${query}`, { signal: request.signal });
        if (request.signal.aborted) {
            return;
        }
        if (!response.ok) {
            showRequestError(response);
            return;
        }

        const products = await response.json();
        if (request.signal.aborted) {
            return;
        }
        const totalHeader = response.headers.get("X-Total-Count");
        const total = Number(totalHeader);
        if (!Array.isArray(products) || totalHeader === null || !Number.isSafeInteger(total) || total < 0) {
            throw new Error("Unexpected catalog response.");
        }

        currentPage = page;
        const size = Number(pageSize.value);
        const start = (page - 1) * size;
        const pageCount = Math.max(1, Math.ceil(total / size));
        if (page > pageCount) {
            await loadProducts(pageCount);
            return;
        }
        renderProducts(products);
        setStatus(products.length === 0 ? "Bu filtrelerle eşleşen ürün yok." : "");
        results.textContent = products.length === 0
            ? `${number.format(total)} sonuç`
            : `${number.format(start + 1)}–${number.format(start + products.length)} / ${number.format(total)} sonuç`;
        previousButton.disabled = page <= 1;
        nextButton.disabled = page >= pageCount;
    } catch {
        if (!request.signal.aborted) {
            setStatus("Kataloğa ulaşılamadı. Yerel API’nin çalıştığını kontrol et ve tekrar dene.", true);
        }
    }
}

const editor = createProductEditor({
    send,
    onSaved(creating, name) {
        catalogFeedback.textContent = creating ? `${name} kataloğa eklendi.` : `${name} güncellendi.`;
        catalogFeedback.hidden = false;
        loadProducts(creating ? 1 : currentPage);
    },
    onExpired() {
        goToLogin("expired");
    }
});

newProductButton.addEventListener("click", () => editor.open());

logoutButton.addEventListener("click", async () => {
    logoutButton.disabled = true;
    try {
        const session = await readSessionForm();
        if (session.signedIn) {
            const response = await send("/api/panel/auth/logout", { method: "POST" });
            if (!response.ok) {
                throw new Error("Logout failed.");
            }
        }
        goToLogin();
    } catch {
        setStatus("Çıkış yapılamadı. Tekrar dene.", true);
        logoutButton.disabled = false;
    }
});

filterForm.addEventListener("submit", event => {
    event.preventDefault();
    appliedFilters = readFilters();
    loadProducts(1);
});

document.querySelector("#reset-filters").addEventListener("click", () => {
    filterForm.reset();
    appliedFilters = readFilters();
    loadProducts(1);
});

pageSize.addEventListener("change", () => loadProducts(1));
previousButton.addEventListener("click", () => loadProducts(currentPage - 1));
nextButton.addEventListener("click", () => loadProducts(currentPage + 1));

setSession(false);
loadProducts(1).finally(() => document.body.classList.remove("checking-session"));
