let csrfToken;

export async function readSessionForm() {
    const response = await fetch("/api/panel/auth/form", { cache: "no-store" });
    if (!response.ok) {
        throw new Error("Session form unavailable.");
    }
    const session = await response.json();
    csrfToken = session.csrfToken;
    return session;
}

export async function send(path, options = {}) {
    const headers = new Headers(options.headers);
    const method = options.method ?? "GET";
    if (!["GET", "HEAD", "OPTIONS"].includes(method)) {
        if (!csrfToken) {
            await readSessionForm();
        }
        headers.set("X-NebimLab-CSRF", csrfToken);
    }
    return fetch(path, { ...options, headers, cache: "no-store" });
}

export function goToLogin(reason) {
    window.location.replace(reason === "expired" ? "/panel/login.html?session=expired" : "/panel/login.html");
}

export async function signOut() {
    const session = await readSessionForm();
    if (session.signedIn) {
        const response = await send("/api/panel/auth/logout", { method: "POST" });
        if (!response.ok) {
            throw new Error("Logout failed.");
        }
    }
    goToLogin();
}
