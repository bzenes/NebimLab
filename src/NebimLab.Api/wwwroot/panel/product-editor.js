export function createProductEditor({ send, onSaved, onArchived, onExpired }) {
    const dialog = document.querySelector("#product-dialog");
    const form = document.querySelector("#product-form");
    const title = document.querySelector("#editor-title");
    const context = document.querySelector("#editor-context");
    const feedback = document.querySelector("#editor-feedback");
    const close = document.querySelector("#close-editor");
    const cancel = document.querySelector("#cancel-editor");
    const archive = document.querySelector("#archive");
    const save = document.querySelector("#save-product");
    const fields = [...form.querySelectorAll("input, select")];
    let productId = null;
    let activeRead;
    let saving = false;
    let loaded = false;

    function showFeedback(message = "", error = false) {
        feedback.textContent = message;
        feedback.dataset.error = String(error);
        feedback.hidden = !message;
    }

    function fieldError(field, message = "") {
        const description = document.getElementById(field.getAttribute("aria-describedby"));
        description.textContent = message;
        description.hidden = !message;
        if (message) {
            field.setAttribute("aria-invalid", "true");
        } else {
            field.removeAttribute("aria-invalid");
        }
    }

    function setControls() {
        archive.hidden = productId === null || !loaded;
        archive.disabled = saving;
        save.disabled = !loaded || saving;
        cancel.disabled = saving;
        close.disabled = saving;
        for (const field of fields) {
            field.disabled = !loaded || saving;
        }
        save.textContent = saving ? "Kaydediliyor…" : productId === null ? "Ürünü ekle" : "Değişiklikleri kaydet";
    }

    async function open(id = null) {
        productId = id;
        activeRead?.abort();
        form.reset();
        fields.forEach(field => fieldError(field));
        loaded = id === null;
        title.textContent = loaded ? "Yeni ürün" : "Ürünü düzenle";
        context.textContent = loaded ? "" : `Kayıt #${id}`;
        context.hidden = loaded;
        showFeedback(loaded ? "" : "Ürün bilgileri yükleniyor…");
        setControls();
        dialog.showModal();
        if (loaded) {
            form.elements.name.focus();
            return;
        }

        const request = new AbortController();
        activeRead = request;
        try {
            const response = await send(`/api/products/${id}`, { signal: request.signal });
            if (request.signal.aborted) {
                return;
            }
            if (response.status === 401) {
                dialog.close();
                onExpired();
                return;
            }
            if (!response.ok) {
                showFeedback(response.status === 404 ? "Ürün artık katalogda bulunmuyor." : "Ürün bilgileri alınamadı.", true);
                return;
            }

            const product = await response.json();
            if (request.signal.aborted) {
                return;
            }
            for (const field of fields) {
                if (field.name === "categoryId" && product.categoryId != null &&
                    !Array.from(field.options).some(option => Number(option.value) === product.categoryId)) {
                    field.add(new Option(`Kategori #${product.categoryId}`, product.categoryId));
                }
                field.value = product[field.name] ?? "";
            }
            form.elements.price.value = String(product.price).replace(".", ",");
            loaded = true;
            showFeedback();
            setControls();
            form.elements.name.focus();
        } catch {
            if (!request.signal.aborted) {
                showFeedback("Ürün bilgileri alınamadı. Tekrar dene.", true);
            }
        }
    }

    function showValidation(errors) {
        const entries = Object.entries(errors ?? {});
        let firstError;
        for (const field of fields) {
            const entry = entries.find(([key]) => key.toLowerCase() === field.name.toLowerCase());
            if (Array.isArray(entry?.[1]) && typeof entry[1][0] === "string") {
                fieldError(field, entry[1][0]);
                firstError ??= field;
            }
        }
        return firstError;
    }

    form.addEventListener("submit", async event => {
        event.preventDefault();
        if (!loaded || saving) {
            return;
        }
        showFeedback();
        fields.forEach(field => fieldError(field));

        const formData = new FormData(form);
        const price = Number(formData.get("price").replace(",", "."));
        if (price < 0.01 || price > 999999999) {
            fieldError(form.elements.price, "Fiyat 0,01 ile 999.999.999 arasında olmalıdır.");
            form.elements.price.focus();
            return;
        }
        const payload = {
            name: formData.get("name").trim(),
            barcode: formData.get("barcode").trim(),
            price,
            stockQuantity: Number(formData.get("stockQuantity")),
            categoryId: formData.get("categoryId") ? Number(formData.get("categoryId")) : null
        };

        const creating = productId === null;
        saving = true;
        setControls();
        let invalidField;
        try {
            const response = await send(creating ? "/api/products" : `/api/products/${productId}`, {
                method: creating ? "POST" : "PUT",
                headers: { "Content-Type": "application/json" },
                body: JSON.stringify(payload)
            });
            if (response.status === 401) {
                dialog.close();
                onExpired();
                return;
            }
            if (!response.ok) {
                const problem = await response.json().catch(() => null);
                invalidField = showValidation(problem?.errors);
                const message = response.status === 403 ? "Ürün kaydetmek için Admin yetkisi gerekiyor." :
                    response.status === 404 ? "Ürün veya kategori bulunamadı." :
                        problem?.detail || (invalidField ? "İşaretli alanları kontrol et." : "Ürün kaydedilemedi.");
                showFeedback(message, true);
                return;
            }

            dialog.close();
            onSaved(creating, payload.name);
        } catch {
            showFeedback("Kayıt sonucu doğrulanamadı. Yeniden denemeden önce kataloğu kontrol et.", true);
        } finally {
            saving = false;
            setControls();
            invalidField?.focus();
        }
    });

    for (const field of fields) {
        field.addEventListener("input", () => {
            fieldError(field);
            if (feedback.dataset.error === "true") {
                showFeedback();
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
            activeRead?.abort();
        }
    });
    archive.addEventListener("click", async () => {
        if (!loaded || saving || !productId || !confirm("Ürün katalogdan kaldırılacak. Stok geçmişi korunacak. Arşivlensin mi?")) return;
        saving = true;
        setControls();
        try {
            const response = await send(`/api/products/${productId}`, { method: "DELETE" });
            if (response.status === 401) return onExpired();
            if (!response.ok) {
                showFeedback((await response.json()).detail || "Ürün arşivlenemedi.", true);
                return;
            }
            dialog.close();
            onArchived();
        } catch {
            showFeedback("İşlem doğrulanamadı. Kataloğu yenileyin.", true);
        } finally {
            saving = false;
            setControls();
        }
    });
    cancel.addEventListener("click", () => dialog.close());
    close.addEventListener("click", () => dialog.close());

    return { open };
}
