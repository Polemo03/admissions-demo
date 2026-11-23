let pdfLibrary;

async function drawThumbnail(file, canvas, maximumMb) {
    if (file.size === 0 || file.size > maximumMb * 1024 * 1024) throw new Error(`請選擇非空且不超過 ${maximumMb} MB 的檔案。`);
    if (await file.slice(0, 5).text() === "%PDF-") {
        // PDF.js 在本機瀏覽器繪製第一頁；原始 PDF 不會被替換或壓縮。
        pdfLibrary ??= import("/vendor/pdfjs/pdf.mjs");
        const pdfjs = await pdfLibrary;
        pdfjs.GlobalWorkerOptions.workerSrc = "/vendor/pdfjs/pdf.worker.mjs";
        const loading = pdfjs.getDocument({
            data: new Uint8Array(await file.arrayBuffer()),
            cMapUrl: "/vendor/pdfjs/cmaps/", cMapPacked: true,
            standardFontDataUrl: "/vendor/pdfjs/standard_fonts/",
            wasmUrl: "/vendor/pdfjs/wasm/", isEvalSupported: false
        });
        try {
            const pdf = await loading.promise;
            const page = await pdf.getPage(1);
            const original = page.getViewport({ scale: 1 });
            const viewport = page.getViewport({ scale: Math.min(240 / original.width, 340 / original.height) });
            canvas.width = Math.ceil(viewport.width);
            canvas.height = Math.ceil(viewport.height);
            await page.render({ canvasContext: canvas.getContext("2d"), viewport }).promise;
            return `PDF，共 ${pdf.numPages} 頁（縮圖為第 1 頁）`;
        } finally {
            await loading.destroy();
        }
    }
    const url = URL.createObjectURL(file);
    const image = new Image();
    try {
        await new Promise((resolve, reject) => {
            image.onload = resolve;
            image.onerror = () => reject(new Error("圖片無法預覽。"));
            image.src = url;
        });
        const scale = Math.min(1, 240 / image.naturalWidth, 340 / image.naturalHeight);
        canvas.width = Math.max(1, Math.round(image.naturalWidth * scale));
        canvas.height = Math.max(1, Math.round(image.naturalHeight * scale));
        canvas.getContext("2d").drawImage(image, 0, 0, canvas.width, canvas.height);
        return "圖片";
    } finally {
        URL.revokeObjectURL(url);
        image.src = "";
    }
}

export function setupTranscriptPreviews(input, list, count) {
    const items = [];
    let queue = Promise.resolve();

    function update() {
        // 用同一份排序清單更新原生 FileList，既有上傳程式就會依畫面順序送出原檔。
        const transfer = new DataTransfer();
        for (const item of items) transfer.items.add(item.file);
        input.files = transfer.files;
        list.replaceChildren(...items.map(item => item.row));
        items.forEach((item, index) => {
            item.title.textContent = `${index + 1}. ${item.file.name}`;
            item.up.disabled = index === 0;
            item.down.disabled = index === items.length - 1;
        });
        count.textContent = items.length ? `已選 ${items.length} 份，將依下列順序處理。PDF 內頁保持原順序。` : "尚未選擇成績單。";
        input.dispatchEvent(new Event("input", { bubbles: true }));
    }

    function add(file) {
        const row = document.createElement("li");
        row.className = "transcript-preview";
        const canvas = document.createElement("canvas");
        canvas.width = 240;
        canvas.height = 340;
        canvas.hidden = true;
        canvas.setAttribute("role", "img");
        canvas.setAttribute("aria-label", `${file.name} 縮圖`);
        const detail = document.createElement("div");
        const title = document.createElement("p");
        title.className = "transcript-name";
        const info = document.createElement("p");
        info.className = "field-hint";
        info.textContent = `${(file.size / 1024 / 1024).toFixed(2)} MB`;
        const previewStatus = document.createElement("p");
        previewStatus.className = "field-hint";
        previewStatus.textContent = "正在產生縮圖…";
        const actions = document.createElement("div");
        actions.className = "transcript-actions";
        function button(text) {
            const result = document.createElement("button");
            result.type = "button";
            result.className = "button button-secondary";
            result.textContent = text;
            result.setAttribute("aria-label", `${text} ${file.name}`);
            actions.append(result);
            return result;
        }
        const up = button("上移");
        const down = button("下移");
        const remove = button("移除");
        const item = { file, row, title, up, down, removed: false };
        for (const [control, offset] of [[up, -1], [down, 1]]) {
            control.addEventListener("click", () => {
                const index = items.indexOf(item);
                const target = index + offset;
                if (target < 0 || target >= items.length) return;
                [items[index], items[target]] = [items[target], items[index]];
                update();
                (control.disabled ? (offset < 0 ? down : up) : control).focus({ preventScroll: true });
            });
        }
        remove.addEventListener("click", () => {
            item.removed = true;
            items.splice(items.indexOf(item), 1);
            update();
            input.focus({ preventScroll: true });
        });
        detail.append(title, info, previewStatus, actions);
        row.append(canvas, detail);
        items.push(item);
        // 逐份產生預覽，避免多個大 PDF／圖片同時解碼占用記憶體。
        queue = queue.then(async () => {
            if (item.removed) return;
            try {
                const description = await drawThumbnail(file, canvas, Number(input.dataset.maxMb));
                if (item.removed) return;
                previewStatus.textContent = description;
                canvas.hidden = false;
            } catch {
                if (!item.removed) previewStatus.textContent = "無法產生縮圖，請確認檔案格式與大小；是否可接受仍以後端檢查為準。";
            }
        });
    }

    input.addEventListener("change", () => {
        for (const file of input.files) add(file);
        update();
    });
}
