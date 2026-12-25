(function (root, factory) {
    const api = factory();
    if (typeof module === "object" && module.exports) module.exports = api;
    else {
        root.EmployeeCenterLodgingCityCombobox = api;
        if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", () => api.init(), { once: true });
        else api.init();
    }
})(typeof globalThis !== "undefined" ? globalThis : this, function () {
    "use strict";

    const defaultMessages = {
        loadingCities: "Loading cities…", citySearchFailed: "City search failed.",
        citySearchUnavailable: "City search is unavailable; enter a custom city.",
        customCityOption: "Use “{0}” as an unlisted/overseas city (pending normalization)",
        customCitySaved: "Custom city will be saved pending normalization.",
        customCityText: "Custom text until a catalog city is selected.", citySelected: "{0} selected."
    };

    function messages(source) {
        if (source) return Object.assign({}, defaultMessages, source);
        try { return Object.assign({}, defaultMessages, JSON.parse(document.getElementById("finance-ui-messages")?.textContent || "{}")); }
        catch (_) { return defaultMessages; }
    }

    function formatMessage(template, value) { return String(template).replace("{0}", value); }

    function createState() {
        return { selectedCode: "", requestId: 0, activeIndex: -1, items: [], open: false };
    }

    function edit(state, value) {
        state.selectedCode = "";
        state.activeIndex = -1;
        return { code: "", city: String(value ?? "") };
    }

    function select(state, item) {
        state.selectedCode = item.code;
        state.open = false;
        state.activeIndex = -1;
        return { code: item.code, city: item.name };
    }

    function beginRequest(state) {
        state.requestId += 1;
        return state.requestId;
    }

    function acceptResponse(state, requestId, items) {
        if (requestId !== state.requestId) return false;
        state.items = Array.isArray(items) ? items : [];
        state.activeIndex = -1;
        state.open = true;
        return true;
    }

    function nextIndex(current, length, direction) {
        if (!length) return -1;
        if (direction > 0) return current < length - 1 ? current + 1 : 0;
        return current > 0 ? current - 1 : length - 1;
    }

    function initCombobox(rootElement) {
        if (rootElement.dataset.cityComboboxInitialized === "true") return;
        rootElement.dataset.cityComboboxInitialized = "true";
        const input = rootElement.querySelector("[data-city-input]");
        const code = rootElement.querySelector("[data-city-code]");
        const listbox = rootElement.querySelector("[role=listbox]");
        const status = rootElement.querySelector("[data-city-status]");
        if (!input || !code || !listbox) return;
        const localized = messages();
        const state = createState();
        state.selectedCode = code.value;
        let canonicalValue = code.value ? input.value : "";
        let timer = null;
        let controller = null;

        function setOpen(open) {
            state.open = open;
            listbox.hidden = !open;
            input.setAttribute("aria-expanded", open ? "true" : "false");
            if (!open) input.removeAttribute("aria-activedescendant");
        }

        function renderMessage(message) {
            listbox.replaceChildren();
            const item = document.createElement("div");
            item.className = "list-group-item text-muted";
            item.setAttribute("role", "option");
            item.setAttribute("aria-disabled", "true");
            item.textContent = message;
            listbox.appendChild(item);
            setOpen(true);
        }

        function choose(item) {
            const selection = select(state, item);
            input.value = selection.city;
            code.value = selection.code;
            canonicalValue = selection.city;
            if (status) status.textContent = formatMessage(localized.citySelected, item.label);
            setOpen(false);
        }

        function render(items) {
            listbox.replaceChildren();
            items.forEach((item, index) => {
                const option = document.createElement("button");
                option.type = "button";
                option.id = `${listbox.id}-option-${index}`;
                option.className = "list-group-item list-group-item-action";
                option.setAttribute("role", "option");
                option.setAttribute("aria-selected", "false");
                option.textContent = item.label;
                option.addEventListener("mousedown", event => event.preventDefault());
                option.addEventListener("click", () => choose(item));
                listbox.appendChild(option);
            });
            if (!items.length) {
                const custom = document.createElement("button");
                custom.type = "button";
                custom.className = "list-group-item list-group-item-action";
                custom.setAttribute("role", "option");
                custom.textContent = formatMessage(localized.customCityOption, input.value.trim());
                custom.addEventListener("mousedown", event => event.preventDefault());
                custom.addEventListener("click", () => {
                    code.value = "";
                    state.selectedCode = "";
                    if (status) status.textContent = localized.customCitySaved;
                    setOpen(false);
                    input.focus();
                });
                listbox.appendChild(custom);
            }
            setOpen(true);
        }

        async function search() {
            const query = input.value.trim();
            if (!query || input.disabled) { setOpen(false); return; }
            controller?.abort();
            controller = typeof AbortController === "undefined" ? null : new AbortController();
            const requestId = beginRequest(state);
            renderMessage(localized.loadingCities);
            try {
                const response = await fetch(`${rootElement.dataset.citySearchUrl}?q=${encodeURIComponent(query)}&limit=20`, {
                    headers: { Accept: "application/json" },
                    cache: "no-store",
                    signal: controller?.signal
                });
                if (!response.ok) throw new Error(localized.citySearchFailed);
                const items = await response.json();
                if (acceptResponse(state, requestId, items)) render(items);
            } catch (error) {
                if (error?.name !== "AbortError" && requestId === state.requestId) renderMessage(localized.citySearchUnavailable);
            }
        }

        input.addEventListener("input", () => {
            const value = edit(state, input.value);
            code.value = value.code;
            canonicalValue = "";
            if (status) status.textContent = value.city.trim() ? localized.customCityText : "";
            clearTimeout(timer);
            timer = setTimeout(search, 180);
        });
        input.addEventListener("keydown", event => {
            if (event.key === "Escape") { setOpen(false); return; }
            if (event.key === "ArrowDown" || event.key === "ArrowUp") {
                const options = [...listbox.querySelectorAll("[role=option]:not([aria-disabled=true])")];
                if (!state.open) { search(); return; }
                event.preventDefault();
                state.activeIndex = nextIndex(state.activeIndex, options.length, event.key === "ArrowDown" ? 1 : -1);
                options.forEach((option, index) => option.setAttribute("aria-selected", index === state.activeIndex ? "true" : "false"));
                const active = options[state.activeIndex];
                if (active) input.setAttribute("aria-activedescendant", active.id);
                return;
            }
            if (event.key === "Enter" && state.open && state.activeIndex >= 0) {
                event.preventDefault();
                listbox.querySelectorAll("[role=option]:not([aria-disabled=true])")[state.activeIndex]?.click();
            }
        });
        input.addEventListener("focus", () => { if (input.value.trim() && !state.open) search(); });
        input.addEventListener("blur", () => {
            if (code.value && input.value !== canonicalValue) {
                code.value = "";
                state.selectedCode = "";
                canonicalValue = "";
            }
            setTimeout(() => setOpen(false), 100);
        });
        const form = input.closest("form");
        form?.addEventListener("reset", () => {
            setTimeout(() => {
                state.selectedCode = code.value;
                canonicalValue = code.value ? input.value : "";
                setOpen(false);
            });
        });
    }

    function init(scope) {
        const target = scope?.querySelectorAll ? scope : (typeof document !== "undefined" ? document : null);
        if (!target) return;
        const roots = target.matches?.("[data-lodging-city-combobox]") ? [target] : target.querySelectorAll("[data-lodging-city-combobox]");
        roots.forEach(initCombobox);
    }

    return { createState, edit, select, beginRequest, acceptResponse, nextIndex, messages, formatMessage, init };
});
