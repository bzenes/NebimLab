import { goToLogin, send } from "./session.js";

const categoryFilter = document.querySelector("#category-filter");
const categoryField = document.querySelector("#product-category");
const categoryDialog = document.querySelector("#category-dialog");
const categoryForm = document.querySelector("#category-form");
const categoryFeedback = document.querySelector("#category-feedback");
const stockDialog = document.querySelector("#stock-dialog");
const stockForm = document.querySelector("#stock-form");
const productLabel = document.querySelector("#stock-product");
const movementRows = document.querySelector("#movement-rows");
const movementStatus = document.querySelector("#movement-status");
const movementFeedback = document.querySelector("#movement-feedback");
const moreButton = document.querySelector("#more-movements");
const number = new Intl.NumberFormat("tr-TR");
const time = new Intl.DateTimeFormat("tr-TR", { dateStyle: "medium", timeStyle: "short" });
const sources = {
    OpeningBalance: "Açılış stoğu",
    ProductUpdate: "Ürün güncellemesi",
    Manual: "Manuel hareket",
    OrderReservation: "Sipariş rezervasyonu",
    OrderCancellation: "Rezervasyon iadesi"
};
const pageSize = 20;
let categoryNames = new Map();

export async function refreshCategories(signal) {
    const response = await send("/api/categories", { signal });
    if (response.status === 401) {
        goToLogin("expired");
        return false;
    }
    if (!response.ok) {
        throw new Error("Categories unavailable.");
    }
    const categories = await response.json();
    if (signal?.aborted) {
        return false;
    }
    categoryNames = new Map(categories.map(category => [category.id, category.name]));
    for (const [field, placeholder] of [[categoryFilter, "Tümü"], [categoryField, "Kategorisiz"]]) {
        const previousValue = field.value;
        const options = categories.map(category => new Option(category.name, category.id));
        field.replaceChildren(new Option(placeholder, ""), ...options);
        if (categoryNames.has(Number(previousValue))) {
            field.value = previousValue;
        }
    }
    return true;
}

export function categoryLabel(categoryId) {
    return categoryId == null ? "—" : (categoryNames.get(categoryId) ?? `#${categoryId}`);
}

function feedback(element, message = "", error = false) {
    element.textContent = message;
    element.dataset.error = String(error);
    element.hidden = !message;
}

async function problemText(response, fallback) {
    const problem = await response.json().catch(() => null);
    return problem?.detail || Object.values(problem?.errors ?? {}).find(Array.isArray)?.[0] || fallback;
}

function bindDialog(dialog, isSaving) {
    for (const button of dialog.querySelectorAll("[data-close]")) {
        button.addEventListener("click", () => {
            if (!isSaving()) {
                dialog.close();
            }
        });
    }
    dialog.addEventListener("cancel", event => {
        if (isSaving()) {
            event.preventDefault();
        }
    });
}

export function connectInventory({ categorySaved, stockChanged }) {
    let creatingCategory = false;
    let savingStock = false;
    let activeHistory;
    let product;
    let beforeId;

    bindDialog(categoryDialog, () => creatingCategory);
    bindDialog(stockDialog, () => savingStock);
    stockDialog.addEventListener("close", () => {
        if (!stockDialog.open) {
            activeHistory?.abort();
        }
    });

    document.querySelector("#new-category").addEventListener("click", () => {
        categoryForm.reset();
        feedback(categoryFeedback);
        categoryDialog.showModal();
        categoryForm.elements.name.focus();
    });

    categoryForm.addEventListener("submit", async event => {
        event.preventDefault();
        if (creatingCategory) {
            return;
        }
        const name = categoryForm.elements.name.value.trim();
        if (!name) {
            feedback(categoryFeedback, "Kategori adı zorunludur.", true);
            categoryForm.elements.name.focus();
            return;
        }
        creatingCategory = true;
        const submit = categoryForm.querySelector('[type="submit"]');
        submit.disabled = true;
        feedback(categoryFeedback, "Kategori ekleniyor…");
        try {
            const response = await send("/api/categories", {
                method: "POST", headers: { "Content-Type": "application/json" },
                body: JSON.stringify({ name })
            });
            if (response.status === 401) {
                goToLogin("expired");
            } else if (!response.ok) {
                feedback(categoryFeedback, await problemText(response, "Kategori eklenemedi."), true);
            } else {
                categoryDialog.close();
                categorySaved(name);
            }
        } catch {
            feedback(categoryFeedback, "Kayıt sonucu doğrulanamadı. Kategori listesini kontrol et.", true);
        } finally {
            creatingCategory = false;
            submit.disabled = false;
        }
    });

    async function loadMovements(append = false) {
        activeHistory?.abort();
        const request = new AbortController();
        activeHistory = request;
        const query = new URLSearchParams({ pageSize: pageSize + 1 });
        if (append && beforeId != null) {
            query.set("beforeId", beforeId);
        }
        if (!append) {
            beforeId = undefined;
            moreButton.hidden = true;
            movementRows.replaceChildren();
        }
        moreButton.disabled = true;
        feedback(movementStatus, "Hareketler yükleniyor…");

        try {
            const response = await send(`/api/products/${product.id}/stock-movements?${query}`, { signal: request.signal });
            if (request.signal.aborted) {
                return;
            }
            if (response.status === 401) {
                goToLogin("expired");
                return;
            }
            if (!response.ok) {
                const message = await problemText(response, "Stok geçmişi alınamadı.");
                if (!request.signal.aborted) {
                    feedback(movementStatus, message, true);
                }
                return;
            }
            const movements = await response.json();
            if (request.signal.aborted) {
                return;
            }
            const items = movements.slice(0, pageSize);
            for (const movement of items) {
                const row = movementRows.insertRow();
                const label = row.insertCell();
                label.textContent = sources[movement.source] ?? "Stok hareketi";
                const timestamp = document.createElement("small");
                const when = time.format(new Date(movement.occurredAtUtc));
                timestamp.textContent = when;
                if (movement.orderId != null) {
                    const order = document.createElement("a");
                    order.href = `/panel/orders.html?id=${movement.orderId}`;
                    order.textContent = `Sipariş #${movement.orderId}`;
                    timestamp.append(" · ", order);
                }
                label.append(timestamp);
                const delta = row.insertCell();
                delta.className = movement.quantityDelta > 0 ? "numeric stock-positive" : "numeric movement-out";
                delta.textContent = (movement.quantityDelta > 0 ? "+" : "") + number.format(movement.quantityDelta);
                const balance = row.insertCell();
                balance.className = "numeric";
                balance.textContent = number.format(movement.balanceAfter);
            }
            beforeId = items.at(-1)?.id;
            moreButton.hidden = movements.length <= pageSize;
            feedback(movementStatus, !append && items.length === 0 ? "Bu ürünün stok hareketi yok." : "");
        } catch {
            if (!request.signal.aborted) {
                feedback(movementStatus, "Stok geçmişi alınamadı.", true);
            }
        } finally {
            if (!request.signal.aborted) {
                moreButton.disabled = false;
            }
        }
    }

    stockForm.addEventListener("submit", async event => {
        event.preventDefault();
        if (savingStock) {
            return;
        }
        const data = new FormData(stockForm);
        const quantityDelta = Number(data.get("direction")) * Number(data.get("quantity"));
        savingStock = true;
        const submit = stockForm.querySelector('[type="submit"]');
        submit.disabled = true;
        feedback(movementFeedback, "Stok hareketi kaydediliyor…");
        try {
            const response = await send(`/api/products/${product.id}/stock-movements`, {
                method: "POST", headers: { "Content-Type": "application/json" },
                body: JSON.stringify({ quantityDelta })
            });
            if (response.status === 401) {
                goToLogin("expired");
            } else if (!response.ok) {
                feedback(movementFeedback, await problemText(response, "Stok hareketi kaydedilemedi."), true);
            } else {
                const saved = await response.json();
                productLabel.textContent = `${product.name} · Stok ${number.format(saved.balanceAfter)}`;
                stockForm.reset();
                feedback(movementFeedback, "Stok hareketi kaydedildi.");
                stockChanged();
                await loadMovements();
            }
        } catch {
            feedback(movementFeedback, "Kayıt sonucu doğrulanamadı. Tekrar denemeden önce stok geçmişini kontrol et.", true);
        } finally {
            savingStock = false;
            submit.disabled = false;
        }
    });

    moreButton.addEventListener("click", () => loadMovements(true));
    return {
        openStock(selected) {
            product = selected;
            beforeId = null;
            stockForm.reset();
            feedback(movementFeedback);
            moreButton.hidden = true;
            productLabel.textContent = `${product.name} · Stok ${number.format(product.stockQuantity)}`;
            stockDialog.showModal();
            loadMovements();
        }
    };
}
