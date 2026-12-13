import { goToLogin, send } from "./session.js";

export function connectOrderDraft({ userName, onSaved }) {
    const dialog = document.querySelector("#order-dialog");
    const search = document.querySelector("#order-search");
    const searchStatus = document.querySelector("#order-search-status");
    const suggestions = document.querySelector("#order-suggestions");
    const form = document.querySelector("#order-draft");
    const rows = document.querySelector("#order-draft-rows");
    const status = document.querySelector("#order-draft-status");
    const submit = document.querySelector("#reserve-order");
    const storageKey = `nebimlab.order.pending.${userName.toLowerCase()}`;
    const items = new Map();
    let activeSearch;
    let saving = false;
    let pending = null;

    try {
        pending = JSON.parse(sessionStorage.getItem(storageKey));
        for (const item of pending?.items ?? []) {
            items.set(item.productId, item);
        }
    } catch {
        pending = null;
    }

    function storePending() {
        try {
            if (pending) {
                sessionStorage.setItem(storageKey, JSON.stringify(pending));
            } else {
                sessionStorage.removeItem(storageKey);
            }
        } catch {
            // The current dialog can still replay the request if browser storage is unavailable.
        }
    }

    function message(text = "", error = false) {
        status.textContent = text;
        status.dataset.error = String(error);
        status.hidden = !text;
    }

    function showDraft() {
        const locked = saving || pending !== null;
        rows.replaceChildren();
        search.hidden = locked;
        searchStatus.hidden = locked;
        suggestions.hidden = locked;
        submit.disabled = saving || items.size === 0;
        submit.textContent = saving ? "Rezervasyon yapılıyor…" : pending ? "Aynı isteği tekrar dene" : "Stoğu rezerve et";
        for (const item of items.values()) {
            const row = document.createElement("div");
            row.className = "draft-line";
            const name = document.createElement("strong");
            name.textContent = item.name;
            const quantity = document.createElement("input");
            quantity.type = "number";
            quantity.min = 1;
            quantity.max = item.stockQuantity;
            quantity.required = true;
            quantity.disabled = locked;
            quantity.value = item.quantity;
            quantity.setAttribute("aria-label", `${item.name} miktarı`);
            quantity.addEventListener("input", () => { item.quantity = quantity.valueAsNumber; });
            const remove = document.createElement("button");
            remove.type = "button";
            remove.className = "secondary";
            remove.textContent = "Çıkar";
            remove.disabled = locked;
            remove.setAttribute("aria-label", `${item.name} kalemini çıkar`);
            remove.addEventListener("click", () => {
                items.delete(item.productId);
                showDraft();
            });
            row.append(name, quantity, remove);
            rows.append(row);
        }
    }

    async function findProducts() {
        activeSearch?.abort();
        const request = new AbortController();
        activeSearch = request;
        suggestions.replaceChildren();
        searchStatus.textContent = "Ürünler aranıyor…";
        const query = new URLSearchParams({ name: search.elements.name.value.trim(), inStock: true, pageSize: 10, sortBy: "name" });
        try {
            const response = await send(`/api/products?${query}`, { signal: request.signal });
            if (response.status === 401) {
                goToLogin("expired");
                return;
            }
            if (!response.ok) {
                throw new Error("Product search failed.");
            }
            const products = await response.json();
            if (request.signal.aborted) {
                return;
            }
            searchStatus.textContent = products.length === 0 ? "Stokta eşleşen ürün bulunamadı." : "";
            for (const product of products) {
                const button = document.createElement("button");
                button.type = "button";
                button.className = "secondary draft-suggestion";
                button.textContent = `${product.name} · ${product.barcode} · Stok ${product.stockQuantity}`;
                button.addEventListener("click", () => {
                    if (!items.has(product.id) && items.size < 50) {
                        items.set(product.id, { productId: product.id, name: product.name, stockQuantity: product.stockQuantity, quantity: 1 });
                        message();
                    } else {
                        message(items.has(product.id) ? "Ürün zaten siparişte." : "Siparişe en fazla 50 ürün eklenebilir.", true);
                    }
                    showDraft();
                });
                suggestions.append(button);
            }
        } catch {
            if (!request.signal.aborted) {
                searchStatus.textContent = "Ürünler alınamadı. Tekrar ara.";
            }
        }
    }

    form.addEventListener("submit", async event => {
        event.preventDefault();
        if (saving || items.size === 0) {
            return;
        }
        pending ??= { key: crypto.randomUUID(), items: [...items.values()] };
        storePending();
        saving = true;
        message("");
        showDraft();
        try {
            const response = await send("/api/orders", {
                method: "POST",
                headers: { "Content-Type": "application/json", "Idempotency-Key": pending.key },
                body: JSON.stringify({ items: pending.items.map(({ productId, quantity }) => ({ productId, quantity })) })
            });
            if (response.status === 401) {
                goToLogin("expired");
                return;
            }
            if (response.ok) {
                const order = await response.json();
                pending = null;
                storePending();
                items.clear();
                dialog.close();
                onSaved(order);
                return;
            }
            if ([400, 403, 404, 409].includes(response.status)) {
                pending = null;
                storePending();
                const problem = await response.json().catch(() => null);
                message(problem?.detail || Object.values(problem?.errors ?? {}).find(Array.isArray)?.[0] ||
                    "Sipariş kaydedilemedi.", true);
                return;
            }
            throw new Error("Order result uncertain.");
        } catch {
            message("Sipariş sonucu doğrulanamadı. Aynı isteği tekrar dene.", true);
        } finally {
            saving = false;
            showDraft();
        }
    });

    search.addEventListener("submit", event => {
        event.preventDefault();
        findProducts();
    });
    for (const id of ["close-order", "close-draft"]) {
        document.querySelector(`#${id}`).addEventListener("click", () => {
            if (!saving) {
                dialog.close();
            }
        });
    }
    dialog.addEventListener("cancel", event => {
        if (saving) {
            event.preventDefault();
        }
    });
    dialog.addEventListener("close", () => {
        if (!dialog.open) {
            activeSearch?.abort();
        }
    });

    return {
        open() {
            message(pending ? "Önce önceki rezervasyon isteğinin sonucunu doğrula." : "");
            showDraft();
            dialog.showModal();
            if (!pending) {
                findProducts();
                search.elements.name.focus();
            }
        },
        hasPending() { return pending !== null; }
    };
}
