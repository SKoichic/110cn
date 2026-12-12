"use strict";
(() => {
  const host = window.chrome && window.chrome.webview;
  const server = document.getElementById("standalone-server");
  const endpoint = document.getElementById("standalone-endpoint");
  const address = document.getElementById("connect-host");
  const account = document.getElementById("connect-account");
  const save = document.getElementById("save-connect");
  if (!host || !server || !address || !account || !save) return;

  host.addEventListener("message", (event) => {
    const data = event.data;
    if (!data || data.type !== "state" || !data.standalone) return;
    server.textContent = data.standalone.server || "未找到登录器同目录的 Server 文件夹";
    endpoint.textContent = "频道 " + data.standalone.channelPort + " · 游戏 " + data.standalone.gamePort;
    if (document.activeElement !== address) address.value = data.standalone.host || "127.0.0.1";
    if (document.activeElement !== account) account.value = data.standalone.account || "local";
  });

  save.addEventListener("click", () => {
    host.postMessage({ action: "save-connect", host: address.value.trim(), account: account.value.trim() });
  });
})();
