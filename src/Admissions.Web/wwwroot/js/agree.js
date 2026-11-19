"use strict";

const consent = document.getElementById("privacy-consent");
const continueButton = document.getElementById("continue-button");
const help = document.getElementById("consent-help");

function updateConsentState() {
    continueButton.disabled = !consent.checked;
    help.textContent = consent.checked
        ? "可繼續填寫基本資料；同意狀態在本次填寫流程中有效。"
        : "請勾選上方選項，才能繼續。";
}

window.addEventListener("pageshow", () => {
    consent.checked = false;
    updateConsentState();
});
consent.addEventListener("change", updateConsentState);
document.getElementById("consent-form").addEventListener("submit", (event) => {
    if (!consent.checked) event.preventDefault();
});
