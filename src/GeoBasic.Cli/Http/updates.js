// Enhance declared GET forms only. The form action remains the bookmark and fallback.
(() => {
    if (!window.fetch || !window.FormData || !window.URLSearchParams) return;

    const latest = new WeakMap();
    for (const form of document.querySelectorAll("form[data-gb-get][data-gb-target]")) {
        const output = document.getElementById(form.dataset.gbTarget);
        if (!(output instanceof HTMLOutputElement) || form.method !== "get") continue;

        let endpoint, action;
        try {
            endpoint = new URL(form.dataset.gbGet, document.baseURI);
            action = new URL(form.action);
        } catch {
            continue;
        }
        if (endpoint.origin !== location.origin || action.origin !== location.origin) continue;

        const fields = [...output.querySelectorAll("[data-gb-field]")];
        if (!fields.length) fields.push(output);

        function display(values, error) {
            output.toggleAttribute("data-gb-error", error);
            fields.forEach((field, i) => { field.textContent = values[i] ?? ""; });
        }

        async function update(event) {
            if (event.defaultPrevented || event.submitter?.matches("[formaction],[formmethod],[formtarget]")) return;
            const input = new FormData(form, event.submitter);
            for (const value of input.values()) if (typeof value !== "string") return;
            const params = new URLSearchParams(input);
            const url = new URL(endpoint);
            url.search = params;
            event.preventDefault();

            // Two requests can finish in either order. A late failure must not undo
            // a newer success, change its bookmark or clear its busy indication.
            latest.set(output, event);
            output.setAttribute("aria-busy", "true");
            output.hidden = false;
            display(["Updating…"], false);
            try {
                const reply = await fetch(url, {
                    headers: { Accept: "application/json" },
                    mode: "same-origin", redirect: "error", cache: "no-store"
                });
                const data = await reply.json();
                if (latest.get(output) !== event) return;

                if (reply.ok) {
                    const values = fields.map(field => data[field.dataset.gbField || "text"]);
                    if (values.some(value => typeof value !== "string")) throw new Error("Expected text fields");
                    display(values, false);
                } else if ((reply.status === 400 || reply.status === 404) && typeof data.error === "string") {
                    display([data.error], true);
                } else {
                    throw new Error("Update failed");
                }
                action.search = params;
                history.replaceState(history.state, "", action);
            } catch {
                if (latest.get(output) !== event) return;
                display(["Could not update the result. Submit again to open the full page."], true);
                form.removeEventListener("submit", update);
            } finally {
                if (latest.get(output) === event) {
                    latest.delete(output);
                    output.removeAttribute("aria-busy");
                }
            }
        }
        form.addEventListener("submit", update);
    }
})();
