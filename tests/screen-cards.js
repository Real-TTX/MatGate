// The cards of the screen page's own bar (Matgate/Agent/AgentScreenPage.cs), used as a person uses them: opened from the bar, one thing clicked, closed again.
"use strict";

const card = async (page, name, work) => {
  if (!(await page.locator("#" + name + "-card").isVisible())) { await page.click("#" + name + "-button"); }
  await work();
  if (await page.locator("#" + name + "-card").isVisible()) { await page.click("#" + name + "-button"); }
};

module.exports = {
  // what: "resolution" (native, auto or a size), "quality" or "monitor".
  choose: (page, what, value) => card(page, "display", async () => {
    if (what === "resolution" && /^\d/.test(value)) {
      await page.click("#display-resolution [data-value='fixed']");
      await page.selectOption("#display-resolution select", value);
    }
    else {
      await page.click("#display-" + what + " [data-value='" + value + "']");
    }
  }),
  // One line of "...": "cad", "remember", "desk-permanent" - or, on a phone, what stands in the bar elsewhere ("sound", "desk-text", ...).
  more: (page, id) => card(page, "more", async () => {
    const line = page.locator("#more-card #" + id + ", #more-card [data-press='" + id + "']");
    await line.first().click();
  }),
  // Whether "..." offers it.
  offersMore: async (page, id) => {
    let there = false;
    await card(page, "more", async () => { there = await page.locator("#more-card #" + id + ", #more-card [data-press='" + id + "']").first().isVisible(); });
    return there;
  },
  // The monitors to choose from in the display card.
  monitors: async page => {
    let names = [];
    await card(page, "display", async () => { names = await page.evaluate(() => [...document.querySelectorAll("#display-monitor .seg button")].map(button => button.dataset.value)); });
    return names;
  },
};
