"use strict";
(() => {
  const webview = window.chrome && window.chrome.webview;
  const stageEl = document.getElementById("stage");
  const $ = (id) => document.getElementById(id);
  const DESIGN = { width: 1600, height: 910 };

  let state = null;
  let mods = null;
  let activeModal = null;
  let slideIdx = 0;
  let toastTimer = 0;

  function post(action, extra) {
    const payload = Object.assign({ action }, extra || {});
    if (webview) webview.postMessage(payload);
    else showToast("预览模式：" + action);
  }

  function resizeStage() {
    const s = Math.min(innerWidth / DESIGN.width, innerHeight / DESIGN.height);
    const x = (innerWidth - DESIGN.width * s) / 2;
    const y = (innerHeight - DESIGN.height * s) / 2;
    stageEl.style.transform = `translate(${x}px, ${y}px) scale(${s})`;
  }
  addEventListener("resize", resizeStage);
  resizeStage();

  $("drag-region").addEventListener("mousedown", (e) => {
    if (e.button === 0) post("drag");
  });
  document.querySelector(".topbar").addEventListener("mousedown", (e) => {
    if (e.button === 0 && !e.target.closest("button")) post("drag");
  });

  function setSlide(idx) {
    const slides = document.querySelectorAll(".slide");
    const dots = document.querySelectorAll(".banner-dots button");
    slideIdx = (idx + slides.length) % slides.length;
    slides.forEach((el, i) => el.classList.toggle("selected", i === slideIdx));
    dots.forEach((el, i) => el.classList.toggle("selected", i === slideIdx));
  }
  setInterval(() => setSlide(slideIdx + 1), 6500);

  function openModal(name) {
    closeModal();
    const map = { mods: "mods-dialog", system: "system-dialog", tools: "tools-dialog" };
    const id = map[name];
    if (!id) return;
    activeModal = $(id);
    $("modal-layer").hidden = false;
    activeModal.hidden = false;
    if (name === "mods") post("mods-refresh");
  }

  function closeModal() {
    if (!activeModal) return;
    activeModal.hidden = true;
    $("modal-layer").hidden = true;
    activeModal = null;
  }

  function showToast(msg) {
    const el = $("toast");
    el.textContent = msg || "";
    el.hidden = !msg;
    clearTimeout(toastTimer);
    if (msg) toastTimer = setTimeout(() => { el.hidden = true; }, 4500);
  }

  function setChip(id, text, tone) {
    const el = $(id);
    el.querySelector("b").textContent = text;
    el.classList.remove("ready", "warn", "busy");
    if (tone) el.classList.add(tone);
  }

  function renderState(s) {
    state = s;
    const hasClient = !!(s.client && s.client.trim());
    setChip("chip-client", hasClient ? "已就绪" : "未选择", hasClient ? "ready" : "warn");
    setChip("chip-server", s.serverChanging ? "切换中" : (s.serverUp ? "运行中" : "未运行"), s.serverChanging ? "busy" : (s.serverUp ? "ready" : ""));
    setChip("chip-game", s.game ? "运行中" : "未运行", s.game ? "ready" : "");

    $("about-version").textContent = s.version || "DNF 110CN 本地登录器";
    $("client-path").textContent = hasClient ? s.client : "点击选择包含 DNF.exe 的目录";
    $("client-path").title = s.client || "";
    $("stage-text").textContent = s.stage || "";
    $("server-summary").textContent = s.serverSummary || (s.serverUp ? "110CN 服务端运行中" : "110CN 服务端未运行");
    $("server-pack-label").textContent = "服务端目录：" + (s.serverPackDir || "未找到 dist/WinServer110-*");
    $("server-port-tag").textContent = "端口 " + (s.serverPort || 28001);

    const dot = $("server-dot");
    dot.className = "status-dot " + (s.serverChanging ? "busy" : (s.serverUp ? "online" : ""));

    $("btn-server-toggle").textContent = s.serverUp ? "停止服务端" : "启动服务端";
    $("btn-server-toggle").disabled = !!s.busy;
    $("btn-game-stop").disabled = !!s.busy || !s.game;
    $("launch").disabled = !!s.busy;
    $("launch").textContent = s.busy ? "处理中…" : "开始游戏";

    $("setting-client").value = s.client || "";
    $("setting-server").value = s.serverPackDir || "";
    $("toggle-multiclient").setAttribute("aria-checked", String(!!s.multiClient));
    $("tool-server-start").disabled = !!s.busy || !!s.serverUp;
    $("tool-server-stop").disabled = !!s.busy || !s.serverUp;

    renderMods();
  }

  function renderMods(m) {
    if (m) mods = m;
    const busy = !!state?.busy;
    const running = !!state?.game;
    if (!mods) return;

    $("mods-summary").textContent = mods.summary || "";
    $("mods-pending-badge").hidden = !mods.needsApply;
    $("mods-pending-dot").textContent = mods.needsApply ? "待应用" : "最新";
    $("mods-path").textContent = mods.hasClient ? `扩展包目录：${mods.extendPath}` : "";

    const warnEl = $("mod-loose-warning");
    const warns = mods.looseWarnings || [];
    warnEl.hidden = warns.length === 0;
    warnEl.textContent = warns.join("\n");

    const rows = mods.rows || [];
    const list = $("mod-rows");
    list.replaceChildren(...rows.map((r) => {
      const row = document.createElement("div");
      row.className = "mod-row";

      const nameWrap = document.createElement("div");
      nameWrap.className = "mod-name";
      const sw = document.createElement("button");
      sw.className = "switch";
      sw.setAttribute("role", "switch");
      sw.setAttribute("aria-checked", String(!!r.enabled));
      sw.disabled = busy || !r.canToggle;
      sw.dataset.modId = r.id;
      const nameText = document.createElement("span");
      nameText.textContent = r.name;
      nameText.title = r.warning ? `${r.name}\n${r.warning}` : r.name;
      nameWrap.append(sw, nameText);

      const typeWrap = document.createElement("span");
      const tag = document.createElement("span");
      tag.className = "mod-tag";
      tag.textContent = `${r.typeLabel} · P${r.priority}`;
      typeWrap.append(tag);

      const contents = document.createElement("span");
      contents.textContent = r.contents;

      const desc = document.createElement("span");
      desc.textContent = r.warning || r.description;
      desc.title = desc.textContent;

      row.append(nameWrap, typeWrap, contents, desc);
      return row;
    }));

    $("mod-empty").hidden = rows.length !== 0;
    $("mod-empty").textContent = mods.hasClient
      ? "暂未发现扩展包：把 MOD 放入客户端 extend\\<包名>\\npk\\image\\（或 npk\\sound\\、video\\）后点「刷新列表」。"
      : "请先在首页选择 110CN 客户端目录。";

    $("mods-apply").disabled = busy || running || !mods.hasClient || (rows.length === 0 && !mods.hasInstalledExtensions);
    $("mods-restore").disabled = busy || running || !mods.hasClient || !mods.hasInstalledExtensions;
    $("mods-open-extend").disabled = !mods.hasClient;
    $("mods-refresh").disabled = busy;
  }

  document.addEventListener("click", (e) => {
    const btn = e.target.closest("button");
    if (!btn || btn.disabled) return;
    if (btn.dataset.slide !== undefined) return setSlide(Number(btn.dataset.slide));
    if (btn.hasAttribute("data-close")) return closeModal();
    if (btn.dataset.open) return openModal(btn.dataset.open);
    if (btn.dataset.modId) {
      const next = btn.getAttribute("aria-checked") !== "true";
      btn.setAttribute("aria-checked", String(next));
      return post("mod-toggle", { id: btn.dataset.modId, enabled: next });
    }
    if (btn.dataset.setting) {
      const next = btn.getAttribute("aria-checked") !== "true";
      btn.setAttribute("aria-checked", String(next));
      return post("setting", { key: btn.dataset.setting, enabled: next });
    }
    if (btn.dataset.panelCmd) {
      return post("panel-command", { command: btn.dataset.panelCmd });
    }
    if (btn.dataset.action) {
      return post(btn.dataset.action);
    }
  });

  addEventListener("keydown", (e) => {
    if (e.key === "Escape" && activeModal) closeModal();
  });

  if (webview) {
    webview.addEventListener("message", (e) => {
      const msg = e.data;
      if (!msg || typeof msg !== "object") return;
      if (msg.type === "state") renderState(msg);
      else if (msg.type === "mods") renderMods(msg);
      else if (msg.type === "toast" || msg.type === "error") showToast(msg.message);
    });
    post("ready");
  }
})();
