(() => {
    const url = document.querySelector("[data-knowledge-progress-url]")?.dataset.knowledgeProgressUrl;
    if (!url) return;

    const trackedLibraries = () => Array.from(document.querySelectorAll("[data-track-sync]"));
    const hasDraft = card => Array.from(card.querySelectorAll("input:not([type=hidden]), textarea, select"))
        .some(field => field.type === "file" ? field.files.length > 0
            : field.type === "checkbox" || field.type === "radio" ? field.checked !== field.defaultChecked
            : field.tagName === "SELECT" ? field.selectedIndex !== 0 : field.value !== field.defaultValue);

    let polling = false;
    let timer;

    const schedule = () => {
        clearTimeout(timer);
        if (!polling && !document.hidden && trackedLibraries().length > 0)
            timer = setTimeout(checkProgress, 4000);
    };

    async function checkProgress() {
        polling = true;
        try {
            const response = await fetch(url, { cache: "no-store", credentials: "same-origin" });
            if (response.redirected || response.status === 401 || response.status === 403 || response.status === 404) {
                for (const card of trackedLibraries()) delete card.dataset.trackSync;
                return;
            }
            if (!response.ok) return;

            const updated = new DOMParser().parseFromString(await response.text(), "text/html");
            const cards = new Map(Array.from(updated.querySelectorAll("[data-knowledge-library]"))
                .map(card => [card.dataset.knowledgeLibrary, card]));

            for (const card of trackedLibraries()) {
                const next = cards.get(card.dataset.knowledgeLibrary);
                if (!next) {
                    card.remove();
                    continue;
                }
                if (next.dataset.syncStatus === card.dataset.syncStatus) continue;

                // Keep a selected file or unsaved form intact while the job finishes.
                if (card.contains(document.activeElement) || hasDraft(card)) {
                    const statuses = new Map(Array.from(next.querySelectorAll("[data-sync-display]"))
                        .map(status => [status.dataset.syncDisplay, status]));
                    for (const status of card.querySelectorAll("[data-sync-display]")) {
                        const newStatus = statuses.get(status.dataset.syncDisplay);
                        if (!newStatus) continue;
                        if (status.textContent !== newStatus.textContent) status.textContent = newStatus.textContent;
                        status.hidden = newStatus.hidden;
                    }
                } else {
                    card.replaceWith(next);
                }
            }
        } catch {
            // A temporary connection failure should leave the last known status on screen.
        } finally {
            polling = false;
            schedule();
        }
    }

    document.addEventListener("visibilitychange", schedule);
    schedule();
})();
