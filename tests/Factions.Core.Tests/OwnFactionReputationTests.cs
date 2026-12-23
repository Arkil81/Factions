using System.Collections.Generic;
using Xunit;

namespace Factions.Core.Tests
{
    public class OwnFactionReputationTests
    {
        private const int Target = 500, Hostile = -1000;
        private const long Ann = 11, Ben = 12;

        private sealed class FakeField : IPersonalReputationField
        {
            public readonly Dictionary<string, int> Rows = new Dictionary<string, int>();
            public readonly HashSet<string> Factions = new HashSet<string> { "EXP", "AWL" };
            public int Writes, Resends;
            public bool Refuse;

            public int this[long id, string tag]
            {
                get { int v; return Rows.TryGetValue(id + "|" + tag, out v) ? v : Hostile; }
                set { Rows[id + "|" + tag] = value; }
            }
            public bool TryRead(long id, string tag, out int v) { v = this[id, tag]; return Factions.Contains(tag); }
            public bool Write(long id, string tag, int v) { if (Refuse) return false; Writes++; this[id, tag] = v; return true; }
            public bool Resend(long id, string tag) { Resends++; return true; }
            public int Clamp(int v) { return v; }
        }

        private static List<PlayerFactionMember> Members(params long[] ids)
        {
            var list = new List<PlayerFactionMember>();
            foreach (long id in ids) list.Add(new PlayerFactionMember(id, "EXP"));
            return list;
        }

        private static readonly long[] Nobody = new long[0];

        [Fact]
        public void AMemberWithNoRow_IsRaisedToTheTarget_AndOnlyTowardTheirOwnFaction()
        {
            var f = new FakeField();
            var r = new OwnFactionReputation(f).RunPass(Members(Ann), Nobody, Target, Hostile);
            Assert.Equal(1, r.Written);
            Assert.Equal(Target, f[Ann, "EXP"]);
            Assert.Equal(Hostile, f[Ann, "AWL"]);
            Assert.Equal(Hostile, f[Ben, "EXP"]);
        }

        [Fact]
        public void ASettledRoster_WritesNothingMore()
        {
            var f = new FakeField();
            var hold = new OwnFactionReputation(f);
            for (int i = 0; i < 5; i++) hold.RunPass(Members(Ann), new[] { Ann }, Target, Hostile);
            Assert.Equal(1, f.Writes);
            Assert.Equal(0, f.Resends);
        }

        [Fact]
        public void ARowAnotherServerAlreadySet_IsSentOncePerArrival()
        {
            var f = new FakeField();
            f[Ann, "EXP"] = Target;
            var hold = new OwnFactionReputation(f);
            hold.RunPass(Members(Ann), Nobody, Target, Hostile);
            Assert.Equal(0, f.Resends);
            hold.RunPass(Members(Ann), new[] { Ann }, Target, Hostile);
            hold.RunPass(Members(Ann), new[] { Ann }, Target, Hostile);
            Assert.Equal(1, f.Resends);
            hold.RunPass(Members(Ann), Nobody, Target, Hostile);
            hold.RunPass(Members(Ann), new[] { Ann }, Target, Hostile);
            Assert.Equal(2, f.Resends);
            Assert.Equal(0, f.Writes);
        }

        [Fact]
        public void LeavingPutsTheRowBack_AndTheOthersStay()
        {
            var f = new FakeField();
            var hold = new OwnFactionReputation(f);
            hold.RunPass(Members(Ann, Ben), Nobody, Target, Hostile);
            var r = hold.RunPass(Members(Ben), Nobody, Target, Hostile);
            Assert.Equal(1, r.Released);
            Assert.Equal(Hostile, f[Ann, "EXP"]);
            Assert.Equal(Target, f[Ben, "EXP"]);
        }

        [Fact]
        public void ARefusedRelease_IsRetried()
        {
            var f = new FakeField();
            var hold = new OwnFactionReputation(f);
            hold.RunPass(Members(Ann), Nobody, Target, Hostile);
            f.Refuse = true;
            hold.RunPass(Members(), Nobody, Target, Hostile);
            f.Refuse = false;
            Assert.Equal(1, hold.RunPass(Members(), Nobody, Target, Hostile).Released);
        }

        [Fact]
        public void AFormerMembersRow_MovedBySomethingElse_IsLeftAlone()
        {
            var f = new FakeField();
            var hold = new OwnFactionReputation(f);
            hold.RunPass(Members(Ann), Nobody, Target, Hostile);
            f[Ann, "EXP"] = 0;
            Assert.Equal(0, hold.RunPass(Members(), Nobody, Target, Hostile).Released);
            Assert.Equal(0, f[Ann, "EXP"]);
        }

        [Fact]
        public void AdoptedRows_AreReleasedForNonMembersOnly()
        {
            var f = new FakeField();
            f[Ann, "EXP"] = Target;
            f[Ben, "EXP"] = Target;
            f[Ben, "AWL"] = 0;
            var hold = new OwnFactionReputation(f);
            hold.Adopt(new[] { Ann, Ben }, new[] { "EXP", "AWL" }, Target);
            var r = hold.RunPass(Members(Ann), Nobody, Target, Hostile);
            Assert.Equal(1, r.Released);
            Assert.Equal(Target, f[Ann, "EXP"]);
            Assert.Equal(Hostile, f[Ben, "EXP"]);
            Assert.Equal(0, f[Ben, "AWL"]);
        }

        [Fact]
        public void ADisbandedFaction_IsForgottenWithoutAWrite()
        {
            var f = new FakeField();
            var hold = new OwnFactionReputation(f);
            hold.RunPass(Members(Ann), Nobody, Target, Hostile);
            f.Factions.Remove("EXP");
            Assert.Equal(0, hold.RunPass(Members(), Nobody, Target, Hostile).Released);
            f.Factions.Add("EXP");
            Assert.Equal(0, hold.RunPass(Members(), Nobody, Target, Hostile).Released);
        }
    }
}
