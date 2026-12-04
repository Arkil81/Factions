using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Factions.Wire
{
    /// <summary>
    /// The words for what a thing costs and why a thing is not happening, drawn from the node detail
    /// and option messages: an install or hull bill as have/need lines, an idle production bank's
    /// reason, the time left before a stalled build is abandoned, and the spend-budget window. Here
    /// rather than in the client so the wire tests reach it. Names and money go through
    /// <see cref="UiText"/>; ASCII only.
    /// </summary>
    public static class CostText
    {
        /// <summary>"Steel Plate (component): 80 of 200, 120 short". <paramref name="name"/> is the
        /// display name to use for the key, or null for <see cref="UiText.Item"/>.</summary>
        public static string BillLine(WireBillLine line, string name)
        {
            string label = string.IsNullOrEmpty(name) ? UiText.Item(line.Key) : name;
            string head = label + ": " + UiText.Number(Math.Max(0L, line.Have)) + " of " + UiText.Number(line.Need);
            long missing = line.Need - Math.Max(0L, line.Have);
            return missing > 0 ? head + ", " + UiText.Number(missing) + " short" : head + ", covered";
        }

        /// <summary>The lines of a bill, shortest-covered first so what is missing leads, then by key.
        /// <paramref name="nameOf"/> resolves a display name per key, or null for the plain one.</summary>
        public static List<string> BillLines(WireBillLine[] bill, Func<string, string> nameOf)
        {
            var lines = new List<string>();
            if (bill == null || bill.Length == 0) return lines;
            var ordered = new List<WireBillLine>(bill);
            ordered.Sort(delegate (WireBillLine a, WireBillLine b)
            {
                bool aShort = a.Have < a.Need, bShort = b.Have < b.Need;
                if (aShort != bShort) return aShort ? -1 : 1;
                return string.CompareOrdinal(a.Key, b.Key);
            });
            foreach (WireBillLine line in ordered)
                lines.Add(BillLine(line, nameOf != null ? nameOf(line.Key) : null));
            return lines;
        }

        /// <summary>How many lines of a bill are not yet covered.</summary>
        public static int ShortCount(WireBillLine[] bill)
        {
            int n = 0;
            if (bill == null) return 0;
            foreach (WireBillLine line in bill) if (line.Have < line.Need) n++;
            return n;
        }

        /// <summary>"Needs 3 items, 1 short" or "Needs 3 items, all in stock". Empty for no bill.</summary>
        public static string BillSummary(WireBillLine[] bill)
        {
            if (bill == null || bill.Length == 0) return "";
            int shortCount = ShortCount(bill);
            string head = "Needs " + bill.Length.ToString(CultureInfo.InvariantCulture)
                          + (bill.Length == 1 ? " item" : " items");
            return shortCount == 0
                ? head + ", all in stock across your stations"
                : head + ", " + shortCount.ToString(CultureInfo.InvariantCulture) + " short";
        }

        /// <summary>One idle bank as a sentence: "Refinery: not producing for 12 min - nothing it
        /// can make is wanted." <paramref name="capLabel"/> is the capability's display name.</summary>
        public static string IdleLine(WireNodeIdleBank bank, string capLabel, string keyName)
        {
            string label = string.IsNullOrEmpty(capLabel) ? UiText.Capability(bank.Cap) : capLabel;
            var sb = new StringBuilder(label).Append(": not producing");
            if (bank.IdleSeconds >= 60) sb.Append(" for ").Append(UiText.Duration(bank.IdleSeconds));
            sb.Append(" - ").Append(IdleReason(bank, keyName)).Append('.');
            return sb.ToString();
        }

        /// <summary>The reason half of <see cref="IdleLine"/>.</summary>
        public static string IdleReason(WireNodeIdleBank bank, string keyName)
        {
            switch ((WireIdleReason)bank.Reason)
            {
                case WireIdleReason.Oversupplied:
                    return "everything it can make is already stocked past what your faction wants of it";
                case WireIdleReason.NoInput:
                    string key = string.IsNullOrEmpty(keyName) ? UiText.Item(bank.Key) : keyName;
                    return string.IsNullOrEmpty(key)
                        ? "what it would make is wanted, but its inputs are not at this station"
                        : "what it would make is wanted, but it is short of " + key + " at this station";
                default:
                    return "nothing it can make is wanted by your faction right now";
            }
        }

        /// <summary>When a build is abandoned for lack of progress: "If nothing lands for another
        /// 5 h 20 min of working time, it is abandoned ...", or the rule is off. Empty when the
        /// server did not say (a negative that is not -1 never occurs on the wire).</summary>
        public static string AbandonLine(double abandonInSeconds, bool working)
        {
            if (abandonInSeconds < 0)
                return "Abandonment is off on this server: a build waits however long its supply takes.";
            string left = UiText.Duration((long)abandonInSeconds);
            string tail = ", it is abandoned and what it collected goes back to this station.";
            if (!working)
                return "Waiting for a slot does not count against it. Once it is working, if nothing lands for "
                       + left + tail;
            return abandonInSeconds <= 0
                ? "It is due to be abandoned at the next shipyard pass; what it collected goes back to this station."
                : "If nothing lands for another " + left + " of working time" + tail;
        }

        /// <summary>"Budgets are counted per 30 s window." or that they are uncapped.</summary>
        public static string BudgetWindowLine(int windowSeconds)
        {
            if (windowSeconds <= 0) return "Spend budgets are uncapped on this server.";
            return "A window is " + UiText.Duration(windowSeconds) + ": each budget refills that often.";
        }

        /// <summary>"Faction treasury: 12,500 cr."</summary>
        public static string TreasuryLine(long treasury)
        {
            return "Faction treasury: " + UiText.Credits(treasury) + ".";
        }

        // ---- Services Terminal (FAC-575: SVC-7, SVC-16, SVC-21, SVC-22, SVC-23) ----------------

        /// <summary>A charge to the player's own wallet against its balance: "Paid from your own
        /// wallet, not the faction account: you have 1,200 cr, 800 cr short." A negative
        /// <paramref name="balance"/> is not known and is left out.</summary>
        public static string WalletLine(long cost, long balance)
        {
            var sb = new StringBuilder("Paid from your own wallet, not the faction account");
            if (balance >= 0)
            {
                sb.Append(": you have ").Append(UiText.Credits(balance));
                if (cost > balance) sb.Append(", ").Append(UiText.Credits(cost - balance)).Append(" short");
            }
            return sb.Append('.').ToString();
        }

        /// <summary>"Sold by Hub Alpha [ABC]." Empty when the server named neither.</summary>
        public static string SellerLine(WireSupplyTerms terms)
        {
            bool station = !string.IsNullOrEmpty(terms.StationName);
            bool tag = !string.IsNullOrEmpty(terms.SellerTag);
            if (!station && !tag) return "";
            var sb = new StringBuilder("Sold by ");
            if (station) sb.Append(terms.StationName);
            if (tag) sb.Append(station ? " [" : "[").Append(terms.SellerTag).Append(']');
            return sb.Append('.').ToString();
        }

        /// <summary>"Your friendly standing with [ABC] takes 7.5% off: 1,500 cr saved." Empty when no
        /// discount applied. <paramref name="charged"/> is what was or would be paid; the saving is
        /// left out when the list total is not known.</summary>
        public static string DiscountLine(WireSupplyTerms terms, long charged)
        {
            if (terms.DiscountPermille <= 0) return "";
            string who = string.IsNullOrEmpty(terms.SellerTag) ? "the station's faction" : "[" + terms.SellerTag + "]";
            string pct = (terms.DiscountPermille / 10.0).ToString("0.#", CultureInfo.InvariantCulture) + "%";
            var sb = new StringBuilder("Your friendly standing with ").Append(who).Append(" takes ").Append(pct).Append(" off");
            long saved = terms.ListCredits - charged;
            if (terms.ListCredits > 0 && saved > 0) sb.Append(": ").Append(UiText.Credits(saved)).Append(" saved");
            return sb.Append('.').ToString();
        }

        /// <summary>The retrieval a withdrawn hull goes through at this terminal: "Retrieval here
        /// takes about 12 min; Expedite skips the wait for 3,600 cr from your wallet." or that it is
        /// ready at once.</summary>
        public static string RetrievalLine(long seconds, long expediteCredits)
        {
            if (seconds <= 0)
                return "Retrieval here is immediate. Factions charges nothing for the withdrawal.";
            var sb = new StringBuilder("Retrieval here takes about ").Append(UiText.Duration(seconds));
            if (expediteCredits > 0)
                sb.Append("; Expedite skips the wait for ").Append(UiText.Credits(expediteCredits)).Append(" from your wallet");
            else
                sb.Append("; Expedite skips it free of charge");
            return sb.Append(". Factions charges nothing for the withdrawal.").ToString();
        }

        /// <summary>A stored row's short form, after its distance: "ready in 12 min" or "ready at once".</summary>
        public static string RetrievalCell(long seconds)
        {
            return seconds <= 0 ? "ready at once" : "ready in " + UiText.Duration(seconds);
        }

        /// <summary>The scan dialog's cost-and-cap sentence. <paramref name="maxBlocks"/> 0 means the
        /// server did not send its cap, and the default is named as a default.</summary>
        public static string ScanCapLine(int maxBlocks, bool station)
        {
            string what = station ? "station design" : "design";
            if (maxBlocks <= 0)
                return "Scanning is free. A " + what + " may have at most 5,000 blocks (the default cap; a server can set another).";
            return "Scanning is free. On this server a " + what + " may have at most "
                   + UiText.Number(maxBlocks) + " blocks.";
        }

        /// <summary>The Repair panel's wallet line against what the shown action would cost:
        /// "Your wallet: 12,000 cr." or "..., 3,000 cr short of the total." Empty when unknown.</summary>
        public static string RepairWalletLine(long balance, long cost)
        {
            if (balance < 0) return "";
            string head = "Your wallet: " + UiText.Credits(balance);
            return cost > balance
                ? head + ", " + UiText.Credits(cost - balance) + " short of the total."
                : head + ".";
        }
    }
}
