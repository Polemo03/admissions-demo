const dialog = document.getElementById("admin-reissue-dialog");
const confirmation = document.getElementById("admin-reissue-confirmation");
const result = document.getElementById("admin-reissue-result");
const confirm = document.getElementById("admin-reissue-confirm");
const close = document.getElementById("admin-reissue-close");
const message = document.getElementById("admin-reissue-message");
const code = document.getElementById("admin-new-query-code");
let form;
let submitting = false;

document.querySelector(".admin-list")?.addEventListener("click", event => {
    const button = event.target.closest("[data-reissue]");
    if (!button) return;
    form = button.form;
    confirmation.hidden = false;
    confirm.hidden = false;
    result.hidden = true;
    message.textContent = "";
    dialog.showModal();
});

confirm.addEventListener("click", async () => {
    if (!form || submitting) return;
    submitting = true;
    confirm.disabled = close.disabled = true;
    message.textContent = "正在重發…";
    try {
        const response = await fetch(form.action, { method: "POST", body: new FormData(form), cache: "no-store" });
        if (!response.ok || !response.headers.get("content-type")?.startsWith("application/json")) {
            confirm.hidden = true;
            message.textContent = response.headers.get("content-type")?.startsWith("text/plain")
                ? await response.text() : "重發未能確認，請重新查詢後再試。";
            return;
        }
        const issued = await response.json();
        form.elements.expectedRevision.value = issued.revision;
        confirmation.hidden = true;
        confirm.hidden = true;
        code.value = issued.code;
        result.hidden = false;
        message.textContent = "";
        code.focus();
        code.select();
    } catch {
        confirm.hidden = true;
        message.textContent = "連線中斷，重發結果未能確認。請重新查詢後再試。";
    } finally {
        submitting = false;
        confirm.disabled = close.disabled = false;
    }
});

dialog.addEventListener("cancel", event => { if (submitting) event.preventDefault(); });
dialog.addEventListener("close", () => { code.value = ""; form = null; });
window.addEventListener("pagehide", () => { code.value = ""; if (dialog.open) dialog.close(); });
