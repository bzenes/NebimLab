import { send, signOut, goToLogin } from "./session.js";

const byId = id => document.getElementById(id);
const base = "/api/panel/admin";
const users = base + "/users";
const categories = "/api/categories";
const dialog = byId("editor");
const number = new Intl.NumberFormat("tr-TR");
let activeUser;
let target;
let busy = false;

function element(tag, text) {
    const node = document.createElement(tag);
    node.textContent = text;
    return node;
}

async function request(path, method = "GET", body) {
    const result = await send(path, {
        method, body: JSON.stringify(body),
        headers: body ? { "Content-Type": "application/json" } : {}
    });
    if (result.status === 401) goToLogin("expired");
    if (result.status === 403) location.replace("/panel/");
    if (!result.ok) {
        const problem = await result.json().catch(() => ({}));
        throw new Error(problem.detail || "İşlem tamamlanamadı. Alanları ve yetkini kontrol et.");
    }
    if (result.status !== 204) return path.endsWith(".xlsx") ? result.blob() : result.json();
}

async function run(action) {
    if (busy) return;
    busy = true;
    byId("error").hidden = byId("notice").hidden = true;
    try {
        const message = await action();
        if (message) {
            byId("notice").className = "";
            byId("notice").textContent = message;
            byId("notice").hidden = false;
        }
    } catch (error) {
        const box = byId(dialog.open ? "error" : "notice");
        box.textContent = error.message;
        box.className = "bad";
        box.hidden = false;
    } finally {
        busy = false;
    }
}

function tiles(id, data) {
    byId(id).replaceChildren(...Object.entries(data).map(([label, value]) => {
        const tile = document.createElement("div");
        tile.append(element("span", label), element("strong", number.format(value)));
        return tile;
    }));
}

async function overview() {
    const { stock, orders, pending, deadLetters, http } = await request(base + "/overview");
    byId("timestamp").textContent = new Date().toLocaleString("tr-TR");
    tiles("totals", {
        "Aktif ürün": stock?.count ?? 0, "Kullanılabilir": stock?.available ?? 0,
        "Rezerve adet": stock?.reserved ?? 0, "Stoksuz ürün": stock?.empty ?? 0
    });
    const total = Object.values(orders).reduce((sum, value) => sum + value, 0);
    byId("chart").replaceChildren();
    for (const [state, label] of [["Reserved", "Rezerve"], ["Fulfilled", "Tamamlandı"], ["Cancelled", "İptal"]]) {
        const bar = document.createElement("div");
        bar.className = "bar";
        const progress = document.createElement("progress");
        progress.max = total || 1;
        progress.value = orders[state] ?? 0;
        progress.setAttribute("aria-label", label);
        bar.append(element("span", label), progress, element("strong", number.format(progress.value)));
        byId("chart").append(bar);
    }
    tiles("metrics", { "İstek": http.total, "5xx hata": http.errors, "p95 (ms)": http.p95, "Bekleyen outbox": pending });
    byId("dead-letters").textContent = "DLQ · " + (deadLetters ?? "Bu süreçte ölçüm yok");
    const warnings = byId("warnings");
    warnings.replaceChildren();
    if (!http.warnings.length) warnings.append(element("p", "Henüz kayıt yok."));
    for (const w of http.warnings) {
        warnings.append(element("p", [new Date(w.timestamp).toLocaleTimeString("tr-TR"), w.level,
            w.category, w.eventId, w.traceId].join(" · ")));
    }
    byId("events").replaceChildren(...http.recent.map(e => {
        const row = document.createElement("tr");
        for (const value of [new Date(e.timestamp).toLocaleTimeString("tr-TR"), e.method + " " + e.route,
            e.status ?? "Kesildi", number.format(e.ms), e.traceId]) row.append(element("td", value));
        return row;
    }));
}

function edit(account, entry) {
    target = { account, entry };
    const name = byId("name");
    byId("edit-form").reset();
    byId("error").hidden = true;
    byId("title").textContent = account ? entry ? "Kullanıcıyı düzenle" : "Kullanıcı ekle" : "Kategori düzenle";
    byId("label").textContent = account ? "Kullanıcı adı" : "Kategori adı";
    name.value = entry?.userName ?? entry?.name ?? "";
    name.readOnly = account && !!entry;
    name.maxLength = account ? 40 : 100;
    name.minLength = account ? 3 : 1;
    byId("password-field").hidden = byId("role-field").hidden = !account;
    byId("role").value = entry?.role ?? "ReadOnly";
    byId("password").required = account && !entry;
    byId("hint").textContent = entry ? "Yeni parola (değişmeyecekse boş bırak)" : "Parola (en az 12 karakter)";
    dialog.showModal();
}

const pathFor = (account, entry) => account ? users + "/" + encodeURIComponent(entry.userName) : categories + "/" + entry.id;

async function list(account) {
    const items = await request(account ? users : categories);
    const container = byId(account ? "user-list" : "category-list");
    container.replaceChildren();
    if (!items.length) container.textContent = "Henüz kayıt yok.";
    for (const entry of items) {
        const row = document.createElement("div");
        row.className = "item";
        const name = account ? entry.userName : entry.name;
        row.append(element("strong", account ? name + " · " + entry.role : name));
        if (account && name === activeUser) row.append(element("span", "Bu oturum"));
        else {
            const actions = document.createElement("div");
            actions.className = "header-actions";
            const change = element("button", "Düzenle");
            const remove = element("button", "Sil");
            change.className = remove.className = "secondary";
            change.onclick = () => edit(account, entry);
            remove.onclick = () => run(async () => {
                if (!confirm(name + " silinsin mi?")) return;
                await request(pathFor(account, entry), "DELETE");
                await list(account);
                return "Kayıt silindi.";
            });
            actions.append(change, remove);
            row.append(actions);
        }
        container.append(row);
    }
}

byId("add-user").onclick = () => edit(true, null);
byId("cancel").onclick = () => dialog.close();
byId("edit-form").onsubmit = event => {
    event.preventDefault();
    run(async () => {
        const { account, entry } = target;
        const name = byId("name").value.trim();
        const body = account ? { userName: name, password: byId("password").value || null, role: byId("role").value } : { name };
        await request(entry ? pathFor(account, entry) : users, entry ? "PUT" : "POST", body);
        dialog.close();
        await list(account);
        return "Değişiklikler kaydedildi.";
    });
};
dialog.onclose = () => { byId("password").value = ""; };

byId("import").onsubmit = event => {
    event.preventDefault();
    run(async () => {
        const file = event.target.querySelector("input").files[0];
        if (file.size > 262144) throw new Error("En fazla 256 KB yüklenebilir.");
        if (!confirm("Dosyadaki yeni barkodlar yerel kataloğa eklensin mi?")) return;
        const result = await request(base + "/nebim-v3/import", "POST", JSON.parse(await file.text()));
        return result.created + " ürün eklendi, " + result.skipped + " ürün atlandı.";
    });
};

byId("excel").onclick = () => run(async () => {
    const link = document.createElement("a");
    link.href = URL.createObjectURL(await request(base + "/stock.xlsx"));
    link.download = "NebimLab-Stok.xlsx";
    link.click();
    setTimeout(() => URL.revokeObjectURL(link.href), 30000);
});
byId("pdf").onclick = () => window.print();
byId("logout").onclick = () => run(signOut);

const tabs = document.querySelectorAll("[data-view]");
function refresh() {
    const current = document.querySelector('[data-view][aria-pressed="true"]').dataset.view;
    if (current === "users" || current === "categories") return list(current === "users");
    return overview();
}
for (const tab of tabs) {
    tab.onclick = () => run(async () => {
        for (const other of tabs) {
            other.setAttribute("aria-pressed", String(other === tab));
            byId(other.dataset.view).hidden = other !== tab;
        }
        await refresh();
    });
}
byId("refresh").onclick = () => run(refresh);
run(async () => {
    const session = await request("/api/panel/session");
    if (!session.canWrite) return location.replace("/panel/");
    activeUser = session.userName;
    await overview();
    byId("workspace").hidden = false;
});
