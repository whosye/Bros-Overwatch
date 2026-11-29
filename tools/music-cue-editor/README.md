# Hudební editor Bros Overwatch

## Instalace a spuštění na Windows

1. Otevři PowerShell nebo Windows Terminal. Pokud `node --version` vypíše
   číslo verze, pokračuj rovnou krokem 3. Jinak nainstaluj Node.js LTS přes WinGet:

   ```powershell
   winget install --id OpenJS.NodeJS.LTS --exact --source winget
   ```

2. Po instalaci otevři nové okno terminálu a ověř instalaci příkazem
   `node --version`.
3. Dvakrát klikni na `Start-Music-Editor.bat` vedle tohoto README. Otevře se
   [lokální hudební editor](http://127.0.0.1:4317/). Okno skriptu nech při práci otevřené.

Editor používá Node.js a žádné balíčky přes npm instalovat nemusíš. Audio i
JSON zůstávají v počítači. Pokud Windows nezná příkaz `winget`, nainstaluj
nebo aktualizuj **Instalační program aplikací (App Installer)** z Microsoft Storu.
[Návod k WinGet](https://learn.microsoft.com/windows/package-manager/winget/)

## Verze soundtracku a jejich stopy

Klikni na **Nová verze** nebo vlož hlavní stopu do
`OverwatchBros/Assets/Audio/Music/Bros Overwatch Theme/` a klikni na **Obnovit složku**.
Názvy mají tvar `Bros Overwatch Theme_Rock.mp3` nebo
`Bros Overwatch Theme_Drum_and_Bass.ogg`. Tlačítko při importu doplní společnou část názvu.
Část za podtržítkem se objeví ve hře pod **Nastavení → Zvuk → Verze soundtracku**.
Volba se ukládá pro každého hráče zvlášť. Unity seznam obnoví po importu souborů
a před buildem. Ručně jej lze obnovit přes **BrosOverwatch → Hudba → Obnovit katalog skladeb**.

Vyber existující verzi a klikni na **Přidat stopu**. Například soubor
`Ambient.mp3` pod verzí **AI Arcade** se uloží jako
`Bros Overwatch Theme_AI_Arcade__Ambient.mp3`. Dvojité podtržítko odděluje
název verze a stopy i při ručním kopírování do složky. Pro vestavěný
syntezátorový originál je kódem verze `@original`.

U herní události vyber v režimu **Tato verze** položku **Stopa pro tuto
událost**. Waveform se přepne na daný soubor. Úsek, smyčka i efekty se
počítají z vybrané stopy. Při změně stopy u existujícího úseku zkontroluj
značky. Hudební úseky používají jednu stopu na událost.

## Nastavení úseků

1. Vyber verzi a událost. Klikni do waveformu na místo, odkud chceš začít, a stiskni
   **Nastavit úsek**. Táhni značky **START** a **KONEC**. Přiblížit můžeš tlačítkem
   **+** nebo **Na úsek**. Časy můžeš zadat i na milisekundy přímo do polí.
2. **Přehrát stopu** spustí hudbu od bílého playheadu bez efektů.
   **Náhled s efekty** přehraje nastavený úsek od jeho startu. V kartě efektu
   klikni na **Poslechnout**, pokud chceš začít těsně před ním. Tlumení má na
   časové ose fialové značky, ozvěna oranžové. Mohou běžet současně.
   Každý efekt má vlastní **Od**, **Do**, **Fade in** a **Fade out** uvnitř
   úseku. Fady v panelu **Časování** mění hlasitost celého úseku.
3. **Sdílené** upraví časování hlavních stop verzí, které z něj dědí. Pod **Tato verze**
   můžeš posunout jednotlivý úsek. První změna zděděného úseku vytvoří vlastní
   kopii. Panel **Časování jednotlivých verzí** umožní nakopírovat celou sadu z
   jiné verze. Úsek z doplňkové stopy se přenese, pokud má cílová verze
   stejně pojmenovanou stopu. Původní syntezátorová verze má vlastní časování jako výchozí.
   Panel **Převzít z jiné události** přenáší mezi úseky stejné verze nebo ve
   sdíleném časování značky Start a Konec, náběh a doznění, případně efekty.
   Efekty si zachovávají časy od začátku úseku. Cílová stopa a nastavení
   smyčky se při převzetí nemění.
4. Změny ulož tlačítkem **Uložit do hry**. Zapíše `cues.json` vedle skladeb
   a vedle tlačítka se zobrazí **Uloženo**. **Exportovat JSON** vytvoří
   záložní kopii, kterou otevřeš přes **Načíst JSON**. Soubor můžeš verzovat
   spolu s audiem. Unity přehraje zvolený rozsah z celé stopy podle svého DSP času.

Tlumení a ozvěna mají stejná časová okna a parametry ve hře i v náhledu. Prohlížeč
a Unity používají odlišné zvukové filtry, takže jejich zabarvení se může mírně lišit.
Formát WAV nebo OGG se hodí pro přesné posuny značek. Pro track se společným
časováním zkontroluj, že po remixu sedí nástupy a délka.

## Simulace hudby v zápase

Otevři **Simulace hudby v zápase** pod výběrem soundtracku a vyber režim.
Přehrávej od začátku nebo klikni na fázi, od které chceš poslouchat. Uslyšíš
i poslední čtyři sekundy před ní. Simulace používá změny přímo z editoru,
takže je kvůli poslechu nemusíš ukládat. Pro POTG můžeš vybrat jiný music kit.
Délky odpočtů, přesunů a úvodu POTG vycházejí z Unity. Průběh akce je
ukázkový a zvuky zbraní, hlášky a další zvuky ze scény se v simulaci nepřehrávají.
Simulace používá hlasitost hudby při 100 % herního posuvníku **Hlasitost hudby**.

## Události ve hře

Panel **Časování ve hře** ukazuje, kdy hra událost spouští a kdy následuje
další fáze. Dobývání má vlastní úsek pro **Mezihru do přesunu hráčů** i
**Odpočet po výměně stran**. Když odpočet po výměně stran necháš prázdný, použije se
úsek prvního odpočtu. U změny bodu má Domašov variantu s filmovou scénkou.
Časy se načítají z aktuálních skriptů a scény Unity.

Kliknutí na čas v panelu přesune playhead o daný počet sekund od značky
**START**. Tyto okamžiky mají ve waveformu přerušované čáry. **Nastavit
konec podle hry** nastaví délku úseku podle vybrané herní fáze. Časy
mezihry v přehledu jsou vztažené ke konci předchozího kola. U proměnlivých
událostí, například POTG, panel uvádí nejbližší možný start nebo příklad.
U **Prodloužení** v Dobývání zadej ve scénáři čas útočníků na bodu.
**Nastavit konec podle scénáře** přičte herní rezervu po odchodu a zatmavení.

- V **Lobby → Tato verze** tlačítko **Převzít stopu a rozsah menu** sjednotí
  stopu, začátek, konec a smyčku. Při vstupu do lobby i při návratu pak hudba
  pokračuje od aktuální pozice a použijí se efekty příslušného úseku.
  Efekt platí v nastaveném časovém okně vůči začátku úseku.
  Pokud mají úseky různé stopy nebo rozsahy, hra přenese čas jen tehdy,
  když leží uvnitř cílového úseku. Jinak začne u jeho značky **Start**.
  Když lobby nemá vlastní úsek, pokračuje menu. Bez nastaveného menu se
  u remixu přehrává celá skladba.
- **Dobývání** má vlastní nástup pro otevření prvního útoku a pro otevření
  po výměně stran. Hudba k dalšímu bodu zahrnuje čekání na odemčení.
  Při přechodu C → D v Domašově zazní jednou a nastoupí až po scénce Povy.
  Při aktivním dobývání hudba s postupem sílí a ubývá herní tlumení,
  nejvýrazněji těsně před zabráním bodu. Časované efekty úseku platí dál.
  Při přerušení hudba krátce dozní. Po návratu na stejný bod pokračuje
  od místa, kde dozněla. Simulace ukazuje přerušení a návrat na bod A.
  Nastavení zápasu **Čas útoků celkem** dělí limit mezi oba týmy. Do limitu
  běží jen aktivní útok. Simulace v editoru přehrává ukázku klasického zápasu.
- **Deathmatch** spouští závěrečný úsek, když vedoucímu týmu zbývá nejvýše čtvrtina
  cíle zaokrouhlená nahoru a současně nejvýše tři body.
- **Tlačenice** má odpočet, start, checkpoint, prodloužení a závěrečný úsek od
  85 % postupu k cíli. Závěrečný úsek je společný pro obě strany.
- **Play of the Game** spustí s úvodem všem divákům úsek z music kitu hráče,
  jehož záznam se přehrává. Bez nastaveného úseku zazní původní znělka.
  Výsledková hudba se spustí po POTG nebo po zjištění, že záznam nebude.
  Smyčku POTG i výsledkové hudby můžeš nastavit u příslušného úseku.

Při prvním spuštění hry je vybraný soundtrack AI Arcade. Připravené sloty jsou
prázdné, dokud je nevyplníš podle skladby.
