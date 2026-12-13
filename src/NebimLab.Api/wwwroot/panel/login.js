import { readSessionForm, send } from "./session.js";

const form = document.querySelector("#login-form");
const userName = document.querySelector("#user-name");
const password = document.querySelector("#password");
const reveal = document.querySelector("#reveal-password");
const submit = document.querySelector("#login-submit");
const feedback = document.querySelector("#login-feedback");
const title = document.querySelector("#login-title");
const caption = document.querySelector("#login-caption");
let setup = false;

function showFeedback(message = "", error = false) {
    feedback.textContent = message;
    feedback.dataset.error = String(error);
    feedback.hidden = !message;
}

function setDisabled(disabled) {
    userName.disabled = disabled;
    password.disabled = disabled;
    submit.disabled = disabled;
}

async function start() {
    try {
        const session = await readSessionForm();
        if (session.signedIn) {
            window.location.replace("/panel/");
            return;
        }
        setup = session.needsSetup;
        if (setup) {
            title.textContent = "Yönetici hesabını oluştur";
            caption.textContent = "Yerel panelde kullanacağın kullanıcı adını ve parolayı belirle.";
            submit.textContent = "Hesabı oluştur";
            password.autocomplete = "new-password";
            password.minLength = 12;
            userName.minLength = 3;
            userName.pattern = "[a-zA-Z0-9._\\-]+";
            document.querySelector("#password-hint").hidden = false;
            if (!session.setupEnabled) {
                showFeedback("İlk hesap kurulumu için uygulamayı kurulum modu açıkken başlat.", true);
                return;
            }
        } else if (new URLSearchParams(window.location.search).get("session") === "expired") {
            showFeedback("Oturumun sona erdi. Yeniden giriş yap.");
        }
        setDisabled(false);
        userName.focus();
    } catch {
        showFeedback("Yerel API’ye ulaşılamadı. Uygulamayı kontrol edip sayfayı yenile.", true);
    }
}

reveal.addEventListener("click", () => {
    const visible = password.type === "password";
    password.type = visible ? "text" : "password";
    reveal.textContent = visible ? "Gizle" : "Göster";
    reveal.setAttribute("aria-pressed", String(visible));
});

form.addEventListener("submit", async event => {
    event.preventDefault();
    const payload = { userName: userName.value.trim(), password: password.value };
    setDisabled(true);
    showFeedback(setup ? "Hesap oluşturuluyor…" : "Oturum açılıyor…");
    try {
        const response = await send(`/api/panel/auth/${setup ? "setup" : "login"}`, {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify(payload)
        });
        if (response.ok) {
            password.value = "";
            window.location.replace("/panel/");
            return;
        }

        if (response.status === 409 && setup) {
            window.location.replace("/panel/login.html");
            return;
        }

        const problem = await response.json().catch(() => null);
        showFeedback(response.status === 429 ? "Çok fazla deneme yapıldı. Bir dakika sonra tekrar dene." :
            problem?.detail || "İstek tamamlanamadı. Tekrar dene.", true);
    } catch {
        showFeedback("Yerel API’ye ulaşılamadı. Tekrar dene.", true);
    }
    setDisabled(false);
    password.focus();
});

start();
