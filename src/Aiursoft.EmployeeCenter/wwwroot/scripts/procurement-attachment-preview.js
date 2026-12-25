(() => {
    "use strict";

    const dialog = document.getElementById("procurement-attachment-preview-dialog");
    const frame = dialog?.querySelector("[data-procurement-preview-frame]");
    const title = dialog?.querySelector("#procurement-attachment-preview-title");
    if (!dialog || !frame || !title) return;
    let currentObjectUrl;
    const clearPreview = () => {
        frame.src = "about:blank";
        if (currentObjectUrl) URL.revokeObjectURL(currentObjectUrl);
        currentObjectUrl = undefined;
    };

    document.addEventListener("click", async event => {
        const button = event.target.closest(".procurement-preview");
        if (!button) return;
        const url = button.dataset.previewUrl;
        if (!url) return;
        title.textContent = button.closest("div, .list-group-item")?.textContent?.trim() || "Preview";
        let response;
        try {
            response = await fetch(url, { credentials: "same-origin", cache: "no-store" });
            if (!response.ok || !["application/pdf", "image/png", "image/jpeg"].includes(response.headers.get("content-type")?.split(";")[0]?.toLowerCase())) {
                throw new Error("The original file is unavailable or you cannot access it. Reload and retry.");
            }
        } catch (error) {
            alert(error.message || "The original file could not be previewed.");
            return;
        }
        clearPreview();
        currentObjectUrl = URL.createObjectURL(await response.blob());
        frame.src = currentObjectUrl;
        if (typeof dialog.showModal === "function") dialog.showModal();
        else {
            clearPreview();
            window.open(url, "_blank", "noopener");
        }
    });
    dialog.querySelector("[data-procurement-preview-close]")?.addEventListener("click", () => dialog.close());
    dialog.addEventListener("close", clearPreview);
})();
