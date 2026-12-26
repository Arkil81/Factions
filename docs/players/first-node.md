# Your first node

> **In short:** a **node** is a place your faction owns: an ore field, an ice field, or a station.
> Owning one puts the server's economy to work for you. The site produces ore by itself, and a
> station you found there refines, manufactures and builds ships from its stock, with no
> blocks for you to build. In return it needs **visits** (left alone, a new node is lost in about two
> hours), **money** (a founded station has upkeep), and it can be **raided or captured**. There are
> four ways to get one: **claim** an abandoned site for free, **create** one for 1,000,000 credits,
> **buy** one from the NPC faction that holds it, or **take** one by force.

This is step 3 of [the path through Factions](README.md#your-path-through-factions). It assumes you
are in a player faction and have the [Factions UI](../install-client.md) client plugin.

## Is a node worth it?

> **In short:** if you are building refineries and assemblers by hand to process ore at scale, a
> node does that job for you. If you cannot visit regularly, wait until you can.

| What a node gives you | What it asks of you |
|---|---|
| **Ore for nothing.** The site produces ore from the deposit it sits on, into its own stock, even before there is a station. You collect it into your ship. | **Visits.** A node's **hold** fades when no member of your faction comes by. A brand-new node left alone is lost in about two hours; a well-kept one lasts much longer. |
| **A station without building one.** Founding spawns a complete station, with a store, contracts, a medical bay and a safe zone, for 100,000 credits. | **Upkeep.** Every founded station costs your faction about 30,000 credits an hour. A site with no station costs nothing. |
| **Industry at scale.** A refinery, manufactory or shipyard at your station works through the station's stock. It processes far more than an outpost you would build yourself. | **Risk.** NPC raids knock its hold down and switch off its safe zone for half an hour. Other factions, NPC or player, can besiege it and take it. |
| **Free respawn** at your station, once every five minutes. | **A leader.** Only a leader of your faction can accept a node or spend the faction's money. |
| **Convoy trade** with NPC factions, and ships your shipyard builds for you. | |

> **Do I need to spend hours building a headquarters?** No. A node starts as bare ground, and
> **founding** it puts a ready-made station there for you. You can rebuild it later as a design of your
> own (see [Growing your estate](growing-your-estate.md)), but you never have to.

## Before you start

- [ ] **Be in a player faction.** Terminal (**K**), **Factions** tab, then create or join one.
- [ ] **Have a leader available.** Only a leader or founder can accept a node, pay for one, or found
  a station. Every member can do everything else.
- [ ] **Put money in the faction account** if you will create or buy a node, or found a station. Terminal
  (**K**), **Factions** tab, select your faction, **Deposit**. The faction pays, not you.

## Four ways to get a node

| Way | Cost | How often you get the chance | You need |
|---|---|---|---|
| [Claim an abandoned site](#way-1-claim-an-abandoned-site) | Free | Rarely, and only for 8 hours | To be within 5 km of it |
| [Create a new node](#way-2-create-a-new-node) | 1,000,000 credits | Any time, anywhere far enough from other nodes | A spot that is clear |
| [Buy one from an NPC faction](#way-3-buy-one-from-an-npc-faction) | A price set by the seller: the ground, the station, its capabilities and stock | Whenever the owner is willing to sell | To have it on your map, and be on trading terms with the owner |
| [Take one by force](#way-4-take-one-by-force) | A fight, and your reputation with the owner | Whenever you are strong enough | Ships or a fleet, and a node to target |

### Way 1: claim an abandoned site

> **In short:** look for a **grey** marker that the map panel calls **Owner: unclaimed**, fly within
> 5 km of it, and type `yes` when the chat offer arrives.

**Why they are rare.** A site becomes claimable only when its owner gives it up: the owner abandons
it, lets its hold run down to zero, or runs out of money. The site then passes to **UNKN**, a
placeholder faction that stands for "nobody". It stays claimable for **8 hours** and then disappears.
NPC factions claim abandoned sites next to their own territory, so you are competing with them.

1. **Find one.** On the map (**M**), unclaimed places are grey. Click one: a free site says
   **Owner: unclaimed**; a site you have not been close enough to read says *Owner: not identified*.

   | Unclaimed field | Unclaimed station | Not identified yet |
   |---|---|---|
   | ![Grey rock](../images/nodes/field-unclaimed.png) | ![Filled grey hexagon](../images/nodes/stage-settlement-unclaimed.png) | ![Grey hexagon outline](../images/nodes/stage-settlement-unidentified.png) |

   On the HUD, the scanner shows it in grey too, such as ![Grey ore outline](../images/nodes/hud-ore-unclaimed.png),
   when SE's signal mode (**H**) is on Full display, or when you have a GPS on it.
   Without the client plugin it appears as a GPS marker ending in `(free)`, such as `Ore field (free)`,
   while you are seated at a ship's controls. More on markers: [Reading the map](reading-the-map.md).

2. **Fly within 5 km of it.** In a ship or on foot, it does not matter.

3. **Answer the offer.** Within a few seconds Factions whispers to you in chat:

   > *Our scouts report an unclaimed (ore) site (N123). Claim it for [TAG]? Reply yes or no.*

   A leader types `yes` in chat. If you are not a leader, you are told *Only a leader of [TAG] can
   accept or decline this offer*, and the offer goes to a leader of yours who is online. If several
   offers are open, name the site: `yes N123`.

4. **Done.** You are told *[TAG] now holds N123.* and the marker turns blue:

   ![Grey rock](../images/nodes/field-unclaimed.png) → ![Blue rock](../images/nodes/field-own.png)

- **If you answer `no`,** you are not asked again until everyone has left the site.
- **Not in a faction?** You are told the site is unclaimed and that you need a faction to claim it.
- **An abandoned station keeps what it had.** If the site already had a station, claiming it hands you
  the station, its stock and its upgrades.

### Way 2: create a new node

> **In short:** fly far enough from every other node, put 1,000,000 credits in the faction account,
> check the spot, and confirm. Your new node is bare ground at the spot you chose.

1. **Pick a spot.** A new node must be a minimum distance from every existing node, including ones
   you have never seen. The distance depends on where you are:

   | Where | Distance to the nearest node |
   |---|---|
   | Deep space | 500 km |
   | Inside an asteroid nest | 50 km |
   | In orbit around a planet, or in a planet's ring | 30 km |
   | On a planet's surface | 10 to 15 km, depending on the planet |

   What the node produces comes from what is there: build it over the ore you want. The node may be
   moved a little from where you stand, and the readout says so: *drops to ground 2 km below* on a
   planet, *pulled 5 km out to the gravity edge* in orbit, *drawn 3 km into the field* near asteroids.

2. **Fund it.** Put 1,000,000 credits in the faction account (terminal **K**, **Factions**, your
   faction, **Deposit**).

3. **Check the spot.** Set an **Expand** key in the plugin settings (it starts unset) and press it. A
   line appears at the top of the screen:

   - `SITE  CLEAR  (500 km separation, deep space)  1,000,000 cr from faction`: you can build here.
   - `SITE  OCCUPIED  (500 km separation here)  by nothing you can see — fly on`: another node is too
     close. It is often one you have never seen, so keep flying.
   - `SITE  NO GROUND`: on a planet, there is no ground under you to put it on.

   The **Exclusion sphere** map setting draws the area that has to be clear. By chat: `!factions expand`.

4. **Create it.** Set and press the **Expand commit** key, and confirm. By chat, a leader types
   `!factions expand confirm`. The node appears on your map in blue, at half hold.

### Way 3: buy one from an NPC faction

> **In short:** open a site or station an NPC faction holds from the map and press **Buy...**, or ask
> for the price with `!factions station buy <node>` and have a leader type
> `!factions station buy <node> confirm` within 5 minutes.

1. **Pick a node.** Any site or station on your map held by an NPC faction you are on trading terms
   with. It does not matter how far away it is. A node is not for sale if it is the owner's last node
   or its home, or while it is under attack. Player factions' nodes, and the Factorum's, are never
   for sale.

2. **Ask the price.** Open the node from the map and press **Buy...**, or type
   `!factions station buy <node>`. The answer names the price and what makes it up:

   > *[SELL] will sell N123 for 4,812,000 cr. ground 310,000 cr, station 4,100,000 cr, ...*

   The price is higher when the owner dislikes you or depends on the node, and lower when the owner
   is short of money. If the node is not for sale, the reply says why.

3. **Fund it.** The faction pays, from its account. If it is short, the reply says how much to
   deposit (terminal **K**, **Factions**, your faction, **Deposit**).

4. **Buy it.** A leader confirms in the node window, or types `!factions station buy <node> confirm`
   within 5 minutes of the quote. If the price has gone up in the meantime, nothing is charged and you
   are told the new price; confirm again to pay it.

5. **Done.** You are told *[TAG] now holds N123, bought from [SELL]*. The node arrives at full hold
   with its station, stock and capabilities. The seller's ships fly home. A bought station costs
   upkeep like a founded one.

The full price breakdown is in [Owning stations](owning-stations.md#buy-a-node-from-an-npc-faction-paid).

### Way 4: take one by force

> **In short:** besiege a station, or sit on an enemy's unbuilt site until it gives way, then accept
> the offer to claim it. It is an act of war, and it costs you reputation with the owner.

- **A station:** break its shield, do the damage, and when its hold has fallen far enough you are
  offered it: *You hold (node). Its owner cannot dislodge you. Take it?* Reply `yes`.
- **A site with no station:** stay within 3 km of a site owned by a faction you are enemies with. Its
  hold is stripped every five minutes. When the owner abandons it, it becomes unclaimed, and you
  claim it as in [way 1](#way-1-claim-an-abandoned-site).
- **With a fleet:** a leader can send the faction's warships to **Conquer** a node from the map.

The details are in [Fleets and combat](fleets-and-combat.md#attacking-a-station-yourself).

## Your first hour as an owner

> **In short:** stay near it for half an hour to secure it, collect the ore it makes, and found a
> station when you can afford the upkeep.

1. **Secure it.** A new node starts at about half hold. While any member of your faction is within
   5 km, hold builds up; about half an hour there, in one visit or several, brings it to full. Your
   other nodes nearby gain hold too, less for each step away.

   | Hold | What is happening |
   |---|---|
   | Rising | Someone from your faction is within 5 km. |
   | Steady | Nobody has been by for less than half an hour. |
   | Falling | Nobody has been by for half an hour or more. A full node lasts about four hours from then. |
   | 0 % | The node is lost and becomes unclaimed. |

   `!factions station status` lists your nodes and their hold. The node window's **Overview** tab
   shows it too: open the map, select the node, **Open node**.

2. **Collect its ore.** The site fills its stock with ore from its deposit. Dock a ship that belongs
   to your faction within 5 km, open the node window, press **Transfer…** and withdraw into your ship.
   You can deposit ore, ingots, components and seeds the same way. Transfers are free.

3. **Found a station** when you are ready to pay upkeep. Open the node window and press
   **Found…**, or have a leader type `!factions station found`. It costs 100,000 credits. The
   station's look follows your faction's naming theme, which the leader sets under **Naming…** in the
   station window: Pirate builds an armed, pirate-cut station, every other theme a civilian station
   with a store, contracts and a medical bay. Set the theme first: only a Refit changes the look of a
   station already built. See [Naming your stations](owning-stations.md#naming-your-stations).

   You are told *N123 is now a real station (100000 credits spent). It'll appear once someone gets
   close.* The station appears whenever a player is within about 15 km of it, with a 500 m safe zone.
   On the map, the marker gains a station shape:

   ![Blue rock](../images/nodes/stage-field-own.png) → ![Blue station](../images/nodes/stage-settlement-own.png)

4. **Respawn there.** Your founded station is now on the respawn screen, free, once every five minutes.

**Next:** [Growing your estate](growing-your-estate.md): refining, building ships, trading and
defending.
