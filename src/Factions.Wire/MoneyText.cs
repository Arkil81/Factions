namespace Factions.Wire
{
    /// <summary>
    /// How a money cause is worded, wherever it is shown (FAC-609). Keyed by the server's
    /// <c>Factions.Core.MoneyCause</c> byte, mirrored here because the wire project references no
    /// Core. Values must match; never renumber. A byte this build does not know reads as
    /// unrecognised: a newer server, not a corrupt feed.
    /// </summary>
    public static class MoneyText
    {
        /// <summary>One past the highest cause this build knows.</summary>
        public const byte CauseCount = 49;

        public static bool IsKnown(byte cause)
        {
            return cause < CauseCount;
        }

        /// <summary>A short label for a table cell.</summary>
        public static string Name(byte cause)
        {
            switch (cause)
            {
                case 0: return "Unattributed";
                case 1: return "Station upkeep";
                case 2: return "Debt interest";
                case 3: return "Debt repayment";
                case 4: return "Central bank levy";
                case 5: return "Central bank grant";
                case 6: return "Central bank loan";
                case 7: return "Sold to the bank";
                case 8: return "Insolvency top-up";
                case 9: return "Store sale";
                case 10: return "Store purchase";
                case 11: return "Salvage";
                case 12: return "Repair";
                case 13: return "Grid storage fee";
                case 14: return "Refuel";
                case 15: return "Rearm";
                case 16: return "Ship sale";
                case 17: return "Design registration";
                case 18: return "Restoration";
                case 19: return "Station bought";
                case 20: return "Station sold";
                case 21: return "Expansion";
                case 22: return "Station founded";
                case 23: return "Workers recruited";
                case 24: return "Station development";
                case 25: return "Gift";
                case 26: return "Trade settlement";
                case 27: return "Trade convoy fee";
                case 28: return "Cargo purchase";
                case 29: return "Mining fee";
                case 30: return "Raid loot";
                case 31: return "Reinforcement";
                case 32: return "Patrol";
                case 33: return "Guard";
                case 34: return "Attack launched";
                case 35: return "Fuel";
                case 36: return "Contract";
                case 37: return "Bounty";
                case 38: return "Member deposit";
                case 39: return "Member withdrawal";
                case 40: return "Admin adjustment";
                case 41: return "Refund";
                case 42: return "Faction action";
                case 43: return "Passage toll";
                case 44: return "Resurgence";
                case 45: return "Holding cost";
                case 46: return "Windfall";
                case 47: return "Suit gear";
                case 48: return "Training";
                default: return "Unrecognised";
            }
        }

        /// <summary>What the cause is, in a sentence, for the detail panel. Written for the faction
        /// side; <paramref name="personal"/> words the few causes whose direction differs for a
        /// player's own wallet.</summary>
        public static string Explain(byte cause, bool personal)
        {
            switch (cause)
            {
                case 0: return "A balance change the server did not label. If you see this often, report it.";
                case 1: return "Every developed station costs upkeep each income pass.";
                case 2: return "Interest on the faction's outstanding debt. It is added to the debt each income pass and paid off with it.";
                case 3: return "Money above the safety floor goes to paying down debt first.";
                case 4: return "The central bank takes a share of large treasuries to keep the money supply stable.";
                case 5: return "The central bank granted the faction money.";
                case 6: return "The central bank lent the faction money. It is added to the debt.";
                case 7: return "The central bank bought surplus stock from a station.";
                case 8: return "The treasury fell below the insolvency floor and was lifted back to it.";
                case 9: return personal
                    ? "You bought from a station's store."
                    : "A customer bought from one of the faction's station stores.";
                case 10: return personal
                    ? "You sold to a station's store."
                    : "One of the faction's station stores bought from a customer.";
                case 11: return personal
                    ? "A station paid you for a salvaged wreck."
                    : "A station paid a player for a salvaged wreck.";
                case 12: return "A ship was repaired at a station.";
                case 13: return "A stored ship was fetched early.";
                case 14: return "A docked ship was refuelled from a station.";
                case 15: return "A docked ship was rearmed from a station.";
                case 16: return personal ? "You bought a ship from a station's store." : "A ship was sold from a station's store.";
                case 17: return "A ship design was registered for restoration.";
                case 18: return personal
                    ? "A restore step was charged. The price includes the bank's share."
                    : "A station's share of a restore.";
                case 19: return "The faction bought a station.";
                case 20: return "The faction sold a station.";
                case 21: return "The faction claimed a new node.";
                case 22: return "The faction founded a station on one of its nodes.";
                case 23: return "Workers were recruited at a station.";
                case 24: return "A station capability was developed.";
                case 25: return "A gift was sent or received.";
                case 26: return "A trade convoy arrived and settled.";
                case 27: return "The fee for sending a trade convoy.";
                case 28: return "Cargo bought from another faction when a convoy loaded.";
                case 29: return "A fee for mining at another faction's node.";
                case 30: return "Credits taken from a convoy by a raid.";
                case 31: return "The cost of sending ships to reinforce a station.";
                case 32: return "The cost of sending a patrol.";
                case 33: return "The cost of a standing guard.";
                case 34: return "The cost of launching a raid or a conquest.";
                case 35: return "Fuel bought for a departing fleet.";
                case 36: return "The cost of a contract completed for the faction.";
                case 37: return "A bounty paid for a kill.";
                case 38: return personal ? "You deposited money into the faction." : "A member deposited money into the faction.";
                case 39: return personal ? "You withdrew money from the faction." : "A member withdrew money from the faction.";
                case 40: return "An administrator set the balance directly.";
                case 41: return "A charge was returned because what it paid for did not happen.";
                case 42: return "The cost of an action the faction took.";
                case 43: return "Credits paid to a raider for passage instead of being robbed, or collected by one.";
                case 44: return "The faction regrouped after being driven from all its ground.";
                case 45: return "Cash held far above what the faction's assets back is charged a holding cost each income pass. The money leaves circulation.";
                case 46: return "A one-time sum that came to the faction with a world event.";
                case 47: return "Plating or a personal shield was fitted or repaired at a station.";
                case 48: return "Fitness training at a station. The money leaves circulation.";
                default: return "This client does not recognise this entry. The server is newer than the client.";
            }
        }
    }
}
