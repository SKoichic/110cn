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
    const s = data.standalone;
    endpoint.textContent = `频道 ${s.host}:${s.channelPort} · 游戏 ${s.gameHost}:${s.gamePort}`;
    address.readOnly = s.autoAddress;
    if (address.readOnly || document.activeElement !== address) address.value = s.host;
    if (document.activeElement !== account) account.value = data.standalone.account || "local";
  });

  save.addEventListener("click", () => {
    host.postMessage({ action: "save-connect", host: address.value.trim(), account: account.value.trim() });
  });
})();
