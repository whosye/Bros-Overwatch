# Vzhled mapy Domašov

Jasný den kolem poledne: vysoko položené slunce, modrá obloha, neutrální denní barvy.
Fotografické povrchy trávy, štěrku a omítky doplňují nízká vegetace u okrajů cest,
květináče a truhlíky pod okny. Původní geometrie domů a stromů zůstává zachovaná.

## Nastavení v Unity

1. Nech vypnutý Play. Po prvním překladu skriptů se vzhled sestaví automaticky.
2. V horním menu otevři **BrosOverwatch → Mapa → Finalni vzhled → Nastaveni**.
3. V Inspectoru nastav slunce, sytost, odstín trávy nebo množství dekorací.
4. Klikni na **Pouzit vzhled a obnovit dekorace** a ulož scénu **Ctrl+S**.

Nastavení je v `Assets/Settings/MapFinishSettings.asset`. Samotný generátor je
`Assets/Editor/MapVisualPolishSetup.cs`. Za běhu hry se nic negeneruje.

Dekorace jsou v hierarchii **Map-Domasov → FinalniVzhled**. Tuto skupinu lze vypnout;
vypne to nové dekorace a barevný profil, nikoli úpravy sdílených materiálů či slunce.
Materiály před první úpravou jsou zálohované ve složce `Originals`.
Opětovné použití nastavení nahrazuje tuto skupinu: ruční úpravy jejích dětí je proto
potřeba nejdříve přesunout mimo skupinu. Generátor nesahá na rozmístění ani kolize mapy.

Tráva a květiny mají společné meshe po 16metrových úsecích. Nemají kolize, nevrhají
další stíny a vynechávají cesty, vstupy do tunelu a okolí spawnů/capture pointů.
Limit počtu trsů je horní mez: při nedostatku vhodných míst jich vznikne méně.

Kontrolní náhledy a statistiku generátor ukládá do `Temp/MapFinish_*.png` a
`Temp/MapFinishReport.txt`. Menu **Ulozit kontrolni nahledy** je vytvoří znovu.
Původní scéna se automaticky neukládá, aby se současně neuložily rozpracované úpravy.

## Osvětlení chaty a tunelu

V **Assets/Scenes/SampleScene** najdeš `SvetloJidelna` a `SvetloObyvak` v
**Map-Domasov → HlavniChata → Interier → Obyvak**. Hlavní lampy používají **Mixed**
a **Soft Shadows**. Okolní hráči dostávají přímé světlo a můžou vrhat stíny.
Menší lampy a dvě světla ve skupině `OsvetleniChodby` používají **Baked**.
Plamen v krbu používá **Realtime**, aby mohl blikat.

1. Pro dolaďování vyber lampu a v Inspectoru uprav hlavně **Range**, **Intensity**
   a **Color**. **Range** určuje, kam světlo dosáhne. **Intensity** určuje jeho jas.
   Pokud světlo prochází zdí, zkontroluj **Shadows** na lampě a **Cast Shadows**
   na zdi. Místnost i chodbu si prohlédni z výšky očí hráče. Tlačenice používá vlastní
   kopii mapy `Map_DomasovPush` s vlastními hodnotami lamp.
2. Když upravíš pevnou geometrii nebo světlo v režimu **Baked** či **Mixed**,
   ukonči Play a klikni na **BrosOverwatch → Mapa → Osvetleni → Bake Lights (Domasov)**.
   Příkaz přepočítá chatu a vybrané části hlavního tunelu v obou variantách Domašova
   a uloží scénu. Použij ho i po přestavbě obýváku nebo kopie mapy pro Tlačenici.
3. V okně **Window → Rendering → Lighting** můžeš v části **Baked Lightmaps**
   zkontrolovat výsledek. **Bake on Scene Load** je nastavené na **Never**.
   Pro finální Windows build spusť stávající **Compile-Game.bat**.
   Unity přibalí poslední uložené lightmapy.

Licence a zdroje textur jsou v [SOURCES.md](SOURCES.md).
