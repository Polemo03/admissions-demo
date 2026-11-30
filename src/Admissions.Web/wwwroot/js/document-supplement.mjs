import { setupIdCrops } from "/js/id-crop.mjs";
import { setupTranscriptPreviews } from "/js/transcript-previews.mjs?v=attachment-limits-1";

export function setupDocumentSupplement(attachments, endpoint, { isOtherSubmissionActive = () => false, onSaved = () => {} } = {}) {
    const crops = setupIdCrops(() => {});
    attachments.addEventListener("change", event => {
        const input = event.target;
        if (!input.matches('.replacement-picker input[type="file"]')) return;
        const label = input.nextElementSibling;
        label.textContent = input.files.length === 1 ? "已選新檔：" + input.files[0].name : "選擇檔案";
    });
    let submitting = false;
    attachments.addEventListener("click", async event => {
        const button = event.target.closest("[data-supplement]");
        if (!button || submitting || isOtherSubmissionActive()) return;
        const field = button.closest(".field");
        const input = field.querySelector('input[type="file"]');
        const status = field.querySelector(".supplement-status");
        submitting = true;
        button.disabled = true;
        status.textContent = "正在上傳…";
        try {
            const body = new FormData();
            body.append("kind", button.dataset.supplement);
            body.append("expectedId", button.dataset.version);
            const token = attachments.querySelector('input[name="__RequestVerificationToken"]');
            body.append(token.name, token.value);
            const files = input.id.startsWith("id-") ? [await crops.getFile(input.id)] : [...input.files];
            if (!files.length) throw new Error("請先選擇要補交的檔案。");
            for (const file of files) body.append(input.name || input.id, file);
            const response = await fetch(endpoint, { method: "POST", body });
            if (response.status === 204) {
                onSaved();
                window.location.reload();
                return;
            }
            status.textContent = response.headers.get("content-type")?.startsWith("text/plain")
                ? await response.text() : "補件未完成，請重新整理後再試。";
        } catch (error) {
            status.textContent = error instanceof TypeError ? "無法連線，請重新整理後確認目前版本。" : error.message;
        } finally {
            submitting = false;
            button.disabled = false;
        }
    });
    setupTranscriptPreviews(document.getElementById("transcript"), document.getElementById("transcript-previews"),
        document.getElementById("transcript-count"));
    return () => submitting;
}
