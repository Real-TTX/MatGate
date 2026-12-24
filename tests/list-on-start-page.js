// The list of connections on the start page. The page opens on Home (tests/home.js), and beside it stands the side
// panel. The scripts that are about the list say so with this, before they open the page: the page starts on the
// list, as for somebody who was there last, and the panel starts put away, as for somebody who closed it (a script
// that opens Home or the panel itself is not overruled).
module.exports = target => target.addInitScript(() => {
  try {
    if (window.sessionStorage.getItem("matgate.home.view") === null) {
      window.sessionStorage.setItem("matgate.home.view", "list");
    }
    if (window.localStorage.getItem("matgate.serverManager.beside") === null) {
      window.localStorage.setItem("matgate.serverManager.beside", "false");
    }
  }
  catch { /* no storage: then Home and the panel are there */ }
});
