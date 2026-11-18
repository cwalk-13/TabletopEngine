# Everdell Duo — card costs, points, star icons (read from photos)

Extracted 2026-11-18 from the user's close-up photos of all 80 cards (images 2–5).
Resolves the bulk of missing-data item #1 (costs + printed points) and #2 (star icons)
from `docs/engine-design/05-everdell-duo-definition.md`.

**Confidence:** all 8 cards the design doc already had legible (Mine, Spelunker, Trail
Guide, Air Balloon, Monk, Conductor, Harvester, Fool) were re-read from the photos and
**matched exactly**, so costs/points below are high-confidence unless flagged `(~)`.

**Cost legend:** T=twig, R=resin, P=pebble, B=berry, "giveUp"=discard 1 hand card (no
resource cost). Critters pay berries; constructions pay twig/resin/pebble — except the
four give-up cards (Crane, Innkeeper, Pirate Ship, Fool).

**Star (★):** a white star printed on a card's play/activate ability. See the note at the
bottom — the photos show stars on more cards than the doc's current `star` group, which
bears on ruling #3.

## Green Production (24) — points, cost

### Constructions (12)
| Card | Points | Cost |
|---|---|---|
| Barn | 1 | 2T `(~)` |
| Carnival | 0 | 3T 1P · ★ |
| Fairgrounds | 2 | 2T 1R 1P |
| Ferry | 1 | 3T 1R |
| General Store | 1 | 1T 1R 1P |
| Harbor | 2 | 2T 2R 1P |
| Mine | 1 | 1T 1R |
| Resin Refinery | 1 | 1P `(~)` |
| Scurrble Stadium | 1 | 2T 2R |
| Storehouse | 0 | 1T 1R 1P |
| Tea House | 1 | 1T 2R 1P |
| Twig Barge | 1 | 2R `(~)` |

### Critters (12)
| Card | Points | Cost |
|---|---|---|
| Baker | 2 | 3B |
| Barge Toad | 1 | 1B |
| Chip Sweep | 1 | 2B · ★ |
| Doctor | 2 | 2B |
| Farmer | 1 | 3B |
| Miller | 1 | 1B |
| Miner Mole | 1 | 2B · ★ |
| Monk | 0 | 2B |
| Peddler | 1 | 2B |
| Spelunker | 1 | 1B |
| Town Crier | 1 | 1B |
| Woodcarver | 1 | 2B |

## Tan Traveler (14)

### Constructions (7)
| Card | Points | Cost |
|---|---|---|
| Air Balloon | 2 | 1T 2R · ★ |
| Greenhouse | 1 | 1T 1R · ★ |
| Hotel | 1 | 1P `(~)` |
| Monastery | 1 | 1T 1R 1P |
| Pirate Ship | -1 | giveUp |
| Road | 1 | 1T 1R |
| Wall | 1 | 1T 1R 1P |

### Critters (7)
| Card | Points | Cost |
|---|---|---|
| Fool | -1 | giveUp |
| Hired Hoof | 2 | 3B |
| Juggler | 1 | 2B |
| Messenger | 1 | 3B |
| Postal Pigeon | 1 | 3B · ★? |
| Ranger | 1 | 2B |
| Wanderer | 0 | 1B |

## Red Destination (14)

### Constructions (7)
| Card | Points | Cost |
|---|---|---|
| Cemetery | 2 | 2P · ★? |
| Chapel | 3 | 2T 1R 1P |
| Inn | 2 | 1T 2R · ★ |
| Locomotive | 2 | 1T 1R · ★ |
| Lookout | 2 | 1T 1R 1P · ★ |
| Market | 3 | 2T 1R 1P |
| Post Office | 2 | 1T 1R 1P |

### Critters (7)
| Card | Points | Cost |
|---|---|---|
| Chipsmith | 2 | 3B · ★ |
| Conductor | 3 | 4B · ★ |
| Inventor | 0 | 2B |
| Map Maker | 1 | 2B · ★ |
| Shepherd | 1 | 3B |
| Storyteller | 2 | 3B · ★ |
| Teacher | 1 | 3B · ★ |

## Blue Governance (14)

### Constructions (7)
| Card | Points | Cost |
|---|---|---|
| Bridge | 0 | 2P `(~)` |
| Clocktower | 1 | 2T 1R |
| Courthouse | 1 | 1T 1R 2P |
| Crane | 1 | giveUp · ★ |
| Dungeon | 2 | 1T 1R · ★ |
| Gazette | 2 | 2T 1R |
| Sky Bridge | 1 | 3T 1R |

### Critters (7)
| Card | Points | Cost |
|---|---|---|
| Diplomat | 1 | 3B |
| Innkeeper | 1 | giveUp · ★ |
| Judge | 1 | 3B |
| Master Builder | 2 | 4B |
| Shopkeeper | 1 | 3B |
| Stargazer | 2 | 3B |
| Trail Guide | 2 | 3B · ★ |

## Purple Prosperity (14)

### Constructions (7)
| Card | Points | Cost |
|---|---|---|
| Bank | 2 | 1T 2R 2P |
| Castle | 3 | 2T 3R 3P |
| Ever Tree | 6 | 4T 3R 3P |
| Hall of Records | 3 | 1T 2R 1P |
| Hidden Spring | 2 | 3P `(~)` |
| Palace | 4 | 2T 2R 3P |
| Theater | 1 | 3T 2R |

### Critters (7)
| Card | Points | Cost |
|---|---|---|
| Architect | 2 | 4B |
| Bard | 2 | 4B |
| Chancellor | 2 | 5B |
| Harvester | 2 | 3B |
| Historian | 2 | 4B |
| King | 2 | 7B |
| Queen | 2 | 6B |

## Checks
- 80 cards total: 40 constructions + 40 critters. ✓
- Colour split 24 green / 14 tan / 14 red / 14 blue / 14 purple (matches `checks.expect`
  greenCards=24, constructions=40). ✓
- `(~)` = single-badge cost read; a hidden second resource is unlikely but unconfirmed:
  Barn, Resin Refinery, Twig Barge, Hotel, Bridge, Hidden Spring.

## Star icons — open ruling (#3)
The photos clearly show a white ★ on the discount/tuck cards the doc already groups as
`star` (Crane, Innkeeper, Dungeon, Trail Guide) **and** on the "play/activate for fewer"
cards the doc's ruling #3 currently treats as NON-star: Inn, Locomotive, Lookout,
Storyteller, Teacher, Conductor, Map Maker, Chip Sweep, Chipsmith, Carnival, Greenhouse,
Miner Mole, Air Balloon (and possibly Cemetery, Postal Pigeon). So the printed star is on
far more cards than the current `star` group. Ruling #3 (do these combine, or is it "one
★ ability per card play"?) needs the author's decision before the `star` group is finalised.
Points/costs above are independent of that ruling.

---

# Event tiles (32) — from images 7 & 8

All 32 read. Structure: 6 tiles per set A–E (30) + Faire + Journey (2).
**Icon legend:** mouse = critter card · house = construction card · green disc = green
(Production) · paw disc = red (Destination) · bag disc = tan (Traveler) · "S" disc = blue
(Governance) · flower disc = purple (Prosperity) · twig/resin/pebble/berry = resources ·
woven disc = occupied token · card = card.

**Requirement forms:**
- **Sets A/B/C (5 pts; Age of Peace 7):** absolute — "have at least the shown amount".
- **Sets D/E (6 pts):** comparative — "you have **more** (X + Y combined) than the opponent,
  with ≥1 of each and a combined total ≥ the number in parentheses." (Matches the doc's
  Tourism reading.)

| Tile | Set | Pts | Requirement |
|---|---|---|---|
| Pearlbrook Trade | A | 5 | 3 blue cards |
| Scurrble Champions | A | 5 | 3 red cards |
| Heroic Leadership | A | 5 | 2 purple cards |
| Edge of the Map | A | 5 | 3 cards of one colour among tan/red/blue/purple |
| Bountiful Harvest | A | 5 | 4 green cards |
| Perilous Travels | A | 5 | 3 tan cards |
| Making Connections | B | 5 | 2 Events achieved |
| Joyful Citizens | B | 5 | 3 constructions + 3 critters |
| Housing Innovation | B | 5 | 5 constructions |
| Population Growth | B | 5 | 5 critters |
| Balloon Tour | B | 5 | 8 cards in city |
| Farshore Treaty | B | 5 | 6 cards in hand |
| Emerland Treaty | C | 5 | 3 green + 1 purple |
| Farming Innovation | C | 5 | 3 green + 2 tan |
| Flower Festival | C | 5 | 2 red + 1 purple |
| History Recorded | C | 5 | 2 blue + 2 red |
| Wealthy Mining | C | 5 | 2 blue + 2 tan |
| Age of Peace | C | 7 | 2 of each of the 5 colours |
| Housing Boom | D | 6 | more critters + occupied tokens (≥5) |
| Prosperous Business | D | 6 | more constructions + resin (≥5) |
| Foe Defeated | D | 6 | more critters + berries (≥6) |
| Tourism | D | 6 | more critters + berries (≥4) |
| Silverfrost Treaty | D | 6 | more constructions + twigs (≥6) |
| Strong Construction | D | 6 | more constructions + pebbles (≥4) |
| Big Friends | E | 6 | more green + red cards (≥5) |
| Exploration | E | 6 | more cards in hand (≥5) |
| Gildin Treaty | E | 6 | more green + tan cards (≥5) |
| Honoring the Fallen | E | 6 | more tan + blue cards (≥3) |
| Thriving Production | E | 6 | more green + blue cards (≥5) |
| Diplomatic Journey | E | 6 | more tan + purple cards (≥3) |
| Faire | — | 5 | 1 card of each of the 5 colours (universal; starts in the pool) |
| Journey | — | 5 | end-game: most cards (hand + city); tie = nobody |

Reconciles with the doc's prior reads (Tourism, Farshore Treaty, Faire, Journey, Joyful
Citizens, Age of Peace, Bountiful Harvest, Prosperous "Town"→**Business**, set-E ≥3 tiles).

# River tiles (20) — from image 6

The full set is **20 distinct tiles, one copy each**: 8 special + 12 plain-gain. (Answers
the doc's open "how many copies of each, and what each plain tile gives".)

### 8 special (effects already in doc 05 `tiles/river.json`)
| Tile | Effect |
|---|---|
| riverTwoFarms | discard 1 card → activate 2 different Farms |
| riverCityGreen | activate 2 different green cards in your city |
| riverMeadowGreen | activate 2 different green cards in the Meadow |
| riverAnyWorker | activate any location with a worker on it |
| riverTrade | trade 1 resource → 3 of any |
| riverMeadowThenPlay | take a Meadow card, then may play a card for −1 |
| riverDrawThenPlay | draw from deck, then may play a card for −1 |
| riverPlay | play a card for −2 |

### 12 plain-gain (each: "gain the shown resources"; ⍟ = 1 of any resource)
| # | Gain |
|---|---|
| 1 | 3 berry |
| 2 | 2 twig + 1 resin |
| 3 | 2 pebble |
| 4 | 1 pebble + 1 resin |
| 5 | 1 twig + 1 resin + 1 berry |
| 6 | 2 ⍟ (any) |
| 7 | 2 twig + 2 berry |
| 8 | 2 resin + 1 berry |
| 9 | 1 twig + 1 ⍟ (any) |
| 10 | 1 twig + 2 resin |
| 11 | 1 resin + 2 berry |
| 12 | 2 twig + 1 pebble |

So `setup.components` riverTile count = 20 (one of each above); the `checks.expect`
riverTiles=20 now has concrete backing. Two plain tiles grant a wild "any resource" (⍟),
which the plain-tile `visit` effects should model as a `chooseCounter`/`gainAny`, not a
fixed resource.
