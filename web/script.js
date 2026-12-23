// Purgia website - language and theme switch, latest release info, demo animation. No trackers, no cookies.
(() => {
  const REPO = "LUKICSLA/Purgia";

  /* ---------- Translations (EN is in the HTML, SK lives here) ---------- */
  const SK = {
    "nav.features": "Funkcie",
    "nav.safety": "Bezpečnosť",
    "nav.download": "Stiahnuť",
    "hero.eyebrow": "Zadarmo a open source · Windows 10 / 11",
    "hero.title": "Čistý disk.<br><span class=\"grad\">Rýchle PC.</span>",
    "hero.lead": "Purgia ti povie, čo tvoj počítač potrebuje a prečo. Vyčistí nepotrebné súbory, ukáže, čo zaberá disk, vráti zmazané súbory, úplne odstráni programy a natrvalo vymaže dáta. Bez reklám a bez telemetrie.",
    "hero.download": "Stiahnuť pre Windows",
    "hero.more": "Čo to vie?",
    "hero.meta": "inštalátor alebo portable zip, .NET netreba",
    "demo.title": "Prehľad",
    "demo.head": "Odporúčané pre tento PC",
    "demo.scanning": "Zisťujem stav tohto PC…",
    "demo.done": "Tri kroky sa teraz oplatia, najdôležitejší je prvý.",
    "guide.title": "Nemusíš vedieť, kde začať",
    "guide.sub": "Purgia sa pozrie na stav počítača a povie ti, čo sa práve teraz oplatí urobiť.",
    "guide.rec.t": "Najviac tri kroky",
    "guide.rec": "Najdôležitejší je prvý, každý má dôvod, namerané čísla a tlačidlo na správnu stránku. Ak netreba nič robiť, povie to.",
    "guide.learn.t": "Učí sa, čo sa oplatí",
    "guide.learn": "Cache, ktorá sa za pár dní znova naplní, už na čistenie neodporúča. Čo sa naučí, ostáva v tvojom PC a dá sa to vymazať.",
    "guide.tour.t": "Prevedie ťa aplikáciou",
    "guide.tour": "Krátka prehliadka vysvetlí, ako sa Purgia používa a na čo je každá stránka. Zabudovaná príručka sa otvorí pri stránke, na ktorej si (F1).",
    "why": "Na väčšine počítačov sa nazbiera kopa samostatných nástrojov: čistič, analyzátor disku, program na obnovu, defragmentátor, odinštalátor, skartovačka súborov. <strong>Purgia je všetko v jednom</strong> - zadarmo, open source a opatrná v tom, čo maže.",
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
    "stat.erase": "štandardov bezpečného mazania",
    "stat.cats": "kategórií čistenia",
    "stat.fs": "súborové systémy pre obnovu a defragmentáciu",
    "stat.data": "bajtov tvojich dát odoslaných kamkoľvek",
    "sec.title": "Opatrná od základu",
    "sec.links.t": "Žiadne úniky z priečinkov",
    "sec.links": "Pri mazaní nikdy nevstupuje do junctionov ani symbolických odkazov",
    "sec.prot.t": "Chránené priečinky",
    "sec.prot": "Windows, Program Files, tvoj profil a dokumenty sa nikdy nezmažú ako celok",
    "sec.bin.t": "Najprv do koša",
    "sec.bin": "Nástroje presúvajú súbory do koša; dočasné súbory až po 24 h",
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
    "sec.note": "Každý zmazaný súbor sa zapíše do logu v %LocalAppData%\\Purgia\\logs.",
    "know.title": "Dobré vedieť",
    "know.admin.t": "Niektoré nástroje chcú admina",
    "know.admin": "Kategórie Windows, obnova súborov, defragmentácia a služby potrebujú administrátorské práva. Použi <em>Run as administrator</em> vľavo dole v okne.",
    "know.backup.t": "Pred veľkými zmenami zálohuj",
    "know.backup": "Purgia vytvára body obnovenia a zálohy registra, no pri defragmentácii, ovládačoch a službách sa vlastná záloha vždy oplatí.",
    "know.personal.t": "Osobný projekt",
    "know.personal": "Purgiu robí jeden vývojár a je bez záruky. Našiel si chybu? Nahlás ju na GitHube.",
    "dl.title": "Stiahni si Purgiu",
    "dl.sub": "Windows 10 (1607+) alebo 11, 64-bit. Inštalácia bez admin práv alebo portable zip, .NET netreba, aktualizuje sa sama.",
    "dl.btn": "Stiahnuť Purgiu",
    "dl.zip": "Portable zip",
    "dl.all": "Všetky verzie a zmeny",
    "dl.ss": "Súbor nie je digitálne podpísaný, takže Windows môže zobraziť varovanie. Klikni na <em>Ďalšie informácie</em> a potom <em>Spustiť aj tak</em>.",
    "dl.verify.t": "Over si súbor",
    "dl.verify": "Porovnaj SHA-256 s hodnotou pri vydaní:",
    "copy": "Kopírovať",
    "copied": "Skopírované",
    "foot.src": "Zdrojový kód",
    "foot.kofi": "Kúp mi kávu ☕"
  };
  const EN = {};
  document.querySelectorAll("[data-i18n]").forEach(el => { EN[el.dataset.i18n] = el.innerHTML; });
  EN.copied = "Copied";
  EN["demo.done"] = "Three steps are worth taking now, the most important first.";

  const store = {
    get: k => { try { return localStorage.getItem(k); } catch { return null; } },
    set: (k, v) => { try { localStorage.setItem(k, v); } catch { /* ignore */ } }
  };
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

  /* ---------- Demo of the recommendations (illustration only, invented numbers) ---------- */
  const TIPS = [
    { level: "warn",
      en: ["C: will be full in about 9 days", "40 GB free, 2.1 GB less every day. Cleanup can free about 18 GB.", "Review cleanup"],
      sk: ["C: bude plný asi o 9 dní", "Voľných 40 GB, každý deň o 2,1 GB menej. Čistenie uvoľní asi 18 GB.", "Pozrieť čistenie"] },
    { level: "warn",
      en: ["Start fewer programs after sign-in", "17 programs start by themselves and slow the sign-in down.", "Review startup"],
      sk: ["Spúšťaj po prihlásení menej programov", "17 programov sa spúšťa samo a spomaľuje prihlásenie.", "Pozrieť štart"] },
    { level: "info",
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
      return `<li class="${t.level}${i < step ? "" : " wait"}"><i></i><div><b>${title}</b><span>${why}</span></div><span class="fake-btn">${button}</span></li>`;
    }).join("");
    scoreEl.textContent = step ? SCORE : "–";
    ringEl.style.setProperty("--share", step ? SCORE + "%" : "0%");
    statusEl.textContent = dict()[step ? "demo.done" : "demo.scanning"];
  }

  const reduced = matchMedia("(prefers-reduced-motion: reduce)").matches;
  if (reduced) step = TIPS.length;
  applyLang();
  syncThemeIcon();
  if (!reduced) {
    const timer = setInterval(() => {
      step++;
      renderDemo();
      if (step >= TIPS.length) clearInterval(timer);
    }, 900);
  }

  /* ---------- Latest release: version, size and direct links ---------- */
  fetch(`https://api.github.com/repos/${REPO}/releases/latest`, { headers: { Accept: "application/vnd.github+json" } })
    .then(r => (r.ok ? r.json() : Promise.reject()))
    .then(rel => {
      if (rel.tag_name) {
        document.getElementById("ver").textContent = rel.tag_name.startsWith("v") ? rel.tag_name : "v" + rel.tag_name;
        document.getElementById("ver-box").hidden = false;
      }
      const assets = rel.assets || [];
      const exe = assets.find(a => /-Setup\.exe$/i.test(a.name));
      const zip = assets.find(a => /-Portable\.zip$/i.test(a.name));
      if (zip) document.querySelectorAll("[data-zip]").forEach(a => { a.href = zip.browser_download_url; });
      if (!exe) return;
      document.querySelectorAll("[data-dl]").forEach(a => { a.href = exe.browser_download_url; });
      document.getElementById("size").textContent = `· ${(exe.size / 1048576).toFixed(0)} MB`;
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

  /* ---------- Reveal sections on scroll ---------- */
  if (!reduced && "IntersectionObserver" in window) {
    const io = new IntersectionObserver(entries => {
      entries.forEach(e => { if (e.isIntersecting) { e.target.classList.add("in"); io.unobserve(e.target); } });
    }, { threshold: .12 });
    document.querySelectorAll("main > section:not(.hero)").forEach(s => { s.classList.add("reveal"); io.observe(s); });
  }
})();
