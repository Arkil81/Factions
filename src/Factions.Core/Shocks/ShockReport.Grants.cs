namespace Factions.Core
{
    public static partial class ShockReport
    {
        /// <summary><c>SHOCK_GRANT id= tag= hulls= credits= node= hull=</c>: a grant made, with its size, so a
        /// money-supply or fleet movement can be attributed. <c>node</c> and <c>hull</c> are <c>-</c> for a
        /// cash grant.</summary>
        public static string GrantLine(ShockActiveDoc a, string tag, int hulls, long credits, string node, string hull)
        {
            return "SHOCK_GRANT id=" + a.Id.ToString(Inv) + " tag=" + (tag ?? "-")
                   + " hulls=" + hulls.ToString(Inv) + " credits=" + credits.ToString(Inv)
                   + " node=" + (node ?? "-") + " hull=" + (hull ?? "-");
        }
    }
}
