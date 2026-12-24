// Purgia website - language and theme switch, clickable app window, latest release info. No trackers, no cookies.
(() => {
  const REPO = "LUKICSLA/Purgia";

  /* ---------- Translations (EN is in the HTML, SK lives here) ---------- */
  const SK = {
    "nav.features": "Funkcie",
    "nav.safety": "Bezpečnosť",
    "nav.download": "Stiahnuť",
    "hero.title": "Čistý disk.<br><span class=\"grad\">Rýchle PC.</span>",
    "hero.lead": "Purgia ti povie, čo tvoj počítač potrebuje a prečo. Vyčistí nepotrebné súbory, ukáže, čo zaberá disk, vráti zmazané súbory, úplne odstráni programy a natrvalo vymaže dáta.",
    "hero.download": "Stiahnuť pre Windows",
    "hero.more": "Čo to vie?",
    "hero.eyebrow": "Zadarmo a open source pre Windows 10 a 11",
    "hero.meta": "Bez reklám, bez telemetrie a bez účtu.",
    "demo.title": "Prehľad",
    "demo.head": "Odporúčané pre tento PC",
    "demo.scanning": "Zisťujem stav tohto PC…",
    "demo.done": "Tri kroky sa teraz oplatia, najdôležitejší je prvý.",
    "guide.title": "Nemusíš vedieť, kde začať",
    "guide.rec.t": "Najviac tri kroky",
    "guide.rec": "Najdôležitejší je prvý, každý má dôvod, namerané čísla a tlačidlo na správnu stránku. Ak netreba nič robiť, povie to.",
    "guide.learn.t": "Učí sa, čo sa oplatí",
    "guide.learn": "Cache, ktorá sa za pár dní znova naplní, už na čistenie neodporúča. Čo sa naučí, ostáva v tvojom PC a dá sa to vymazať.",
    "guide.tour.t": "Prevedie ťa aplikáciou",
    "guide.tour": "Klikni v aplikácii na Purgi a povie ti, na čo je daná stránka a kde začať. Nechýba ani krátka prehliadka a zabudovaná príručka (F1).",
    "why": "Na väčšine počítačov sa nazbiera kopa samostatných nástrojov: čistič, analyzátor disku, program na obnovu, defragmentátor, odinštalátor, skartovačka súborov. Purgia je všetko v jednom a povie ti, čo z toho sa práve teraz oplatí otvoriť.",
    "feat.title": "Čo v nej nájdeš",
    "feat.sub": "Každá stránka najprv vysvetlí, čo urobí. Nič sa nezmaže bez toho, aby si to predtým videl.",
    "feat.clean.t": "Čistenie a register",
    "feat.clean.l": "<li>Vyše 60 kategórií: Windows, prehliadače, aplikácie, cache grafiky, vývojárske nástroje</li><li>Hĺbkový sken celého PC a vlastné pravidlá čistenia</li><li>Zabudnuté inštalátory v priečinku Windows, často niekoľko GB</li><li>Položky registra len vtedy, keď cieľ preukázateľne neexistuje, so zálohou .reg</li>",
    "feat.analyze.t": "Analýza disku",
    "feat.analyze.l": "<li>Mapa obsadenia a zmeny od poslednej analýzy</li><li>Veľké súbory, duplikáty a podobné fotky</li><li>Duplikáty nahradené pevnými odkazmi - žiadna kópia sa nestratí</li><li>Staré inštalátory a rozbalené archívy v Stiahnutých, predpoveď zaplnenia disku</li>",
    "feat.recover.t": "Obnova súborov",
    "feat.recover.l": "<li>NTFS, FAT, exFAT a RAW disky, USB kľúče a SD karty</li><li>Hĺbkové prehľadanie, ktoré poskladá aj fragmentované súbory</li><li>Body obnovenia, história mazania a neuložené dokumenty</li><li>Oprava poškodených fotiek a dokumentov</li>",
    "feat.defrag.t": "Disky",
    "feat.defrag.l": "<li>Stav, teplota a rýchlosť každého disku</li><li>Test povrchu nájde chybné sektory aj súbory na nich, na každom súborovom systéme</li><li>Defragmentácia NTFS, FAT32 aj exFAT - aj externých diskov</li><li>Týždenná defragmentácia pevných diskov, keď sa PC nepoužíva</li>",
    "feat.perf.t": "Výkon",
    "feat.perf.l": "<li>Uspávanie aplikácií na pozadí - Wake up vráti všetko späť</li><li>Čo zaberá RAM a jej bezpečné uvoľnenie</li><li>Programy pri štarte, naplánované úlohy a čas štartu</li><li>Ovládače z Windows Update a od NVIDIA, odstránenie starých verzií</li><li>Hromadná aktualizácia zastaraných programov</li>",
    "feat.more.t": "Miesto a automatika",
    "feat.more.l": "<li>Stiahnuté súbory z OneDrive, Dropboxu a iCloudu späť len v cloude</li><li>Kompresia priečinkov a presun priečinkov na iný disk</li><li>Monitor v lište, ktorý vie vyčistiť disk, keď dochádza miesto, a plánované čistenie</li><li>Svetlá a tmavá téma podľa Windows</li>",
    "feat.uninst.t": "Úplná odinštalácia",
    "feat.uninst.l": "<li>Zvyšky po každej odinštalácii - rýchly alebo hĺbkový sken registra</li><li>Viac programov naraz, potichu, ak to program dovolí</li><li>Vynútené odstránenie pokazených programov, inštalácia so sledovaním</li><li>Bod obnovenia vopred, staré zvyšky, pravý klik v Prieskumníkovi</li>",
    "feat.erase.t": "Bezpečné mazanie",
    "feat.erase.l": "<li>NIST 800-88, DoD 5220.22-M, Gutmann a 12 ďalších štandardov</li><li>Súbory, priečinky, voľné miesto, oddiely aj celé disky</li><li>Posledný prechod spätne overený, TRIM na SSD</li><li>Pravý klik v Prieskumníkovi alebo prepis všetkého, čo Purgia zmaže</li>",
    "feat.priv.t": "Súkromie",
    "feat.priv.l": "<li>Nájde rozšírenia prehliadačov s prístupom ku všetkým webom</li><li>Odstránenie GPS polohy z fotiek bez straty kvality</li><li>Odstránenie autora, firmy a autorov komentárov z PDF, Wordu, Excelu a PowerPointu</li><li>História, relácie a cookies - len keď si to vyberieš</li><li>Žiadny účet, žiadna telemetria, nič sa nikam neposiela</li>",
    "sec.title": "Opatrná od základu",
    "sec.links.t": "Žiadne úniky z priečinkov",
    "sec.links": "Pri mazaní nikdy nevstupuje do junctionov ani symbolických odkazov",
    "sec.prot.t": "Chránené priečinky",
    "sec.prot": "Windows, Program Files, tvoj profil a dokumenty sa nikdy nezmažú ako celok",
    "sec.bin.t": "Najprv do koša",
    "sec.bin": "Nástroje presúvajú súbory do koša; dočasné súbory až po 24&nbsp;h",
    "sec.reg.t": "Zálohy registra",
    "sec.reg": "Každá oprava registra sa zálohuje a dá sa vrátiť jedným klikom",
    "sec.rec.t": "Obnova iba číta",
    "sec.rec": "Hľadanie nikdy nezapisuje na zdrojový disk; uloženie na ten istý disk je možné až po varovaní",
    "sec.left.t": "Zvyšky dvakrát overené",
    "sec.left": "Priečinok s iným nainštalovaným programom sa nikdy neponúkne; neisté položky ostanú neoznačené",
    "sec.wipe.t": "Žiadne mazanie omylom",
    "sec.wipe": "Disk s Windows sa vybrať nedá; oddiel aj disk potvrdíš ich napísaním",
    "sec.uac.t": "Bez admin práv",
    "sec.uac": "Štartuje bez UAC - administrátorské práva len keď ich nástroj potrebuje",
    "sec.note": "Každý zmazaný súbor sa zapíše do logu v <code>%LocalAppData%\\PurgiaData\\logs</code>.",
    "know.title": "Dobré vedieť",
    "know.admin.t": "Niektoré nástroje chcú admina",
    "know.admin": "Kategórie Windows, obnova súborov, defragmentácia a služby potrebujú administrátorské práva. Použi <em>Run as administrator</em> vľavo dole v okne.",
    "know.backup.t": "Pred veľkými zmenami zálohuj",
    "know.backup": "Purgia vytvára body obnovenia a zálohy registra, no pri defragmentácii, ovládačoch a službách sa vlastná záloha vždy oplatí.",
    "know.personal.t": "Osobný projekt",
    "know.personal": "Purgiu robí jeden vývojár a je bez záruky. Našiel si chybu? <a href=\"https://github.com/LUKICSLA/Purgia/issues\" target=\"_blank\" rel=\"noopener\">Nahlás ju na GitHube</a>.",
    "dl.title": "Stiahni si Purgiu",
    "dl.sub": "Windows 10 (1607+) alebo 11, 64-bit. Inštaluje sa do Program Files, nepotrebuje .NET a aktualizuje sa sama. Setup.exe pre inštaláciu bez admin práv je medzi všetkými verziami.",
    "dl.btn": "Stiahnuť Purgiu",
    "dl.zip": "Portable zip",
    "dl.all": "Všetky verzie a zmeny",
    "dl.ss": "Súbor nie je digitálne podpísaný, takže Windows môže zobraziť varovanie. Klikni na <em>Ďalšie informácie</em> a potom <em>Spustiť aj tak</em>.",
    "dl.verify.t": "Over si súbor",
    "dl.verify": "Porovnaj SHA-256 s hodnotou pri vydaní:",
    "demo.note": "Preklikaj si okno: každá stránka ukazuje, čo daná časť Purgie robí. Čísla sú len príklad a samotná aplikácia je v angličtine.",
    "feat.clean.q": "Keď sa disk plní a chceš vedieť, čo môže ísť preč.",
    "feat.analyze.q": "Keď nevieš, čo zabralo všetko miesto.",
    "feat.recover.q": "Keď si zmazal niečo, čo ešte potrebuješ.",
    "feat.defrag.q": "Keď je disk pomalý, hlučný alebo jednoducho starý.",
    "feat.perf.q": "Keď PC dlho štartuje alebo mu dochádza pamäť.",
    "feat.uninst.q": "Keď je program preč, ale jeho súbory nie.",
    "feat.erase.q": "Keď predávaš počítač alebo dávaš disk ďalej.",
    "feat.priv.q": "Keď fotka alebo dokument nemá prezradiť viac než ty.",
    "feat.more.q": "Keď má miesto ostať voľné a nechceš naň myslieť.",
    "sec.never": "Čo nikdy neurobí",
    "sec.yours": "Čo vrátiš späť alebo rozhodneš ty",
    "dl.s1.t": "Spusti inštalátor",
    "dl.s1": "Alebo rozbaľ portable zip kamkoľvek a spusti Purgia.exe.",
    "dl.s2.t": "Prejdi cez SmartScreen",
    "dl.s3.t": "Nechaj ju skontrolovať PC",
    "dl.s3": "Kontrola nič nemení. Na konci dostaneš najviac tri odporúčané kroky.",
    "copy": "Kopírovať",
    "copied": "Skopírované",
    "tour.stop": "Zastaviť prehliadku",
    "tour.play": "Prehrať prehliadku",
    "foot.src": "Zdrojový kód",
    "foot.kofi": "Kúp mi kávu ☕"
  };
  const EN = {};
  document.querySelectorAll("[data-i18n]").forEach(el => { EN[el.dataset.i18n] = el.innerHTML; });
  EN.copied = "Copied";
  EN["tour.stop"] = "Stop the tour";
  EN["tour.play"] = "Play the tour";
  EN["demo.scanning"] = "Checking the state of this PC…";
  EN["demo.done"] = "Three steps are worth taking now, the most important first.";

  const store = {
    get: k => { try { return localStorage.getItem(k); } catch { return null; } },
    set: (k, v) => { try { localStorage.setItem(k, v); } catch { /* ignore */ } }
  };
  const reduced = matchMedia("(prefers-reduced-motion: reduce)").matches;
  const dict = () => (lang === "sk" ? SK : EN);

  /* ---------- Language ---------- */
  let lang = store.get("lang") || (/^(sk|cs)/i.test(navigator.language) ? "sk" : "en");
  const langBtn = document.getElementById("lang");

  function applyLang() {
    const d = dict();
    document.querySelectorAll("[data-i18n]").forEach(el => {
      const v = d[el.dataset.i18n];
      if (v !== undefined) el.innerHTML = v;
    });
    document.documentElement.lang = lang;
    langBtn.textContent = lang === "sk" ? "EN" : "SK";
    renderDemo();
    renderPurgi();
    renderFigures();
    syncTour();
  }
  langBtn.addEventListener("click", () => {
    lang = lang === "sk" ? "en" : "sk";
    store.set("lang", lang);
    applyLang();
  });

  /* ---------- Theme: OS preference, or the stored choice ---------- */
  const themeBtn = document.getElementById("theme");
  const osDark = matchMedia("(prefers-color-scheme: dark)");
  const isDark = () => (document.documentElement.dataset.theme || (osDark.matches ? "dark" : "light")) === "dark";
  const MOON = '<path d="M21 12.8A9 9 0 1 1 11.2 3a7 7 0 0 0 9.8 9.8z"/>';
  const SUN = '<circle cx="12" cy="12" r="4"/><path d="M12 2v2M12 20v2M4.9 4.9l1.4 1.4M17.7 17.7l1.4 1.4M2 12h2M20 12h2M4.9 19.1l1.4-1.4M17.7 6.3l1.4-1.4"/>';
  function syncThemeIcon() {
    themeBtn.querySelector("svg").innerHTML = isDark() ? SUN : MOON;
    document.querySelector('meta[name="theme-color"]').content = isDark() ? "#0b0e12" : "#f2f5f7";
  }
  themeBtn.addEventListener("click", () => {
    const next = isDark() ? "light" : "dark";
    document.documentElement.dataset.theme = next;
    store.set("theme", next);
    syncThemeIcon();
  });
  osDark.addEventListener("change", syncThemeIcon);

  /* ---------- Overview page of the window (illustration only, invented numbers) ---------- */
  const TIPS = [
    { level: "warn", page: "clean",
      en: ["C: will be full in about 9 days", "19 GB free, 2.1 GB less every day. Cleanup can free about 18 GB.", "Review cleanup"],
      sk: ["C: bude plný asi o 9 dní", "Voľných 19 GB, každý deň o 2,1 GB menej. Čistenie uvoľní asi 18 GB.", "Pozrieť čistenie"] },
    { level: "warn", page: "perf",
      en: ["Start fewer programs after sign-in", "17 programs start by themselves and slow the sign-in down.", "Review startup"],
      sk: ["Spúšťaj po prihlásení menej programov", "17 programov sa spúšťa samo a spomaľuje prihlásenie.", "Pozrieť štart"] },
    { level: "info", page: "perf",
      en: ["Update your programs", "5 programs have a newer version.", "Show updates"],
      sk: ["Aktualizuj programy", "5 programov má novšiu verziu.", "Zobraziť"] }
  ];
  const SCORE = 65;
  const tipsEl = document.getElementById("tips");
  const scoreEl = document.getElementById("score");
  const ringEl = document.getElementById("ring");
  const statusEl = document.getElementById("status");
  let step = 0; // 0 = checking, 1-3 = steps shown

  function renderDemo() {
    // all steps keep their place, so the window does not grow
    tipsEl.innerHTML = TIPS.map((t, i) => {
      const [title, why, button] = t[lang] || t.en;
      return `<li class="${t.level}${i < step ? "" : " wait"}"><i></i><div><b>${title}</b><span>${why}</span></div><button type="button" class="go" data-go="${t.page}">${button}</button></li>`;
    }).join("");
    scoreEl.textContent = step ? SCORE : "–";
    ringEl.style.setProperty("--share", step ? SCORE + "%" : "0%");
    statusEl.textContent = dict()[step ? "demo.done" : "demo.scanning"];
  }

  /* ---------- Purgi: a word about the open page ---------- */
  const SAYS = {
    home: { mood: "hello", en: "Hi, I'm Purgi, your guide. Open any page and I'll tell you about it.", sk: "Ahoj, som Purgi, tvoja sprievodkyňa. Otvor hociktorú stránku a poviem ti o nej." },
    clean: { mood: "point", en: "Look through the list first. Only what you tick is deleted.", sk: "Najprv si pozri zoznam. Zmaže sa len to, čo označíš." },
    analyze: { mood: "think", en: "The bigger the box, the more space it takes. Start with the biggest one.", sk: "Čím väčší obdĺžnik, tým viac miesta zaberá. Začni tým najväčším." },
    recover: { mood: "worry", en: "Deleted something by mistake? Don't save anything to that drive until you get it back.", sk: "Zmazal si niečo omylom? Neukladaj na ten disk nič, kým to nezískaš späť." },
    defrag: { mood: "point", en: "Found a bad sector? Back up first, repair second.", sk: "Našiel sa chybný sektor? Najprv zálohuj, až potom opravuj." },
    perf: { mood: "happy", en: "Apps put to sleep aren't gone. One click wakes them up again.", sk: "Uspané aplikácie nie sú preč. Jedným klikom ich zase zobudíš." },
    uninst: { mood: "idle", en: "Uninstallers like to leave things behind. I'll show you what is left.", sk: "Odinštalátory po sebe rady niečo nechajú. Ukážem ti, čo zostalo." },
    erase: { mood: "worry", en: "Careful, nobody can bring this back. Not even me.", sk: "Pozor, toto už nikto nevráti späť. Ani ja." },
    priv: { mood: "point", en: "A photo can give away where you live. I'll remove the location and leave the picture alone.", sk: "Fotka môže prezradiť, kde bývaš. Polohu odstránim a obrázok nechám tak." },
    more: { mood: "happy", en: "Turn on the monitor and it will tell you when space is running out.", sk: "Zapni si monitor a dá ti vedieť, keď začne dochádzať miesto." }
  };
  const purgiEl = document.getElementById("purgi");
  let purgiPage = "home";
  function renderPurgi() {
    const s = SAYS[purgiPage];
    purgiEl.dataset.mood = s.mood;
    document.getElementById("purgi-says").textContent = s[lang] || s.en;
  }

  /* ---------- Pages of the window: tabs with arrow keys ---------- */
  const tabs = [...document.querySelectorAll(".page")];
  const narrow = matchMedia("(max-width: 860px)");
  function openPage(id, focus) {
    if (focus) stopTour();
    tabs.forEach(t => {
      const on = t.id === "t-" + id;
      t.setAttribute("aria-selected", on);
      t.tabIndex = on ? 0 : -1;
      document.getElementById("p-" + t.id.slice(2)).classList.toggle("on", on);
      if (on && focus) t.focus({ preventScroll: narrow.matches });
    });
    play(document.getElementById("p-" + id));
    purgiPage = id;
    renderPurgi();
    // on a phone the page opens below the menu, so bring it into view
    if (focus && narrow.matches) document.querySelector(".panels").scrollIntoView({ block: "nearest" });
  }
  tabs.forEach((t, i) => {
    t.addEventListener("click", () => openPage(t.id.slice(2), true));
    t.addEventListener("keydown", e => {
      const to = { ArrowDown: i + 1, ArrowRight: i + 1, ArrowUp: i - 1, ArrowLeft: i - 1, Home: 0, End: tabs.length - 1 }[e.key];
      if (to === undefined) return;
      e.preventDefault();
      openPage(tabs[(to + tabs.length) % tabs.length].id.slice(2), true);
    });
  });
  tipsEl.addEventListener("click", e => {
    const b = e.target.closest("[data-go]");
    if (b) openPage(b.dataset.go, true);
  });

  /* ---------- Movement: an opened page shows once what it does ---------- */
  function play(panel) {
    if (reduced) return;
    panel.classList.remove("play");
    void panel.offsetWidth; // restarts the CSS animations
    panel.classList.add("play");
    panel.querySelectorAll("[data-n]").forEach(el => countUp(el, el.dataset.n));
  }
  function countUp(el, target) {
    const decimals = (target.split(".")[1] || "").length;
    const unit = el.textContent.replace(/^[\d.,]+/, "");
    const start = performance.now();
    const run = el.run = {}; // a newer count replaces this one
    (function frame(now) {
      if (el.run !== run) return;
      const t = Math.min(1, Math.max(0, now - start) / 1500);
      const n = (target * (1 - (1 - t) ** 2)).toFixed(decimals);
      el.textContent = (lang === "sk" ? n.replace(".", ",") : n) + unit;
      if (t < 1) requestAnimationFrame(frame);
    })(start);
  }

  /* ---------- Tour: the window turns its own pages until someone takes over ----------
     The line under the current menu item is a CSS animation; when it ends, the next page opens.
     So the tour waits by itself while the line is paused (mouse over the window, window out of view). */
  const appEl = document.querySelector(".app");
  const tourBtn = document.getElementById("tour");
  function syncTour() {
    const on = appEl.classList.contains("touring");
    tourBtn.hidden = reduced;
    tourBtn.classList.toggle("on", on);
    tourBtn.textContent = dict()[on ? "tour.stop" : "tour.play"];
  }
  function stopTour() {
    appEl.classList.remove("touring");
    syncTour();
  }
  function startTour() {
    appEl.classList.add("touring");
    syncTour();
  }
  tourBtn.addEventListener("click", () => {
    if (appEl.classList.contains("touring")) stopTour(); else startTour();
  });
  appEl.addEventListener("pointerdown", stopTour);
  appEl.addEventListener("focusin", e => { if (e.target.matches(":focus-visible")) stopTour(); });
  appEl.addEventListener("animationend", e => {
    if (e.animationName !== "tour-line") return;
    const next = tabs.findIndex(t => t.getAttribute("aria-selected") === "true") + 1;
    if (next === tabs.length) stopTour(); // one round is enough
    openPage(tabs[next % tabs.length].id.slice(2));
  });
  if ("IntersectionObserver" in window) {
    new IntersectionObserver(([e]) => appEl.classList.toggle("away", !e.isIntersecting), { threshold: .25 }).observe(appEl);
  }
  openPage("home");
  if (!reduced && !narrow.matches) startTour();

  /* ---------- Small pictures of the pages (illustration only, invented data) ---------- */
  function renderFigures() {
    const L = (en, sk) => (lang === "sk" ? sk : en);
    const gb = n => String(n).replace(".", L(".", ",")) + " GB";
    const row = (name, value, cls = "", sub = "") => `<div class="r ${cls}${sub ? " tall" : ""}"><i></i><span>${name}${sub ? `<small>${sub}</small>` : ""}</span><b>${value}</b></div>`;
    const total = (name, value, n) => `<div class="total"><span>${name}</span><b${n ? ` data-n="${n}"` : ""}>${value}</b></div>`;
    const map = Array.from({ length: 216 }, (_, i) => {
      const c = i === 131 ? "bad" : [130, 132, 113].includes(i) ? "slow" : i > 186 ? "todo" : (i * 37) % 23 === 0 ? "mid" : "";
      return `<i class="${c}" style="--i:${i}"></i>`;
    }).join("");
    const FIG = {
      clean: row("Windows Temp", gb(4.2), "on") + row(L("Browser caches", "Cache prehliadačov"), gb(3.6), "on") +
        row(L("Graphics driver installers", "Inštalátory ovládačov grafiky"), gb(5.1), "on") + row("Windows Update", gb(3.3), "on") +
        row("NuGet, npm", gb(1.8), "on") + row(L("Browser history", "História prehliadačov"), "0,1 GB".replace(",", L(".", ",")), "off") +
        total(L("Selected", "Vybrané"), gb("18.0"), "18.0"),
      analyze: `<div class="tree">
        <div class="a"><span>Games<small>${gb(212)}</small></span></div><div class="b"><span>Videos<small>${gb(96)}</small></span></div>
        <div class="c"><span>Windows<small>${gb(41)}</small></span></div><div class="d"><span>Downloads<small>${gb(38)}</small></span></div>
        <div class="e"><span>AppData<small>${gb(27)}</small></span></div><div class="f"><span>Photos<small>${gb(24)}</small></span></div></div>`,
      recover: row("IMG_2041.jpg", L("Intact", "V poriadku"), "ok", "D:\\Photos\\2025") + row("thesis_final.docx", L("Intact", "V poriadku"), "ok", "C:\\Users\\Documents") +
        row("holiday.mp4", L("Partly damaged", "Čiastočne poškodené"), "warn", L("3 fragments joined", "spojené 3 časti")) +
        row("budget.xlsx", L("Erased by SSD", "Vymazané diskom SSD"), "dead", L("nothing left to recover", "niet čo obnoviť")),
      defrag: `<div class="map">${map}</div><div class="legend"><span><i></i>&lt; 50 ms</span><span><i class="mid"></i>&lt; 150 ms</span><span><i class="slow"></i>&lt; 500 ms</span><span><i class="bad"></i>${L("Unreadable", "Nečitateľné")}</span></div>` +
        `<p class="found">${L("1 bad sector, inside", "1 chybný sektor, v súbore")} <b>D:\\Backup\\old.zip</b></p>`,
      perf: [["Chat", 640, 1], ["Game launcher", 410, 1], ["Cloud sync", 280, 0], ["Music player", 350, 1]]
        .map(([n, m, z]) => row(n, z ? L("Asleep", "Uspaná") : L("Running", "Beží"), z ? "sleep" : "ok", m + " MB")).join("") +
        total(L("Memory freed", "Uvoľnená pamäť"), gb(1.4), "1.4"),
      uninst: row("Program Files\\PhotoTool", L("Folder", "Priečinok"), "on") + row("AppData\\PhotoTool", L("Folder", "Priečinok"), "on") + row("HKCU\\Software\\PhotoTool", L("Registry", "Register"), "on") +
        row("PhotoTool Update", L("Service", "Služba"), "on") + row("ProgramData\\Photo", L("Not sure", "Neisté"), "off") +
        total(L("Leftovers selected", "Vybrané zvyšky"), "4 / 5"),
      erase: `<div class="hex"><b>${L("Before", "Predtým")}</b><code>49 42 41 4E 20 53 4B 31</code><b>${L("Pass 1", "Prechod 1")}</b><code>00 00 00 00 00 00 00 00</code><b>${L("Pass 2", "Prechod 2")}</b><code>FF FF FF FF FF FF FF FF</code><b>${L("Pass 3", "Prechod 3")}</b><code>9C 1E 77 D0 A3 5B 08 E6</code></div>` +
        total("DoD 5220.22-M", L("Verified", "Overené")),
      priv: [[L("Location", "Poloha"), "48.1486, 17.1077"], [L("Author", "Autor"), "J. Novák"], [L("Company", "Firma"), "Example Ltd."], [L("Comments by", "Komentáre od"), "M. Kováč"], [L("Last saved by", "Naposledy uložil"), "jnovak-pc"]]
        .map(([n, v]) => row(n, `<s>${v}</s>`, "gone")).join("") + total(L("Text and picture quality", "Text a kvalita obrázkov"), L("Unchanged", "Bez zmeny")),
      more: [["OneDrive", 46, 6, L("online-only", "len v cloude")], [L("Old projects", "Staré projekty"), 31, 18, L("compressed", "skomprimované")], [L("Game library", "Knižnica hier"), 80, 0, L("moved to D:", "presunuté na D:")]]
        .map(([n, was, now, how]) => `<div class="bar"><span>${n}<small>${how}</small></span><b>${gb(was)} → ${gb(now)}</b><div style="--was:${was / 0.8}%;--now:${now / 0.8}%"><i></i></div></div>`).join("") +
        total(L("Freed on C:", "Uvoľnené na C:"), gb(133), "133")
    };
    document.querySelectorAll("[data-fig]").forEach(el => { 
      el.innerHTML = FIG[el.dataset.fig];
      [...el.querySelectorAll(".r, .bar, .tree > div, .hex code")].forEach((x, i) => x.style.setProperty("--i", i));
    });
  }

  if (reduced) step = TIPS.length;
  applyLang();
  syncThemeIcon();
  if (!reduced) {
    const timer = setInterval(() => {
      step++;
      renderDemo();
      if (step === 1) countUp(scoreEl, String(SCORE));
      if (step >= TIPS.length) clearInterval(timer);
    }, 900);
  }

  /* ---------- Latest release: version, size and direct links ---------- */
  fetch(`https://api.github.com/repos/${REPO}/releases/latest`, { headers: { Accept: "application/vnd.github+json" } })
    .then(r => (r.ok ? r.json() : Promise.reject()))
    .then(rel => {
      if (rel.tag_name) {
        document.getElementById("ver").textContent = rel.tag_name.startsWith("v") ? rel.tag_name : "v" + rel.tag_name;
      }
      const assets = rel.assets || [];
      // the installer for Program Files; releases before it have only Setup.exe
      const exe = assets.find(a => /\.msi$/i.test(a.name)) || assets.find(a => /-Setup\.exe$/i.test(a.name));
      const zip = assets.find(a => /-Portable\.zip$/i.test(a.name));
      if (zip) document.querySelectorAll("[data-zip]").forEach(a => { a.href = zip.browser_download_url; });
      if (!exe) return;
      document.querySelectorAll("[data-dl]").forEach(a => { a.href = exe.browser_download_url; });
      document.getElementById("size").textContent = `· ${(exe.size / 1048576).toFixed(0)} MB`;
      document.getElementById("hashcmd").textContent = `Get-FileHash .\\${exe.name} -Algorithm SHA256`;
      if (/\.msi$/i.test(exe.name)) return;
      // the page describes the .msi, Setup.exe installs elsewhere
      EN["dl.sub"] = "Windows 10 (1607+) or 11, 64-bit. Needs no admin rights to install and no .NET, and updates itself.";
      SK["dl.sub"] = "Windows 10 (1607+) alebo 11, 64-bit. Na inštaláciu netreba admin práva ani .NET a aktualizuje sa sama.";
      document.querySelector('[data-i18n="dl.sub"]').textContent = dict()["dl.sub"];
    })
    .catch(() => { /* offline or rate-limited - links still point to the Releases page */ });

  /* ---------- Copy button ---------- */
  document.querySelectorAll("[data-copy]").forEach(b => {
    b.addEventListener("click", async () => {
      const text = document.getElementById(b.dataset.copy).textContent;
      try { await navigator.clipboard.writeText(text); } catch { return; }
      b.textContent = dict().copied;
      setTimeout(() => { b.textContent = dict().copy; }, 1500);
    });
  });
})();
