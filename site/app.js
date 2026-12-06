(() => {
  "use strict";

  const root = document.documentElement;
  const body = document.body;
  const $ = (selector, scope = document) => scope.querySelector(selector);
  const $$ = (selector, scope = document) => Array.from(scope.querySelectorAll(selector));
  const clamp = (value, min, max) => Math.min(max, Math.max(min, value));
  const lerp = (a, b, t) => a + (b - a) * t;
  const reducedQuery = window.matchMedia("(prefers-reduced-motion: reduce)");
  const fineQuery = window.matchMedia("(hover: hover) and (pointer: fine)");
  const stackedQuery = window.matchMedia("(max-width: 1023px), (max-height: 620px)");
  const reduced = () => reducedQuery.matches;
  const fine = () => fineQuery.matches && !reduced();
  const releasePage = "https://github.com/lolososka/zapret-discord-youtube/releases/latest";

  const ACCENTS = {
    mono: [242, 242, 242],
    cyan: [41, 196, 250],
    violet: [139, 87, 255],
    emerald: [35, 211, 162],
    rose: [255, 84, 121],
    amber: [255, 166, 68]
  };
  const ACCENT_ORDER = Object.keys(ACCENTS);
  const WARN = [240, 180, 65];
  const IDLE = [108, 108, 108];

  /* =====================================================================
     Release metadata
     ===================================================================== */
  const setText = (selector, value) => $$(selector).forEach((el) => { el.textContent = value; });

  const formatSize = (bytes) => {
    if (!Number.isFinite(bytes) || bytes <= 0) return null;
    const mib = bytes / 1024 / 1024;
    return `${new Intl.NumberFormat("ru-RU", { maximumFractionDigits: 1, minimumFractionDigits: mib < 10 ? 1 : 0 }).format(mib)} МБ`;
  };

  const parseVersions = (tag) => {
    const match = /^gui-v((?:0|[1-9]\d*)\.(?:0|[1-9]\d*)\.(?:0|[1-9]\d*))-flowseal-v([0-9a-z][0-9a-z._+\-]{0,63})-u[0-9a-f]{12}$/i.exec(tag || "");
    return match ? { gui: match[1], flowseal: match[2] } : {};
  };

  const findAsset = (assets, name) => (name ? assets.find((asset) => asset.name === name) : undefined);

  const applyRelease = (release) => {
    if (!release || release.draft || release.prerelease || !Array.isArray(release.assets)) return;
    const v = parseVersions(release.tag_name);
    const installer = findAsset(release.assets, v.gui && v.flowseal ? `zapret-control-center-setup-${v.gui}-flowseal-${v.flowseal}-win-x64.exe` : null);
    const portable = findAsset(release.assets, v.gui && v.flowseal ? `zapret-control-center-${v.gui}-flowseal-${v.flowseal}-win-x64.zip` : null);
    const primary = installer || portable;
    const checksum = release.assets.find((asset) => /^sha256sums\.txt$/i.test(asset.name || ""));
    const page = release.html_url || releasePage;
    const downloadUrl = primary?.browser_download_url || page;
    const size = formatSize(primary?.size);
    const kind = installer ? "Установщик EXE" : portable ? "Portable ZIP" : "GitHub Release";

    $$("[data-download-link]").forEach((link) => {
      link.href = downloadUrl;
      link.setAttribute("aria-label", primary ? `Скачать ${primary.name}` : "Открыть последний релиз");
    });
    $$("[data-portable-link]").forEach((link) => {
      link.href = portable?.browser_download_url || page;
      link.hidden = !(installer && portable);
      link.setAttribute("aria-label", portable ? `Скачать portable-сборку ${portable.name}` : "Открыть файлы последнего релиза");
    });
    $$("[data-checksum-link]").forEach((link) => { link.href = checksum?.browser_download_url || page; });
    $$("[data-release-link]").forEach((link) => { link.href = page; });

    if (v.gui) {
      setText("[data-gui-version]", v.gui);
      setText("[data-release-title]", `Zapret Control Center ${v.gui}`);
    } else if (release.name) {
      setText("[data-release-title]", release.name);
    }
    if (v.flowseal) setText("[data-flowseal-version]", v.flowseal);
    setText("[data-download-size]", size || "—");
    setText("[data-portable-size]", formatSize(portable?.size) || "WIN64");
    setText("[data-release-meta]", `Windows x64 · ${kind}${size ? ` · ${size}` : ""}`);

    if (release.published_at) {
      const date = new Date(release.published_at);
      if (!Number.isNaN(date.valueOf())) {
        setText("[data-published-note]", `Опубликовано ${new Intl.DateTimeFormat("ru-RU", { day: "numeric", month: "long", year: "numeric" }).format(date)}`);
      }
    }

    const schema = $('script[type="application/ld+json"]');
    if (schema && v.gui) {
      try {
        const data = JSON.parse(schema.textContent);
        data.softwareVersion = v.gui;
        data.downloadUrl = downloadUrl;
        schema.textContent = JSON.stringify(data);
      } catch { /* static metadata stays valid */ }
    }
  };

  const embedded = $("#release-data");
  if (embedded) {
    try { applyRelease(JSON.parse(embedded.textContent)); } catch { /* fallback markup stays usable */ }
  }
  fetch("./release.json", { cache: "no-store" })
    .then((response) => (response.ok ? response.json() : null))
    .then((data) => data && applyRelease(data))
    .catch(() => {});

  /* =====================================================================
     Split text
     ===================================================================== */
  const splitWords = (el) => {
    if (el.dataset.splitDone) return;
    el.dataset.splitDone = "1";
    let index = 0;
    const walk = (node) => {
      Array.from(node.childNodes).forEach((child) => {
        if (child.nodeType === Node.TEXT_NODE) {
          const frag = document.createDocumentFragment();
          child.textContent.split(/([ \t\n\r]+)/).forEach((part) => {
            if (!part) return;
            if (/^[ \t\n\r]+$/.test(part)) { frag.append(document.createTextNode(" ")); return; }
            const outer = document.createElement("span");
            const inner = document.createElement("span");
            outer.className = "w";
            inner.textContent = part;
            inner.style.setProperty("--wi", index++);
            outer.append(inner);
            frag.append(outer);
          });
          child.replaceWith(frag);
        } else if (child.nodeType === Node.ELEMENT_NODE && child.tagName !== "BR") {
          walk(child);
        }
      });
    };
    walk(el);
  };
  $$("[data-split]").forEach(splitWords);

  /* =====================================================================
     Reveal on scroll
     ===================================================================== */
  const countUp = (el) => {
    const target = Number(el.dataset.count) || 0;
    const format = (n) => Math.round(n).toLocaleString("ru-RU");
    if (reduced() || target === 0) { el.textContent = format(target); return; }
    const start = performance.now();
    const duration = 1600;
    const step = (now) => {
      const t = clamp((now - start) / duration, 0, 1);
      const eased = 1 - Math.pow(2, -10 * t);
      el.textContent = format(target * (t === 1 ? 1 : eased));
      if (t < 1) requestAnimationFrame(step);
    };
    el.textContent = "0";
    requestAnimationFrame(step);
  };

  const revealObserver = new IntersectionObserver((entries) => {
    entries.forEach((entry) => {
      if (!entry.isIntersecting) return;
      const el = entry.target;
      el.classList.add("is-in");
      $$("[data-count]", el).forEach(countUp);
      revealObserver.unobserve(el);
    });
  }, { rootMargin: "0px 0px -12% 0px", threshold: 0.08 });

  $$("[data-reveal], [data-split]:not([data-split='hero']), [data-wordmark]").forEach((el) => revealObserver.observe(el));

  /* =====================================================================
     Accent
     ===================================================================== */
  let accentName = ACCENTS[root.dataset.accent] ? root.dataset.accent : "mono";
  const syncSwatches = () => {
    $$("[data-accent-set]").forEach((button) => button.setAttribute("aria-checked", String(button.dataset.accentSet === accentName)));
  };
  syncSwatches();

  const setAccent = (name, origin) => {
    if (!ACCENTS[name] || name === accentName) return;
    const apply = () => {
      accentName = name;
      root.dataset.accent = name;
      syncSwatches();
      try { localStorage.setItem("zcc-accent", name); } catch { /* private mode */ }
    };
    if (!document.startViewTransition || reduced()) { apply(); return; }
    let x = innerWidth / 2;
    let y = innerHeight / 2;
    if (origin && origin.detail !== 0 && Number.isFinite(origin.clientX)) {
      x = origin.clientX; y = origin.clientY;
    } else if (origin?.currentTarget?.getBoundingClientRect) {
      const r = origin.currentTarget.getBoundingClientRect();
      x = r.left + r.width / 2; y = r.top + r.height / 2;
    }
    const radius = Math.hypot(Math.max(x, innerWidth - x), Math.max(y, innerHeight - y));
    const transition = document.startViewTransition(apply);
    transition.ready.then(() => {
      root.animate(
        { clipPath: [`circle(0px at ${x}px ${y}px)`, `circle(${radius}px at ${x}px ${y}px)`] },
        { duration: 800, easing: "cubic-bezier(.65,0,.35,1)", pseudoElement: "::view-transition-new(root)" }
      );
    }).catch(() => {});
  };

  $$("[data-accent-set]").forEach((button) => {
    button.addEventListener("click", (event) => setAccent(button.dataset.accentSet, event));
  });
  $$("[data-accent-cycle]").forEach((button) => {
    button.addEventListener("click", (event) => {
      const next = ACCENT_ORDER[(ACCENT_ORDER.indexOf(accentName) + 1) % ACCENT_ORDER.length];
      setAccent(next, event);
    });
  });

  /* =====================================================================
     Power dial
     ===================================================================== */
  const SVG_NS = "http://www.w3.org/2000/svg";
  const buildTicks = (group, count, cx, cy, inner, outer, majorInner, majorEvery) => {
    if (!group) return;
    for (let i = 0; i < count; i++) {
      const angle = (i / count) * Math.PI * 2 - Math.PI / 2;
      const major = majorEvery && i % majorEvery === 0;
      const r1 = major ? majorInner : inner;
      const line = document.createElementNS(SVG_NS, "line");
      line.setAttribute("x1", (cx + Math.cos(angle) * r1).toFixed(2));
      line.setAttribute("y1", (cy + Math.sin(angle) * r1).toFixed(2));
      line.setAttribute("x2", (cx + Math.cos(angle) * outer).toFixed(2));
      line.setAttribute("y2", (cy + Math.sin(angle) * outer).toFixed(2));
      line.setAttribute("class", major ? "tick is-major" : "tick");
      line.style.setProperty("--i", i);
      group.append(line);
    }
  };

  const dial = $("[data-dial]");
  const dialToggle = $("[data-dial-toggle]");
  buildTicks($("[data-dial-ticks]"), 60, 200, 200, 150, 162, 143, 5);
  buildTicks($("[data-mini-ticks]"), 36, 60, 60, 47, 53, 45, 0);

  const power = { state: "off", startedAt: 0, timer: 0, armTimer: 0, touched: false };
  const CAPTION = { off: "ОБХОД ВЫКЛЮЧЕН", arming: "ЗАПУСК…", on: "ОБХОД ВКЛЮЧЁН" };
  const PILL = { off: "ОСТАНОВЛЕН", arming: "ЗАПУСК", on: "АКТИВЕН" };
  const RAIL = { off: "ОСТАНОВЛЕНО", arming: "ЗАПУСК…", on: "ОБХОД АКТИВЕН" };

  const formatUptime = (ms) => {
    const total = Math.floor(ms / 1000);
    const h = Math.floor(total / 3600);
    const m = Math.floor((total % 3600) / 60);
    const s = total % 60;
    const pad = (n) => String(n).padStart(2, "0");
    return h ? `${h}:${pad(m)}:${pad(s)}` : `${pad(m)}:${pad(s)}`;
  };

  const renderUptime = () => {
    const text = power.state === "on" ? formatUptime(Date.now() - power.startedAt) : "00:00";
    setText("[data-dial-time]", text);
    setText("[data-win-uptime]", text);
  };

  const setPower = (state) => {
    power.state = state;
    body.dataset.power = state;
    if (dial) dial.dataset.state = state;
    setText("[data-dial-caption]", CAPTION[state]);
    setText("[data-status-text]", PILL[state]);
    $$("[data-win-pill]").forEach((pill) => { pill.lastChild.textContent = PILL[state]; });
    $$(".win__railfoot").forEach((el) => { el.lastChild.textContent = RAIL[state]; });
    $$(".wp-state").forEach((el) => { el.textContent = CAPTION[state]; });
    if (dialToggle) {
      dialToggle.setAttribute("aria-pressed", String(state === "on"));
      dialToggle.setAttribute("aria-label", state === "on" ? "Выключить обход (демонстрация)" : "Включить обход (демонстрация)");
    }
    renderUptime();
  };

  const ignite = () => {
    if (power.state !== "off") return;
    setPower("arming");
    power.armTimer = window.setTimeout(() => {
      power.startedAt = Date.now();
      setPower("on");
      if (dial && !reduced()) {
        dial.classList.remove("is-ignite");
        void dial.offsetWidth;
        dial.classList.add("is-ignite");
        window.setTimeout(() => dial.classList.remove("is-ignite"), 1100);
      }
      window.clearInterval(power.timer);
      power.timer = window.setInterval(renderUptime, 1000);
    }, reduced() ? 50 : 950);
  };

  const shutdown = () => {
    window.clearTimeout(power.armTimer);
    window.clearInterval(power.timer);
    setPower("off");
  };

  dialToggle?.addEventListener("click", () => {
    power.touched = true;
    if (power.state === "arming") return;
    if (power.state === "on") shutdown(); else ignite();
  });

  /* =====================================================================
     Boot → ready
     ===================================================================== */
  const heroTitle = $("[data-split='hero']");
  let isReady = false;
  const markReady = () => {
    if (isReady) return;
    isReady = true;
    body.classList.add("is-ready");
    if (heroTitle) {
      heroTitle.style.setProperty("--sd", "120ms");
      $$(".w > span", heroTitle).forEach((span) => span.style.setProperty("--sd", "120ms"));
      requestAnimationFrame(() => heroTitle.classList.add("is-in"));
    }
    window.setTimeout(() => { if (!power.touched) ignite(); }, reduced() ? 0 : 1000);
  };

  const boot = $("[data-boot]");
  const alreadyBooted = root.classList.contains("is-booted");
  if (!boot || alreadyBooted || reduced()) {
    boot?.classList.add("is-gone");
    requestAnimationFrame(() => requestAnimationFrame(markReady));
  } else {
    const word = $("[data-boot-word]", boot);
    if (word) {
      const letters = word.textContent.split("");
      word.textContent = "";
      letters.forEach((letter, i) => {
        const span = document.createElement("span");
        span.textContent = letter;
        span.style.setProperty("--i", i);
        word.append(span);
      });
    }
    const counter = $("[data-boot-count]", boot);
    const startedAt = performance.now();
    let finished = false;
    const tickCounter = (now) => {
      const t = clamp((now - startedAt) / 1300, 0, 1);
      const eased = t < 0.5 ? 4 * t * t * t : 1 - Math.pow(-2 * t + 2, 3) / 2;
      if (counter) counter.textContent = String(Math.round(eased * 100)).padStart(3, "0");
      if (t < 1 && !finished) requestAnimationFrame(tickCounter);
    };
    requestAnimationFrame(tickCounter);
    const finish = () => {
      if (finished) return;
      finished = true;
      if (counter) counter.textContent = "100";
      boot.classList.add("is-done");
      try { sessionStorage.setItem("zcc-booted", "1"); } catch { /* ignore */ }
      window.setTimeout(markReady, 380);
      window.setTimeout(() => boot.classList.add("is-gone"), 1300);
    };
    const bootTimer = window.setTimeout(finish, 1550);
    const skip = () => { window.clearTimeout(bootTimer); finish(); };
    boot.addEventListener("pointerdown", skip, { once: true });
    window.addEventListener("keydown", skip, { once: true });
  }

  /* =====================================================================
     Header: hide on scroll, progress, active link, hover pill
     ===================================================================== */
  const header = $("[data-header]");
  const progress = $("[data-progress]");
  const hero = $("[data-hero]");
  const navLinks = $$("[data-nav-link]");
  const navHover = $("[data-nav-hover]");
  const nav = $("[data-nav]");
  let lastY = scrollY;
  let menuOpen = false;

  const moveNavHover = (link) => {
    if (!navHover) return;
    if (!link) { navHover.style.opacity = "0"; return; }
    navHover.style.opacity = "1";
    navHover.style.width = `${link.offsetWidth}px`;
    navHover.style.transform = `translateX(${link.offsetLeft}px)`;
  };
  navLinks.forEach((link) => link.addEventListener("pointerenter", () => moveNavHover(link)));
  nav?.addEventListener("pointerleave", () => moveNavHover(null));

  const sectionMap = new Map(navLinks.map((link) => [link.getAttribute("href").slice(1), link]));
  const sectionObserver = new IntersectionObserver((entries) => {
    entries.forEach((entry) => {
      const link = sectionMap.get(entry.target.id);
      if (!link) return;
      if (entry.isIntersecting) {
        navLinks.forEach((other) => other.classList.toggle("is-active", other === link));
      } else if (link.classList.contains("is-active")) {
        link.classList.remove("is-active");
      }
    });
  }, { rootMargin: "-45% 0px -50% 0px" });
  sectionMap.forEach((_, id) => { const section = document.getElementById(id); if (section) sectionObserver.observe(section); });

  /* =====================================================================
     Showcase (sticky window)
     ===================================================================== */
  const show = $("[data-show]");
  const track = $(".show__sticky");
  const stage = $("[data-win-stage]");
  const win = $("[data-win]");
  const chapters = $$("[data-chapter]");
  const tabs = $$("[data-win-tab]");
  const pages = $$("[data-win-page]");
  const rail = $(".win__rail");
  const winTitle = $("[data-win-title]");
  const winSub = $("[data-win-sub]");
  const TITLES = ["Панель", "Стратегии", "Диагностика", "Журнал", "Настройки"];
  const SUBS = ["Обход DPI · Discord и YouTube", "22 профиля · автоподбор", "Система и доступ к сервисам", "winws · живой поток событий", "Оформление · акцент · поведение"];
  const pageHooks = [];
  let winIndex = -1;
  let stageVisible = false;

  pages.forEach((page) => page.removeAttribute("hidden"));

  const setWinPage = (index) => {
    if (index === winIndex) return;
    const previous = winIndex;
    winIndex = index;
    tabs.forEach((tab, i) => tab.classList.toggle("is-active", i === index));
    pages.forEach((page, i) => page.classList.toggle("is-active", i === index));
    chapters.forEach((chapter, i) => {
      chapter.classList.toggle("is-active", i === index);
      chapter.classList.toggle("is-done", i < index);
    });
    rail?.style.setProperty("--wi", index);
    const list = chapters[0]?.parentElement;
    if (list && stackedQuery.matches && chapters[index]) {
      list.scrollTo({ left: chapters[index].offsetLeft - list.offsetLeft - 20, behavior: reduced() ? "auto" : "smooth" });
    }
    if (winTitle) winTitle.textContent = TITLES[index];
    if (winSub) winSub.textContent = SUBS[index];
    const caption = $("[data-show-caption]");
    if (caption) {
      caption.classList.remove("is-swap");
      void caption.offsetWidth;
      caption.textContent = $(".chapter__body p", chapters[index])?.textContent || "";
      caption.classList.add("is-swap");
    }
    if (previous >= 0) pageHooks[previous]?.stop?.();
    if (stageVisible) pageHooks[index]?.start?.();
  };

  const trackMetrics = () => {
    const rect = track.getBoundingClientRect();
    const total = Math.max(1, rect.height - innerHeight);
    return { rect, total };
  };

  const goToChapter = (index) => {
    if (stackedQuery.matches || !track) { setWinPage(index); pauseAutoCycle(); return; }
    const { total } = trackMetrics();
    const top = track.getBoundingClientRect().top + scrollY + ((index + 0.5) / chapters.length) * total;
    window.scrollTo({ top, behavior: reduced() ? "auto" : "smooth" });
  };
  $$("[data-chapter-go]").forEach((button) => button.addEventListener("click", () => goToChapter(Number(button.dataset.chapterGo))));
  tabs.forEach((tab) => tab.addEventListener("click", () => goToChapter(Number(tab.dataset.winTab))));

  // Mobile auto-cycle
  let autoTimer = 0;
  let autoPausedUntil = 0;
  const pauseAutoCycle = () => { autoPausedUntil = Date.now() + 12000; };
  const runAutoCycle = () => {
    window.clearInterval(autoTimer);
    if (!stackedQuery.matches) return;
    autoTimer = window.setInterval(() => {
      if (!stageVisible || Date.now() < autoPausedUntil || document.hidden) return;
      setWinPage((winIndex + 1) % pages.length);
    }, 6500);
  };
  stackedQuery.addEventListener?.("change", () => { runAutoCycle(); onScroll(); });

  const stageObserver = new IntersectionObserver(([entry]) => {
    stageVisible = entry.isIntersecting;
    if (stageVisible) pageHooks[winIndex]?.start?.(); else pageHooks[winIndex]?.stop?.();
  }, { threshold: 0.15 });
  if (stage) stageObserver.observe(stage);

  // Tilt on the window
  if (stage && win) {
    stage.addEventListener("pointermove", (event) => {
      if (!fine() || stackedQuery.matches) return;
      const r = stage.getBoundingClientRect();
      const px = (event.clientX - r.left) / r.width - 0.5;
      const py = (event.clientY - r.top) / r.height - 0.5;
      stage.style.setProperty("--ty", `${(px * 5).toFixed(2)}deg`);
      stage.style.setProperty("--tx", `${(-py * 4).toFixed(2)}deg`);
    });
    stage.addEventListener("pointerleave", () => {
      stage.style.setProperty("--ty", "0deg");
      stage.style.setProperty("--tx", "0deg");
    });
  }

  /* --- Page: panel (scope + numbers) --- */
  (() => {
    const line = $("[data-scope-line]");
    const area = $("[data-scope-area]");
    const rx = $("[data-win-rx]");
    const tx = $("[data-win-tx]");
    if (!line || !area) return;
    const N = 72;
    const values = Array.from({ length: N }, (_, i) => 0.25 + 0.15 * Math.sin(i / 5));
    let raf = 0;
    let last = 0;
    let numbersAt = 0;
    let phase = 0;
    const level = () => (power.state === "on" ? 1 : power.state === "arming" ? 0.3 : 0.04);
    const nextValue = () => {
      phase += 0.35;
      const base = 0.22 + 0.12 * Math.sin(phase) + 0.08 * Math.sin(phase * 2.7);
      const spike = Math.random() < 0.07 ? Math.random() * 0.55 : 0;
      return clamp((base + spike + Math.random() * 0.06) * level(), 0.01, 0.98);
    };
    const render = () => {
      let d = "";
      for (let i = 0; i < N; i++) {
        const x = (i / (N - 1)) * 300;
        const y = 78 - values[i] * 74;
        d += `${i ? "L" : "M"}${x.toFixed(1)} ${y.toFixed(1)}`;
      }
      line.setAttribute("d", d);
      area.setAttribute("d", `${d}L300 80L0 80Z`);
    };
    const frame = (now) => {
      raf = requestAnimationFrame(frame);
      if (now - last < 110) return;
      last = now;
      values.shift();
      values.push(nextValue());
      render();
      if (now - numbersAt > 1000 && rx && tx) {
        numbersAt = now;
        const on = power.state === "on";
        rx.textContent = on ? (1.4 + Math.random() * 0.9).toFixed(2).replace(".", ",") : "0,00";
        tx.textContent = on ? String(Math.round(160 + Math.random() * 120)) : "0";
      }
    };
    render();
    pageHooks[0] = {
      start() { if (!raf && !reduced()) raf = requestAnimationFrame(frame); },
      stop() { cancelAnimationFrame(raf); raf = 0; }
    };
  })();

  /* --- Page: strategies (auto-select) --- */
  (() => {
    const list = $("[data-auto-list]");
    const bar = $("[data-auto-bar]");
    const count = $("[data-auto-count]");
    if (!list) return;
    const rows = $$("li", list).slice(1);
    const results = [["✓ 184 мс", true], ["✓ 231 мс", true], ["✕ timeout", false], ["✓ 207 мс", true], ["✓ 259 мс", true], ["✕ 403", false]];
    let timers = [];
    const clear = () => { timers.forEach(window.clearTimeout); timers = []; };
    const reset = () => {
      rows.forEach((row) => {
        row.classList.remove("is-scan");
        const res = $(".wp-res", row);
        res.textContent = "";
        res.className = "wp-res";
      });
      bar?.style.setProperty("--ap", ".04");
      if (count) count.textContent = "1";
    };
    const run = () => {
      clear();
      reset();
      rows.forEach((row, i) => {
        timers.push(window.setTimeout(() => {
          rows.forEach((r) => r.classList.remove("is-scan"));
          row.classList.add("is-scan");
          const res = $(".wp-res", row);
          res.textContent = "…";
          if (count) count.textContent = String(Math.min(22, 2 + Math.round((i * 20) / Math.max(1, rows.length - 1))));
          bar?.style.setProperty("--ap", String(0.08 + ((i + 1) / rows.length) * 0.9));
        }, 400 + i * 700));
        timers.push(window.setTimeout(() => {
          const res = $(".wp-res", row);
          const [text, ok] = results[i];
          res.textContent = text;
          res.classList.add(ok ? "is-ok" : "is-bad");
          row.classList.remove("is-scan");
        }, 950 + i * 700));
      });
      timers.push(window.setTimeout(() => {
        if (count) count.textContent = "22";
        bar?.style.setProperty("--ap", "1");
      }, 400 + rows.length * 700));
      timers.push(window.setTimeout(run, 2600 + rows.length * 700));
    };
    pageHooks[1] = { start: () => (reduced() ? null : run()), stop: clear };
  })();

  /* --- Page: diagnostics --- */
  (() => {
    const items = $$("[data-checks] li");
    let timers = [];
    const clear = () => { timers.forEach(window.clearTimeout); timers = []; };
    const run = () => {
      clear();
      items.forEach((item) => item.classList.remove("is-run", "is-done"));
      if (reduced()) { items.forEach((item) => item.classList.add("is-done")); return; }
      items.forEach((item, i) => {
        timers.push(window.setTimeout(() => item.classList.add("is-run"), 250 + i * 520));
        timers.push(window.setTimeout(() => { item.classList.remove("is-run"); item.classList.add("is-done"); }, 750 + i * 520));
      });
    };
    pageHooks[2] = { start: run, stop: clear };
  })();

  /* --- Page: log --- */
  (() => {
    const log = $("[data-log]");
    if (!log) return;
    const script = [
      ["i", "INFO", "winws: загружен профиль general (ALT)"],
      ["i", "INFO", "hostlist: list-general.txt · 312 доменов"],
      ["i", "INFO", "hostlist: user · 6 доменов, 1 исключение"],
      ["o", "OK", "WinDivert: фильтр tcp 80,443 · udp 443,50000-50100"],
      ["i", "INFO", "desync: fake,multisplit · ttl 4"],
      ["o", "OK", "youtube.com → 200 · 148 мс"],
      ["o", "OK", "discord.com/api → 200 · 96 мс"],
      ["w", "WARN", "служба Windows не установлена"],
      ["i", "INFO", "пакетов/с: 412 · приём 1,8 МБ/с"],
      ["o", "OK", "googlevideo.com → 206 · 172 мс"],
      ["i", "INFO", "игровой фильтр: выключен"],
      ["o", "OK", "обновления: 1.20.0 — актуальная версия"]
    ];
    let index = 0;
    let timer = 0;
    const stamp = () => new Date().toLocaleTimeString("ru-RU", { hour12: false });
    const push = () => {
      const [level, label, text] = script[index % script.length];
      index++;
      const p = document.createElement("p");
      p.innerHTML = `<time>${stamp()}</time><b class="lv-${level}">${label}</b><span></span>`;
      p.lastChild.textContent = text;
      log.append(p);
      while (log.children.length > 16) log.firstElementChild.remove();
    };
    for (let i = 0; i < 7; i++) push();
    pageHooks[3] = {
      start() { window.clearInterval(timer); if (!reduced()) timer = window.setInterval(push, 700); },
      stop() { window.clearInterval(timer); timer = 0; }
    };
  })();

  /* --- Page: settings --- */
  pageHooks[4] = { start() {}, stop() {} };
  $$("[data-seg]").forEach((seg) => {
    const buttons = $$("button", seg);
    buttons.forEach((button, i) => button.addEventListener("click", () => {
      buttons.forEach((b) => b.classList.toggle("is-on", b === button));
      seg.style.setProperty("--si", i);
    }));
  });

  setWinPage(0);
  runAutoCycle();

  /* =====================================================================
     Scroll loop (header, hero parallax, showcase progress)
     ===================================================================== */
  let scrollQueued = false;
  function onScroll() {
    scrollQueued = false;
    const y = scrollY;
    const doc = document.documentElement.scrollHeight - innerHeight;
    if (progress) progress.style.setProperty("--p", doc > 0 ? (y / doc).toFixed(4) : "0");

    if (header) {
      header.classList.toggle("is-top", y < 30);
      if (!menuOpen) {
        if (y > 160 && y > lastY + 6) header.classList.add("is-hidden");
        else if (y < lastY - 6 || y < 160) header.classList.remove("is-hidden");
      }
    }
    lastY = y;

    if (hero && !reduced()) {
      const hp = clamp(y / (hero.offsetHeight * 0.95), 0, 1);
      hero.style.setProperty("--hp", hp.toFixed(4));
    }

    if (track && stage && chapters.length) {
      if (stackedQuery.matches) {
        stage.style.setProperty("--enter", "1");
      } else {
        const { rect, total } = trackMetrics();
        const enter = clamp(1 - rect.top / innerHeight, 0, 1);
        stage.style.setProperty("--enter", reduced() ? "1" : (1 - Math.pow(1 - enter, 3)).toFixed(4));
        const p = clamp(-rect.top / total, 0, 0.9999);
        const scaled = p * chapters.length;
        const index = Math.floor(scaled);
        setWinPage(index);
        chapters[index]?.style.setProperty("--cp", (scaled - index).toFixed(4));
      }
    }
  }
  const queueScroll = () => {
    if (scrollQueued) return;
    scrollQueued = true;
    requestAnimationFrame(onScroll);
  };
  window.addEventListener("scroll", queueScroll, { passive: true });
  window.addEventListener("resize", queueScroll);
  onScroll();

  /* =====================================================================
     Mobile menu
     ===================================================================== */
  const menu = $("[data-menu]");
  const menuToggle = $("[data-menu-toggle]");
  const setMenu = (open) => {
    if (!menu || !menuToggle) return;
    menuOpen = open;
    menuToggle.setAttribute("aria-expanded", String(open));
    $(".sr-only", menuToggle).textContent = open ? "Закрыть меню" : "Меню";
    root.style.overflow = open ? "hidden" : "";
    if (open) {
      header?.classList.remove("is-hidden");
      menu.hidden = false;
      requestAnimationFrame(() => requestAnimationFrame(() => menu.classList.add("is-open")));
    } else {
      menu.classList.remove("is-open");
      window.setTimeout(() => { if (!menuOpen) menu.hidden = true; }, reduced() ? 0 : 700);
    }
  };
  menuToggle?.addEventListener("click", () => setMenu(!menuOpen));
  $$("a, button", menu || document.createElement("div")).forEach((el) => el.addEventListener("click", () => setMenu(false)));
  window.addEventListener("keydown", (event) => { if (event.key === "Escape" && menuOpen) setMenu(false); });
  window.matchMedia("(min-width: 961px)").addEventListener?.("change", (e) => { if (e.matches && menuOpen) setMenu(false); });

  /* =====================================================================
     Download dialog
     ===================================================================== */
  const dialog = $("[data-download-dialog]");
  const dlStatus = $("[data-download-status]");
  const openDownload = () => {
    if (!dialog) { window.location.href = releasePage; return; }
    if (dlStatus) dlStatus.textContent = "";
    if (typeof dialog.showModal === "function") dialog.showModal(); else dialog.setAttribute("open", "");
  };
  $$("[data-download-open]").forEach((button) => button.addEventListener("click", openDownload));
  $$("[data-download-close]").forEach((button) => button.addEventListener("click", () => dialog?.close()));
  dialog?.addEventListener("click", (event) => { if (event.target === dialog) dialog.close(); });
  $$("[data-download-link], [data-portable-link]", dialog || document.createElement("div")).forEach((link) => {
    link.addEventListener("click", () => {
      if (dlStatus) dlStatus.textContent = "Загрузка началась — файл появится в папке «Загрузки».";
    });
  });

  /* =====================================================================
     FAQ accordion (smooth height)
     ===================================================================== */
  const faqItems = $$("[data-faq] details");
  const running = new WeakMap();
  const easing = "cubic-bezier(.16,1,.3,1)";
  const closeItem = (item) => {
    const answer = $(".faq__a", item);
    running.get(item)?.cancel();
    if (reduced()) { item.open = false; return; }
    const anim = answer.animate([{ height: `${answer.offsetHeight}px`, opacity: 1 }, { height: "0px", opacity: 0 }], { duration: 420, easing });
    running.set(item, anim);
    anim.onfinish = () => { item.open = false; running.delete(item); };
  };
  const openItem = (item) => {
    const answer = $(".faq__a", item);
    running.get(item)?.cancel();
    item.open = true;
    if (reduced()) return;
    const height = answer.scrollHeight;
    const anim = answer.animate([{ height: "0px", opacity: 0 }, { height: `${height}px`, opacity: 1 }], { duration: 560, easing });
    running.set(item, anim);
    anim.onfinish = () => running.delete(item);
  };
  faqItems.forEach((item) => {
    $("summary", item).addEventListener("click", (event) => {
      event.preventDefault();
      if (item.open && !running.has(item)) closeItem(item);
      else if (!item.open || running.has(item)) {
        faqItems.forEach((other) => { if (other !== item && other.open) closeItem(other); });
        openItem(item);
      }
    });
  });

  /* =====================================================================
     Update chain
     ===================================================================== */
  const chain = $("[data-chain]");
  const chainSteps = $$("[data-chain-step]");
  const chainFill = $("[data-chain-fill]");
  const chainButton = $("[data-chain-run]");
  const chainLabel = $("[data-chain-label]");
  const hashEl = $("[data-hash]");
  const HASH = hashEl ? hashEl.textContent : "";
  let chainBusy = false;
  let chainTimers = [];

  const scramble = (el, finalText, duration) => {
    if (!el) return;
    const hex = "0123456789abcdef";
    const start = performance.now();
    const step = (now) => {
      const t = clamp((now - start) / duration, 0, 1);
      el.textContent = finalText.split("").map((ch, i) => {
        if (ch === " ") return " ";
        return i / finalText.length < t ? ch : hex[Math.floor(Math.random() * 16)];
      }).join("");
      if (t < 1) requestAnimationFrame(step);
    };
    requestAnimationFrame(step);
  };

  const runChain = () => {
    if (chainBusy || !chain) return;
    chainBusy = true;
    chainTimers.forEach(window.clearTimeout);
    chainTimers = [];
    chainSteps.forEach((step) => step.classList.remove("is-active", "is-done"));
    chainFill?.style.setProperty("--cf", "0");
    chainButton?.classList.add("is-running");
    if (chainLabel) chainLabel.textContent = "Проверяем…";
    const stepTime = reduced() ? 10 : 950;
    chainSteps.forEach((step, i) => {
      chainTimers.push(window.setTimeout(() => {
        step.classList.add("is-active");
        if (i === 1) scramble(hashEl, HASH, stepTime * 0.9);
      }, i * stepTime));
      chainTimers.push(window.setTimeout(() => {
        step.classList.remove("is-active");
        step.classList.add("is-done");
        const fill = chainSteps.length > 1 ? Math.min(1, (i + 1) / (chainSteps.length - 1)) : 1;
        chainFill?.style.setProperty("--cf", String(fill));
      }, i * stepTime + stepTime * 0.8));
    });
    chainTimers.push(window.setTimeout(() => {
      chainBusy = false;
      chainButton?.classList.remove("is-running");
      if (chainLabel) chainLabel.textContent = "Цепочка цела · ещё раз";
    }, chainSteps.length * stepTime));
  };
  chainButton?.addEventListener("click", runChain);
  if (chain) {
    const chainObserver = new IntersectionObserver(([entry]) => {
      if (entry.isIntersecting) { runChain(); chainObserver.disconnect(); }
    }, { threshold: 0.5 });
    chainObserver.observe(chain);
  }

  /* =====================================================================
     Phone toggle
     ===================================================================== */
  const phone = $(".phone");
  const phoneState = $("[data-phone-state]");
  if (phone) {
    const setPhone = (on) => {
      phone.classList.toggle("is-on", on);
      if (phoneState) phoneState.textContent = on ? "VPN · ВКЛ" : "VPN · ВЫКЛ";
    };
    setPhone(true);
    let phoneVisible = false;
    new IntersectionObserver(([entry]) => { phoneVisible = entry.isIntersecting; }).observe(phone);
    $("[data-phone-toggle]")?.addEventListener("click", () => setPhone(!phone.classList.contains("is-on")));
    window.setInterval(() => {
      if (phoneVisible && !reduced() && !document.hidden) setPhone(!phone.classList.contains("is-on"));
    }, 3200);
  }

  /* =====================================================================
     Pointer effects: spotlight, magnetic, cursor glow, dial tilt, wordmark
     ===================================================================== */
  $$(".spot").forEach((card) => {
    card.addEventListener("pointermove", (event) => {
      const r = card.getBoundingClientRect();
      card.style.setProperty("--mx", `${event.clientX - r.left}px`);
      card.style.setProperty("--my", `${event.clientY - r.top}px`);
    });
  });

  $$("[data-magnetic]").forEach((el) => {
    el.addEventListener("pointermove", (event) => {
      if (!fine()) return;
      const r = el.getBoundingClientRect();
      const dx = event.clientX - (r.left + r.width / 2);
      const dy = event.clientY - (r.top + r.height / 2);
      el.style.setProperty("--bx", `${(dx * 0.18).toFixed(1)}px`);
      el.style.setProperty("--by", `${(dy * 0.3).toFixed(1)}px`);
    });
    el.addEventListener("pointerleave", () => {
      el.style.setProperty("--bx", "0px");
      el.style.setProperty("--by", "0px");
    });
  });

  const glow = $("[data-cursor-glow]");
  const pointer = { x: -999, y: -999, gx: -999, gy: -999, active: false, inHero: false, hx: 0, hy: 0 };
  let glowRaf = 0;
  const glowFrame = () => {
    pointer.gx = lerp(pointer.gx, pointer.x, 0.12);
    pointer.gy = lerp(pointer.gy, pointer.y, 0.12);
    glow.style.setProperty("--cx", `${pointer.gx.toFixed(1)}px`);
    glow.style.setProperty("--cy", `${pointer.gy.toFixed(1)}px`);
    if (Math.abs(pointer.gx - pointer.x) > 0.5 || Math.abs(pointer.gy - pointer.y) > 0.5) glowRaf = requestAnimationFrame(glowFrame);
    else glowRaf = 0;
  };
  window.addEventListener("pointermove", (event) => {
    if (event.pointerType !== "mouse") return;
    if (pointer.x === -999) { pointer.gx = event.clientX; pointer.gy = event.clientY; }
    pointer.x = event.clientX;
    pointer.y = event.clientY;
    if (glow && fine()) {
      glow.classList.add("is-on");
      if (!glowRaf) glowRaf = requestAnimationFrame(glowFrame);
    }
  }, { passive: true });
  document.addEventListener("pointerleave", () => glow?.classList.remove("is-on"));

  if (hero && dial) {
    hero.addEventListener("pointermove", (event) => {
      if (!fine()) return;
      const r = dial.getBoundingClientRect();
      const px = clamp((event.clientX - (r.left + r.width / 2)) / innerWidth, -0.5, 0.5);
      const py = clamp((event.clientY - (r.top + r.height / 2)) / innerHeight, -0.5, 0.5);
      dial.style.setProperty("--tilt-y", `${(px * 16).toFixed(2)}deg`);
      dial.style.setProperty("--tilt-x", `${(-py * 16).toFixed(2)}deg`);
    });
    hero.addEventListener("pointerleave", () => {
      dial.style.setProperty("--tilt-y", "0deg");
      dial.style.setProperty("--tilt-x", "0deg");
    });
  }

  const wordmark = $("[data-wordmark]");
  if (wordmark) {
    const letters = $$("span", wordmark);
    letters.forEach((letter, i) => letter.style.setProperty("--i", i));
    wordmark.addEventListener("pointermove", (event) => {
      letters.forEach((letter) => {
        const r = letter.getBoundingClientRect();
        letter.style.setProperty("--lx", `${event.clientX - r.left}px`);
        letter.style.setProperty("--ly", `${event.clientY - r.top}px`);
      });
    });
    wordmark.addEventListener("pointerleave", () => letters.forEach((letter) => letter.style.setProperty("--lx", "-400px")));
  }

  /* =====================================================================
     Hero dot field
     ===================================================================== */
  (() => {
    const canvas = $("[data-field]");
    if (!canvas || !hero) return;
    const ctx = canvas.getContext("2d");
    let width = 0;
    let height = 0;
    let dpr = 1;
    let cols = 0;
    let rows = 0;
    let gap = 34;
    let raf = 0;
    let visible = true;
    const color = [...IDLE];
    const local = { x: -9999, y: -9999, tx: -9999, ty: -9999 };

    const resize = () => {
      const r = hero.getBoundingClientRect();
      dpr = Math.min(window.devicePixelRatio || 1, 2);
      width = r.width;
      height = r.height;
      gap = width < 700 ? 28 : 34;
      canvas.width = Math.round(width * dpr);
      canvas.height = Math.round(height * dpr);
      cols = Math.ceil(width / gap) + 1;
      rows = Math.ceil(height / gap) + 1;
      ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
      if (reduced()) draw(0);
    };

    const target = () => (power.state === "on" ? ACCENTS[accentName] : power.state === "arming" ? WARN : IDLE);

    const draw = (time) => {
      const t = target();
      for (let i = 0; i < 3; i++) color[i] = lerp(color[i], t[i], 0.05);
      local.x = lerp(local.x, local.tx, 0.14);
      local.y = lerp(local.y, local.ty, 0.14);
      const [r, g, b] = color.map(Math.round);
      const live = power.state === "on" ? 1 : 0.4;
      ctx.clearRect(0, 0, width, height);
      const radius = 180;
      const cx = width * 0.72;
      const cy = height * 0.5;
      const offX = (width - (cols - 1) * gap) / 2;
      const offY = (height - (rows - 1) * gap) / 2;
      const near = [];
      for (let yi = 0; yi < rows; yi++) {
        for (let xi = 0; xi < cols; xi++) {
          let x = offX + xi * gap;
          let y = offY + yi * gap;
          const dc = Math.hypot(x - cx, y - cy);
          const wave = 0.5 + 0.5 * Math.sin(dc / 46 - time / 900);
          let alpha = 0.05 + wave * 0.06 * live;
          const dx = x - local.x;
          const dy = y - local.y;
          const dist = Math.hypot(dx, dy);
          if (dist < radius) {
            const k = 1 - dist / radius;
            const push = k * k * 10;
            x += (dx / (dist || 1)) * push;
            y += (dy / (dist || 1)) * push;
            alpha += k * 0.75;
            near.push([x, y, k, xi, yi]);
          }
          ctx.fillStyle = `rgba(${r},${g},${b},${Math.min(alpha, 0.95).toFixed(3)})`;
          ctx.fillRect(x - 0.8, y - 0.8, 1.6, 1.6);
        }
      }
      if (near.length) {
        ctx.lineWidth = 1;
        const lookup = new Map(near.map((p) => [`${p[3]},${p[4]}`, p]));
        near.forEach(([x, y, k, xi, yi]) => {
          [[1, 0], [0, 1], [1, 1]].forEach(([ox, oy]) => {
            const other = lookup.get(`${xi + ox},${yi + oy}`);
            if (!other) return;
            const a = Math.min(k, other[2]) * 0.45;
            ctx.strokeStyle = `rgba(${r},${g},${b},${a.toFixed(3)})`;
            ctx.beginPath();
            ctx.moveTo(x, y);
            ctx.lineTo(other[0], other[1]);
            ctx.stroke();
          });
        });
      }
    };

    const frame = (time) => {
      raf = requestAnimationFrame(frame);
      draw(time);
    };
    const play = () => {
      if (raf || reduced() || !visible || document.hidden) return;
      raf = requestAnimationFrame(frame);
    };
    const pause = () => { cancelAnimationFrame(raf); raf = 0; };

    hero.addEventListener("pointermove", (event) => {
      const r = hero.getBoundingClientRect();
      local.tx = event.clientX - r.left;
      local.ty = event.clientY - r.top;
      if (local.x < -999) { local.x = local.tx; local.y = local.ty; }
    });
    hero.addEventListener("pointerleave", () => { local.tx = -9999; local.ty = -9999; });
    new IntersectionObserver(([entry]) => { visible = entry.isIntersecting; if (visible) play(); else pause(); }).observe(hero);
    document.addEventListener("visibilitychange", () => (document.hidden ? pause() : play()));
    reducedQuery.addEventListener?.("change", () => { pause(); resize(); play(); });
    window.addEventListener("resize", resize);
    resize();
    play();
  })();

  /* =====================================================================
     Easter egg: type "fsociety"
     ===================================================================== */
  const egg = $("[data-egg]");
  let typed = "";
  const closeEgg = () => { if (egg) egg.hidden = true; };
  window.addEventListener("keydown", (event) => {
    if (!egg) return;
    if (!egg.hidden && (event.key === "Escape" || event.key === "Enter")) { closeEgg(); return; }
    if (event.key.length !== 1 || event.ctrlKey || event.metaKey || event.altKey) return;
    const target = event.target;
    if (target instanceof HTMLElement && (target.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(target.tagName))) return;
    typed = (typed + event.key.toLowerCase()).slice(-8);
    if (typed === "fsociety") { egg.hidden = false; typed = ""; }
  });
  egg?.addEventListener("click", closeEgg);
})();
