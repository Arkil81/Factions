# Owning stations

> **In short:** this page is the reference for running nodes. If you have not got one yet, start with
> the step-by-step [Your first node](first-node.md), then [Growing your estate](growing-your-estate.md).
> The essentials: you get a node by claiming, creating or buying one; hold fades a couple of hours
> after your last visit; a founded station costs upkeep; and a lost node passes to whoever claims it
> next.

A player faction can own nodes, just as an NPC faction does: resource sites, outposts and full
stations. Owning nodes is what lets your faction trade by convoy, build its own ships, respawn at
its own stations and take part in the wider economy.

You need to be in a player faction to own anything. Create or join one in the game's own Factions
screen (**K**, then the **Factions** tab). Only a **leader** of the faction can spend its money or
change its settings; every member can see everything.

## Getting a node

There are three peaceful ways: claim a site nobody owns, create a new one, or buy one from the NPC
faction that holds it. A node can also be taken by force; see
[Fleets and combat](fleets-and-combat.md).

### Accept a claim offer (free)

When you are at a site that nobody owns, Factions may offer it to your faction in chat:

> *Our scouts report an unclaimed (ore) site (N123). Claim it for [TAG]? Reply yes or no.*

Type `yes` in chat to take it, or `no` to leave it. Only a leader of your faction can answer. If no
leader is online, the member who receives the offer is told that a leader must answer it, and the
offer goes to the first leader who comes online. If you are not in a faction, you are told the site
is free and that you need a faction to claim it.

If your faction has more than one offer open, a plain `yes` answers none of them. You are told which
sites are on offer, and you answer one at a time by naming it, for example `yes N123` or `no N123`.

You are offered a site when you come within 5 km of it. Sites become unclaimed when their owner
abandons them, lets their hold fall to zero, or runs out of money. They pass to **UNKN**, the
placeholder for "nobody", and stay claimable for 8 hours before they disappear. On the map they are
grey, and the panel says *Owner: unclaimed*: see [Reading the map](reading-the-map.md).

### Create a node where you stand (paid)

Your faction can also create a brand-new node at your current position, if the spot is far enough
from every other node. This costs 1,000,000 credits, paid from the faction's own account.

With the client plugin, set an **Expand** key and an **Expand commit** key in the plugin settings
(both are unset at first). Press the Expand key to show or hide a readout at the top of the screen:

- *SITE CLEAR* means a node can be created here, and shows the cost.
- *SITE OCCUPIED* means another node is too close. It does not say which one or where. A new node
  must be 500 km from every other node in deep space, 50 km in an asteroid nest, 30 km in orbit, and
  10 to 15 km on a planet's surface, so you may need to fly a long way before a site is clear.

Press the Expand commit key to create the node. You are asked to confirm first.

By chat, `!factions expand` checks the spot and `!factions expand confirm` creates the node. Only a
leader can confirm.

The money comes from the faction's account, not your own. To put money into it, open the terminal
(**K**), go to the **Factions** tab, select your faction and use **Deposit**.

### Buy a node from an NPC faction (paid)

Your faction can buy a site or station that an NPC faction holds, from anywhere, as long as the node
is on your map. Only a leader can buy.

- **In the node window:** open the node from the map. On a node an NPC faction holds, the last button
  reads **Buy...**. It shows the price, broken down into what makes it up, and asks you to confirm.
  If the node is not for sale, the button is greyed and its tooltip says why.
- **By chat:** type `!factions station buy <node>` (for example `!factions station buy N123`), or
  just `!factions station buy` for the nearest one on your map. To buy, a leader types
  `!factions station buy <node> confirm` within 5 minutes.

The price is paid from the faction's account. If the account is short, nothing is charged, and you
are told how much it holds and how much to deposit. If the price has risen since you were shown it,
nothing is charged either: you are given the new price and can confirm again. If it has fallen, you
pay the lower price.

**What the price is made of:**

- **Ground:** about a day of what the site produces at full hold.
- **Station:** 5% of the station's value, which is a few million credits for a typical station.
  Nothing for a bare site.
- **Capabilities:** what it would cost to install the station's refinery, shipyard and other
  capabilities again.
- **Goods:** 5% of the value of the stock in the station.

That total is then raised or lowered:

- **Standing.** The seller charges up to double if it dislikes you, falling to the plain price if
  you are allies.
- **Importance to the seller.** A node that earns a large share of the seller's income, or holds a
  capability the seller has nowhere else, costs more.
- **The seller's finances.** A faction close to bankruptcy sells for less, down to half price.

**When a node is not for sale.** The quote tells you why. A node cannot be bought:

- if it belongs to a player faction, or to nobody (claim it instead);
- from a faction that makes no agreements with anyone;
- from a faction that will not trade with you, because of hostile standing, war or an embargo;
- if it is the seller's last node, or its home;
- while it is under attack or contested, or shortly after players have attacked it;
- if it is not on your map. Your faction has to have seen it first;
- if you have not identified who holds it. A node seen only as a contact has to be looked at closer first.

The Factorum never sells. Other factions will sell several nodes in a row, but never their last one
or their home.

**What you get.** The node becomes yours at full hold, with its safe zone up. Its stock and
capabilities come with it, and its name follows your faction's naming settings (see
[Naming your stations](#naming-your-stations)). The seller's ships based
there fly home; they are not part of the sale. Buying does not change your standing with the
seller. A bought station costs the same upkeep as a founded one (see
[Founding a station](#founding-a-station)).

## Holding a node

Every node has a **hold** percentage, which shows how firmly your faction holds it. A node whose
hold falls to zero is lost.

- **Being there builds hold.** While a member of your faction is within about 5 km of a node you
  own, its hold rises. It takes about half an hour of presence, in one visit or several, to bring a
  node to full hold. Your nodes up to three steps away gain too, at half the rate per step.
- **Hold fades when nobody is there.** Half an hour after the last visit, hold starts to fall, by
  about a quarter of full hold every hour. A full node lasts about four hours after that; a newly
  claimed one, which starts at about half, lasts about two.
- **You can pay to keep hold up.** In the node window, **Hold…** (or `!factions station hold`)
  sets the faction to pay automatically for hold on chosen nodes. **Budget** settings
  (`!factions station budget`) limit how much it spends.
- **Attacks reduce hold.** Another faction besieging or occupying your node strips its hold. See
  [Fleets and combat](fleets-and-combat.md).

## Founding a station

A claimed node starts as a bare site. **Founding** it builds a station there, with a safe zone,
stores and services. Founding costs 100,000 credits. The station's look follows your faction's
naming theme: the Pirate theme builds an armed, pirate-cut station, every other theme a civilian
station with a store, contracts and a medical bay. The look cannot be changed later except by a Refit.
The station is ready-made: you do not build it. It appears whenever a player is within about 15 km of
the node, with a 500 m safe zone.

Every founded station costs upkeep, about 30,000 credits an hour, from the faction's account. A site
with no station costs nothing to hold.

Open the node's node window and press **Found…**, or use `!factions station found`.

Once founded, you can rename the station in its **Naming** window or with `!factions station rename`.

## Naming your stations

The **Naming…** button on a station window's heading row opens your faction's naming settings. The
leader sets them; they apply to every station.

- **Theme**: Military, Miner, Trader, Builder or Pirate. New station names come from it, and so does
  the look of stations you found. Stations already standing keep their names and looks.
- **Taken stations**: what happens to a station's name when you found, claim, capture or buy it.
  - *Keep the name, suggest one* (the default): the station keeps its name. You are told the theme's
    suggestion in chat, and the button reads **Naming (1)** until you take it or leave it. Nothing
    pops up, so a capture in the middle of a fight never takes your controls.
  - *Rename from the theme*: the station is renamed straight away.
  - *Keep the name*: nothing changes and nothing is suggested.

The same window renames the station you have open.

## Building up a station

Stations grow by adding **capabilities**: a refinery, a manufactory, a shipyard, a fuel depot, a
sensor array that extends how far your station can see, and others. Each one costs credits plus real
materials, and some need another capability somewhere in your faction first.

Use **Develop…** in the node window, or `!factions station develop`. Installing a capability you
already have raises its level.

### The node window

Open it with **Open node** on the map or in the terminal's **Assets** tab. Its tabs are:

- **Overview:** owner, hold, safe zone, value, ore density, shipyard and workers.
- **Stock:** what the station holds.
- **Ships:** ships based there.
- **History:** what has happened there.
- **Demand:** what the station needs.

All tabs except Overview are only for nodes your faction owns. The buttons along the side open the
station's shipyard, its standing orders, development, rebuilding (**Refit…**), trade settings, hold
settings, and stock transfers. **Abandon…** gives the node up (see
[Giving up a node](#giving-up-a-node)).

### Moving goods in and out

- **Transfer…** in the node window lets you withdraw goods from the station's stock, or deposit
  goods into it, while you are within 5 km.
- At your own station, the store block gains **Withdraw goods** and **Deposit goods** tabs that do the same from
  the store screen.

### Storing ships at a station

At your own station's Services Terminal, with the client plugin:

- **Send to Node** turns a docked ship into a stored ship at the node. Its cargo is added to the
  station's stock.
- Stored ships appear in **Stored Grids**, and **Pull** brings one back out. A ship held at the
  station you are standing in comes out at once; one held at another station takes the server's
  usual retrieval time, longer the farther away it is.

### Mining and standing orders

Your faction's mining ships can work for you:

- `!factions station mine` sends a one-off mining run from a resource site to a station.
- `!factions station mine auto` sets up a recurring run.
- **Orders…** in the node window, or `!factions station orders`, sets standing orders: keep a
  given amount of an item in stock at a station, or mine on a schedule.

## Respawning at your own station

With the client plugin, every station your faction has founded appears as an option on the respawn
screen. Respawning there is free, but you can only do it once every five minutes, whichever station
you choose. It is not available while the station's safe zone is down. The respawn screen says why an
option is unavailable.

Without the client plugin, respawning at your own station is not possible. Use a medical room or
survival kit instead.

## Giving up a node

A leader can give up a node the faction no longer wants: **Abandon…** in the node window, or
`!factions station abandon (nodeId) confirm`. Without `confirm` the command only says what would
happen, and the window asks before it sends anything.

- The node becomes unclaimed (UNKN) and its station is renamed. Anyone can claim it, you included.
- Ships based there fly to your nearest other node. If you hold no other node, they stay with it.
- Its stock, capabilities and queued builds stay with the node for whoever claims it next. To keep
  the stock, take it first: **Take** in the node window's Stock tab, within 5 km. The **Filter** box above that
  list finds an item by name; `ingot` or `ore` shows one kind.
- Nothing is paid back, and the node is not bought back for you later.

## Losing a node

A node is lost if its hold falls to zero, or if your faction runs out of money and cannot pay its
way. A lost node becomes unclaimed, and anyone can claim it for 8 hours, with its stock and upgrades
still in it. Ships of yours based there move to your nearest other node.

Another faction can also take a node from you by force. See
[Fleets and combat](fleets-and-combat.md).
