# Growing your estate

> **In short:** once you have a founded station, you grow it by **developing** it: a refinery first,
> then a manufactory, then a shipyard. Each upgrade works through the station's **stock**, so loading
> a node with ore and telling it what to keep in stock makes it refine for you. From there your
> faction can trade by convoy, build its own fleet, and take more nodes. Keep visiting and keep the
> faction account above water, or you lose what you built.

This is step 4 of [the path through Factions](README.md#your-path-through-factions), after
[Your first node](first-node.md). Commands marked **leader** need a leader of your faction.

## Milestone 1: keep it alive

> **In short:** visit regularly, keep money in the faction account, and turn on automatic hold
> payments for nodes you cannot visit.

- **Visit.** Half an hour within 5 km, in one stay or several, tops a node up to full hold. Your other
  nodes up to three steps away gain too, at half the rate per step. **Keep your nodes close together**
  and one visit looks after several.
- **Pay for hold you cannot visit for.** In the station window, **Hold…**, or
  `!factions station hold` (**leader**), pays automatically to keep chosen nodes' hold up.
  `!factions station budget` caps what this may spend.
- **Watch the account.** Each founded station costs about 30,000 credits an hour. A faction that runs
  out of money loses nodes, worst earners first. Top it up with **Deposit** (terminal **K**,
  **Factions**).
- **Read the Events tab** (terminal **K**, **Events**): attacks, raids and losses are marked with an
  exclamation mark.

## Milestone 2: your first refinery

> **In short:** develop a **Refinery**, deposit ore into the station's stock, and add a **stock order**
> for the ingot you want. The refinery works towards it, and you withdraw the ingots.

This is what "loading up a node with iron" means: putting raw material where the station's industry
can use it.

1. **Develop a refinery.** Station window, **Develop…**, or
   `!factions station develop Refinery` (**leader**). An upgrade costs 25,000 credits plus materials,
   which are taken from your faction's stock. The window shows what is missing.
2. **Load the node.** Fly ore to the station, dock a ship of your faction within 5 km, press
   **Stock…** and deposit it. The site's own deposit adds ore by itself as well.
3. **Say what you want.** Station window, **Orders…**, or for example
   `!factions station orders stock N123 Ingot:Iron 20000` (**leader**). The station now keeps
   20,000 iron ingots on hand: the refinery makes them from the ore in stock, and nobody hauls or sells
   them away.
4. **Collect.** **Stock…**, withdraw the ingots into your ship.

> **Why is my refinery idle?** Your station's industry only makes what something is asking for:
> a stock order, a ship being built, or an upgrade being installed. Ore with nothing asking for its
> ingots stays ore. The station window's **Demand** tab shows what your station is asking for.

The basic **Refinery** handles the common metals. **Refinery II** refines the full set of ingots.

## Milestone 3: the upgrade ladder

> **In short:** Refinery, then Manufactory, then Shipyard. The rest you add when you need them.

Each upgrade has levels; installing one you already have raises its level. A requirement counts
anywhere in your faction, not only at the same station.

| Upgrade | What it does | Needs first |
|---|---|---|
| Refinery | Ore into common-metal ingots | |
| Refinery II | Ore into every kind of ingot | Refinery |
| Manufactory | Ingots into components | Refinery |
| Manufactory II | More and better components | Manufactory |
| Shipyard | Builds ships for your faction | Manufactory |
| Fuel depot | Ice into fuel | |
| Sensor array | Your station sees 75 km further | |
| Farm | Grows crops | |
| Food processor | Crops into meals | Farm |
| Habitat | Beds, medical and kitchen for workers | |

## Milestone 4: trade by convoy

> **In short:** turn on convoy trade and NPC factions start buying your surplus and bringing what
> your stations need.

- **Trade…** in the station window, or `!factions station trade both on` (**leader**). Buying also
  tells neighbouring NPC factions what your stations need, so their convoys bring it.
- `!factions station tradebudget` (**leader**) sets how much the faction may spend.

More in [Trading as a faction](trading.md#trading-as-a-faction).

## Milestone 5: your own ships

> **In short:** with a shipyard, list the ships you want in your **fleet doctrine**, and the shipyard
> builds them from stock. They then fly for you on their own.

1. **Develop a Shipyard** (it needs a Manufactory in your faction first).
2. **Open the Fleet window** (terminal **K**, **Assets**, **Fleet**) and add a line with **New line…**:
   a design and how many you want. The count includes ships you already have.
3. **Watch it build.** **Shipyard…** in the station window shows what is being built and what parts
   are missing. Deposit the missing parts, or let the refinery and manufactory make them.
4. **Use your own designs.** `!factions ship capture own (name)` adds the ship you are looking at to
   your faction's designs. `!factions station scan own (name)` does the same for a station, which you
   can then rebuild a node as with **Refit…**.

Your ships can also mine for you: `!factions station mine auto` (**leader**) sets up a recurring run
from a resource site to a station. Details: [Fleets and combat](fleets-and-combat.md).

## Milestone 6: a second node, and a third

> **In short:** grow outwards from what you hold. Nodes close together share the hold you build by
> visiting, and each new station adds upkeep.

- Get more nodes the [same three ways](first-node.md#three-ways-to-get-a-node).
- A **sensor array** shows what is coming: raids, convoys and intruders, further out.
- A stock order at one station can be filled from another of your stations' surplus.

## Milestone 7: defend what you hold

> **In short:** NPC factions raid and try to conquer player stations too. Be there, keep warships in
> your doctrine, and set a **Defend** campaign on nodes under threat.

- **Know when it happens.** The **Events** tab, and the map: a station under attack has a pulsing
  orange-red ring, red once its shield is down.
- **What a raid does.** A raid that lands knocks the node's hold down by up to a third and switches its
  safe zone off for half an hour.
- **Respond.** Be there yourself, which also restores hold. A leader can place a **Defend** campaign
  from the map. Keep combat ships in your fleet doctrine.
- **Make peace where you can.** A pact or alliance with an NPC faction stops it raiding you. See
  [Diplomacy](diplomacy.md).
- **If you lose a node,** it becomes unclaimed with its stock and upgrades still in it, and anyone can
  claim it for 8 hours, including you. Ships based there move to your nearest other node.
