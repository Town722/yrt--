const { chromium } = require("playwright");
const assert = require("node:assert/strict");
const fs = require("node:fs/promises");
const path = require("node:path");

(async () => {
  const browser = await chromium.launch({ channel: process.env.BROWSER || "msedge" });
  try {
    const p = await browser.newPage({ viewport: { width: 1440, height: 900 } });
    p.setDefaultTimeout(8000);
    const errors = [];
    p.on("pageerror", (e) => errors.push(e.message));
    p.on("request", (r) => {
      if (!r.url().startsWith("http://127.0.0.1:8765/")) errors.push(r.url());
    });
    const click = (sel) => p.locator(sel).click();
    const text = (sel) => p.locator(sel).textContent();
    const pixels = () =>
      p.locator("#roads").evaluate((c) => {
        const data = c.getContext("2d").getImageData(0, 0, c.width, c.height).data;
        let count = 0,
          checksum = 0;
        for (let i = 0; i < data.length; i += 16) {
          if (data[i + 3]) count++;
          checksum = (checksum + data[i] * i) % 1000000007;
        }
        return { count, checksum };
      });
    async function download(sel) {
      await click("#export");
      const result = p.waitForEvent("download");
      await click(sel);
      const file = await result;
      const data = await fs.readFile(await file.path(), "utf8");
      return file.suggestedFilename().endsWith("json") ? JSON.parse(data) : data;
    }
    await p.goto("http://127.0.0.1:8765/");
    await p.waitForFunction(() => document.querySelector("#percent").textContent === "100%");
    const before = await pixels();
    assert(before.count > 1500);
    assert.equal(await text("#target"), "1002.4 m");
    if (process.env.SCREENSHOT) await p.screenshot({ path: process.env.SCREENSHOT });
    await click("#draw");
    for (const [x, y] of [
      [45, 135],
      [960, 78],
      [960, 650],
      [330, 650],
      [45, 593],
    ]) {
      await p.locator("#roads").click({ position: { x, y } });
    }
    await click("#finish");
    await p.locator("#clear:enabled").waitFor();
    assert.equal((await download("#task")).polygon.length, 5);
    await click("#clear");
    await p.locator("#clear:disabled").waitFor();
    await p.selectOption("#scene", "example");
    await p.waitForFunction(() => document.querySelector("#planned").textContent === "180.0 m");
    await click("#pick");
    await p.locator("#roads").click({ position: { x: 690, y: 590 } });
    await p.waitForFunction(() => document.querySelector("#start").value === "B");
    await click("[data-tab=manage]");
    await p.locator("#roadList button").last().click();
    await p.getByText("开放", { exact: true }).waitFor();
    const partial = await download("#task");
    assert.equal(partial.coverage, 0.875);
    assert.equal(partial.uncovered_edges[0].edge_id, "BE");
    await p.locator("#roadList button").last().click();
    await p.waitForFunction(() => document.querySelector("#percent").textContent === "100%");
    await click("[data-tab=turns]");
    assert.match(await text("#turnList"), /掉头/);
    await click("#play");
    await click("#simulate");
    assert.match(await text("#problem"), /路口漏检/);
    await click("#ack");
    assert.equal(await p.locator("#play").getAttribute("title"), "播放");
    await click("[data-tab=overview]");
    await click("#loss");
    await click("#step");
    assert.equal(await text("#signal"), "失锁");
    await p.locator("#timeline").evaluate((e) => {
      e.value = 40;
      e.dispatchEvent(new Event("input"));
    });
    await click("#east");
    assert.equal(await text("#signal"), "东偏 50 m");
    await click("#gnss");
    await click("#gnss");
    await p.selectOption("#rate", "300");
    await click("#play");
    await p.waitForFunction(() => document.querySelector("#status").textContent.includes("已返回"));
    const results = await download("#report");
    assert.equal(results.completed_coverage, 1);
    assert.equal(results.elapsed_s, 360);
    assert.equal(results.gnss_missing, 30);
    assert.equal(results.manual_checks[0].confirmed, true);
    assert.equal(results.planned_m, 180);
    assert.equal(results.ordered_traversals.at(-1).to, "B");
    const log = await download("#log");
    assert.equal(log.split("\r\n").length, 362);
    assert.equal(log.match(/"east"/g).length, 12);
    assert.match(await download("#directions"), /掉头/);
    const network = await download("#network");
    assert.equal(network.start, "B");
    await p.setInputFiles("#csvFile", {
      name: "test.csv",
      mimeType: "text/csv",
      buffer: Buffer.from(log),
    });
    await p.locator("#viewer[open]").waitFor();
    assert.match(await text("#metadata"), /361 帧/);
    await click("#close");
    await click("#reset");
    await p.setInputFiles("#file", path.join(__dirname, "web", "forest.json"));
    await p.waitForFunction(() => document.querySelector("#scene").value === "external");
    await p.selectOption("#scene", "forest");
    await p.waitForFunction(() => document.querySelector("#source").textContent.includes("合成演示"));
    assert(await p.locator("#message").isHidden());
    await p.setViewportSize({ width: 390, height: 844 });
    await p.waitForFunction(() => document.querySelector("#roads").width === 390);
    const mobile = await pixels();
    assert(mobile.count > 500);
    assert(await p.evaluate(() => document.body.scrollWidth <= innerWidth));
    await click("#play");
    await p.waitForFunction(() => Number(document.querySelector("#timeline").value) > 20);
    await click("#play");
    assert.notEqual((await pixels()).checksum, mobile.checksum);
    assert.equal(await p.locator("#play").getAttribute("title"), "播放");
    if (process.env.MOBILE) await p.screenshot({ path: process.env.MOBILE, fullPage: true });
    assert.deepEqual(errors, []);
    console.log("Edge: polygon, start, closure, playback, faults, 5 exports, imports and mobile passed", {
      before,
      mobile,
      elapsed: results.elapsed_s,
      coverage: results.completed_coverage,
    });
  } finally {
    await browser.close();
  }
})().catch((err) => {
  console.error(err);
  process.exitCode = 1;
});
