# PDF.js 本機預覽套件

- 官方套件：pdfjs-dist 6.5.438（https://www.npmjs.com/package/pdfjs-dist）。
- 授權：Apache-2.0，保留原始 LICENSE 及各資源內的授權檔案。
- 來源：https://registry.npmjs.org/pdfjs-dist/-/pdfjs-dist-6.5.438.tgz
- 套件 SHA-512 integrity：`sha512-vg8Pw1x+AFKy4AMDvhuWl5cOYV8d698UoEANoFFhc79hqXDnZQqnOXoxw3HG907WHOg1JYOvLhP756boddFxpA==`
- 從官方套件複製 legacy/build/pdf.min.mjs、pdf.worker.min.mjs，分別命名為 pdf.mjs、pdf.worker.mjs；另外保留 cmaps、standard_fonts、wasm，供中文字型及影像解碼使用。
- 更新時需同步更換主程式、worker 及資源，不可混用版本。第三方原始碼不做手動功能修改；文字檔依專案規範保存 UTF-8 BOM，二進位字型、CMap 及 WASM 保持原樣。
- 僅在瀏覽器產生成績單第一頁縮圖，無需 CDN，不會改動或取代上傳原檔。
