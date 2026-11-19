import assert from "node:assert/strict";
import { classifyIdentifier } from "../src/Admissions.Web/wwwroot/js/identity-rules.mjs";

assert.deepEqual(classifyIdentifier(" a123456789 "), { type: "national", sex: "male" });
assert.deepEqual(classifyIdentifier("A800000014"), { type: "resident", sex: "male" });
assert.deepEqual(classifyIdentifier("AB00000001"), { type: "resident", sex: "female" });
assert.equal(classifyIdentifier("A123456788"), null);
assert.equal(classifyIdentifier("DEMO0001"), null);
console.log("證件格式與檢查碼測試通過。");
