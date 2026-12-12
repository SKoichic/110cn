"use strict";
(() => {
  const post = (edge) => {
    const host = window.chrome && window.chrome.webview;
    if (host) host.postMessage({ action: "resize", edge });
  };
  document.querySelectorAll("[data-resize]").forEach((el) => {
    el.addEventListener("mousedown", (event) => {
      if (event.button !== 0) return;
      event.preventDefault();
      event.stopPropagation();
      post(el.getAttribute("data-resize"));
    });
  });
})();
