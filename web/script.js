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
    "hero.lead": "Purgia vyčistí nepotrebné súbory, ukáže, čo zaberá disk, vráti zmazané súbory, úplne odstráni programy a natrvalo vymaže dáta. Jedna aplikácia, bez reklám a bez telemetrie.",
    "hero.download": "Stiahnuť pre Windows",
    "hero.more": "Čo to vie?",
    "hero.meta": "inštalátor alebo portable zip, .NET netreba",
    "demo.title": "Čistenie",
    "demo.found": "sa dá uvoľniť",
    "demo.scanning": "Prehľadávam...",
    "demo.done": "Hotovo - nič sa nemaže bez potvrdenia",
    "demo.clean": "Vyčistiť",
    "why": "Na väčšine počítačov sa nazbiera kopa samostatných nástrojov: čistič, analyzátor disku, program na obnovu, defragmentátor, odinštalátor, skartovačka súborov. <strong>Purgia je všetko v jednom</strong> - zadarmo, open source a opatrná v tom, čo maže.",
    "feat.title": "Čo v nej nájdeš",
    "feat.sub": "Každá stránka najprv vysvetlí, čo urobí. Nič sa nezmaže bez toho, aby si to predtým videl.",
    "feat.clean.t": "Čistenie a register",
    "feat.clean.l": "<li>62 kategórií: Windows, prehliadače, aplikácie, cache grafiky, vývojárske nástroje</li><li>Vlastné pravidlá čistenia s maskami súborov</li><li>Položky registra len vtedy, keď cieľ preukázateľne neexistuje, so zálohou .reg</li><li>Kontrola zdravia PC a rýchla kontrola za pár sekúnd</li>",
    "feat.analyze.t": "Analýza disku",
    "feat.analyze.l": "<li>Mapa obsadenia a zmeny od poslednej analýzy</li><li>Veľké súbory, duplikáty a podobné fotky</li><li>Duplikáty nahradené pevnými odkazmi - žiadna kópia sa nestratí</li><li>Staré inštalátory a rozbalené archívy v Stiahnutých, predpoveď zaplnenia disku</li>",
    "feat.recover.t": "Obnova súborov",
    "feat.recover.l": "<li>NTFS, FAT, exFAT a RAW disky, USB kľúče a SD karty</li><li>Hĺbkové prehľadanie, ktoré poskladá aj fragmentované súbory</li><li>Body obnovenia, história mazania a neuložené dokumenty</li><li>Oprava poškodených fotiek a dokumentov</li>",
    "feat.defrag.t": "Defragmentácia",
    "feat.defrag.l": "<li>NTFS, FAT32 aj exFAT - aj externé disky</li><li>Celý disk so zhutnením voľného miesta</li><li>Veľké súbory presunuté na koniec disku</li><li>Týždenné spustenie, keď sa PC nepoužíva</li>",
    "feat.perf.t": "Výkon",
    "feat.perf.l": "<li>Uspávanie aplikácií na pozadí - Wake up vráti všetko späť</li><li>Programy pri štarte, naplánované úlohy a čas štartu</li><li>Ovládače z Windows Update, grafické ovládače priamo od NVIDIA</li><li>Odstránenie starých verzií ovládačov z Driver Store</li><li>Hromadná aktualizácia zastaraných programov</li>",
    "feat.more.t": "Miesto a automatika",
    "feat.more.l": "<li>Kompresia priečinkov a presun priečinkov na iný disk</li><li>Monitor v lište, ktorý vyčistí disk, keď dochádza miesto</li><li>Plánované čistenie a defragmentácia</li><li>Svetlá a tmavá téma podľa Windows</li>",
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
    "sec.rec": "Na zdrojový disk sa nikdy nezapisuje; súbory sa ukladajú na iný disk",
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
  EN["demo.done"] = "Done - nothing is deleted without asking";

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
    renderCats();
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

  /* ---------- Demo cleanup (illustration only) ---------- */
  const CATS = [
    { en: "Windows temporary files", sk: "Dočasné súbory Windows", mb: 1840 },
    { en: "Windows Update leftovers", sk: "Zvyšky Windows Update", mb: 2310 },
    { en: "Browser cache (3 profiles)", sk: "Cache prehliadačov (3 profily)", mb: 960 },
    { en: "Shader caches (GPU)", sk: "Cache shaderov (GPU)", mb: 512 },
    { en: "Developer caches (npm, NuGet)", sk: "Vývojárske cache (npm, NuGet)", mb: 3120 }
  ];
  const fmt = mb => (mb >= 1024 ? (mb / 1024).toFixed(1) + " GB" : Math.round(mb) + " MB");
  const CHECK = '<span class="box"><svg viewBox="0 0 24 24"><path d="m5 12 5 5 9-10"/></svg></span>';
  const catsEl = document.getElementById("cats");
  const totalEl = document.getElementById("total");
  const barEl = document.getElementById("progress");
  const statusEl = document.getElementById("status");
  let step = 0;

  function renderCats() {
    catsEl.innerHTML = CATS.map((c, i) =>
      `<li class="${i < step ? "" : i === step ? "now" : "pending"}">${CHECK}<span>${c[lang] || c.en}</span><span class="size">${i < step ? fmt(c.mb) : "..."}</span></li>`
    ).join("");
    const freed = CATS.slice(0, step).reduce((s, c) => s + c.mb, 0);
    totalEl.textContent = fmt(freed);
    barEl.style.width = `${(step / CATS.length) * 100}%`;
    statusEl.textContent = dict()[step >= CATS.length ? "demo.done" : "demo.scanning"];
  }

  const reduced = matchMedia("(prefers-reduced-motion: reduce)").matches;
  if (reduced) step = CATS.length;
  applyLang();
  syncThemeIcon();
  if (!reduced) {
    setInterval(() => {
      step = step > CATS.length + 2 ? 0 : step + 1; // pause on the result, then start again
      renderCats();
    }, 900);
  }

  /* ---------- Latest release: version, size and direct links ---------- */
  fetch(`https://api.github.com/repos/${REPO}/releases/latest`, { headers: { Accept: "application/vnd.github+json" } })
    .then(r => (r.ok ? r.json() : Promise.reject()))
    .then(rel => {
      if (rel.tag_name) document.getElementById("ver").textContent = rel.tag_name.startsWith("v") ? rel.tag_name : "v" + rel.tag_name;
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
