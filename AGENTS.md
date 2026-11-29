# Kompilace hry

- Spouštěj build hry pouze na výslovnou žádost uživatele.
- Jediná povolená výstupní složka je `C:\myDev_\games\bros-overwatch-dir\compiled game`. Platí to i pro testovací a ověřovací buildy. Pokud do této složky nelze zapisovat, vyžádej si potřebné oprávnění pro tuto cestu.

# Časování hry a hudební editor

Každá změna délky nebo okamžiku herní fáze, kterou zobrazuje hudební editor, se musí ve stejné úpravě promítnout i do webu. Platí to pro start kola, odpočty, mezihry, výměnu stran, zatmavení a přesuny, změny bodů, scénky, konec zápasu, POTG i okamžiky spuštění hudebních úseků.

- Výchozím zdrojem jsou skripty a uložená scéna Unity. Web čte herní časy přes `GET /api/game-timing`, který je sestavuje v [match-timing.mjs](tools/music-cue-editor/match-timing.mjs). Při změně konstanty ověř, že se nová hodnota načte automaticky. Při změně průběhu, podmínky, názvu konstanty nebo struktury scény uprav také odvození časů, popisy a značky v editoru.
- Když přidáš, přejmenuješ nebo přesuneš hudební událost, zkontroluj vypočtené okno i ID události v [AdaptiveMusic.cs](OverwatchBros/Assets/Scripts/AdaptiveMusic.cs) a [profile.mjs](tools/music-cue-editor/dist/profile.mjs). Rozlišuj časy od začátku úseku, časy od konce kola a proměnlivé nebo nejdřívější možné časy.
- Před dokončením porovnej odpověď `/api/game-timing` s novým průběhem ve hře a ověř příslušnou událost v panelu **Časování ve hře**. Pokud má pevnou délku, zkontroluj i odkazy na značky a tlačítko **Nastavit konec podle hry**. Uložené úseky v `cues.json` jsou uživatelská data a časování hry se v nich neupravuje.
