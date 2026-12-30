using System;
using System.Globalization;
using Factions.Core;
using Factions.Wire;

namespace Factions
{
    /// <summary>Designs published from the blueprint window (FAC-438): the same name, scope, version,
    /// cap and trading-post rules a scan is held to, applied to grids no one watched being built, with
    /// the station's site declared by the publisher and the workshop author recorded.</summary>
    public sealed partial class FactionRuntime
    {
        private const string BlueprintPublishUsage = "Publish to Factions with a name, and who may use the design";

        /// <summary>The checks that need no grids, made before the client is asked to upload: the name,
        /// the scope and the version rules, and a site for a station. Null when the publish may go
        /// ahead, otherwise the refusal.</summary>
        internal string PrecheckBlueprintPublish(FactionState owner, WireBlueprintPublish b)
        {
            CaptureTarget target;
            SePrefabCatalogue catalogue;
            string refusal;
            if (!TryValidateCaptureRequest(owner, b.ScopeAll ? "all" : "own", b.Name, BlueprintPublishUsage,
                    out target, out catalogue, out refusal))
                return refusal;
            if (b.Station && FactionsWire.NormalizeSite(b.Site) == null)
                return "Choose where the station stands: Space or Surface.";
            return null;
        }

        /// <summary>Registers a blueprint <see cref="BlueprintCheck"/> has already passed. Runs on the
        /// game thread. Returns the reply; <paramref name="prefabId"/> is set when it registered.</summary>
        internal string RegisterPublishedBlueprint(FactionState owner, long identityId, WireBlueprintPublish b,
                                                   BlueprintCheckResult checkedBlueprint, DesignSource source,
                                                   out string prefabId)
        {
            prefabId = null;
            if (checkedBlueprint == null || checkedBlueprint.Grids == null) return "The blueprint did not arrive.";
            if (checkedBlueprint.Station != b.Station)
                return checkedBlueprint.Station
                    ? "That blueprint is a station (its main grid is static). Publish it again as a station and choose its site."
                    : "That blueprint is a ship (its main grid is not static), not a station.";

            CaptureTarget target;
            SePrefabCatalogue catalogue;
            string refusal;
            if (!TryValidateCaptureRequest(owner, b.ScopeAll ? "all" : "own", b.Name, BlueprintPublishUsage,
                    out target, out catalogue, out refusal))
                return refusal;

            string reply;
            bool registered;
            if (checkedBlueprint.Station)
            {
                string site = FactionsWire.NormalizeSite(b.Site);
                if (site == null) return "Choose where the station stands: Space or Surface.";
                reply = RegisterStationCapture(owner, identityId, checkedBlueprint.Grids, checkedBlueprint.Blocks,
                    default(Vec3), target, catalogue, null, site);
                registered = IsCaptured(reply, ScannedStationReplyPrefix);
            }
            else
            {
                string mismatch = DescribeVersionMismatch(catalogue, target, false, null);
                if (mismatch != null) return mismatch;
                reply = RegisterShipCapture(owner, identityId, checkedBlueprint.Grids, checkedBlueprint.Blocks,
                    target, catalogue, null);
                registered = IsCaptured(reply, CapturedReplyPrefix);
            }
            if (!registered) return reply;

            prefabId = target.PrefabId;
            if (source != null && _customPrefabStore != null) _customPrefabStore.SetSource(prefabId, source);
            _log.Write(owner.Tag + " BLUEPRINT_PUBLISHED prefab=" + prefabId
                       + " kind=" + (checkedBlueprint.Station ? "Station" : "Ship")
                       + " by=" + identityId.ToString(CultureInfo.InvariantCulture)
                       + " blocks=" + checkedBlueprint.Blocks.ToString(CultureInfo.InvariantCulture)
                       + (source != null && source.WorkshopId != 0 ? " workshop=" + source.WorkshopId.ToString(CultureInfo.InvariantCulture) : "")
                       + (source != null && source.AuthorSteamId != 0
                           ? " author=" + source.AuthorSteamId.ToString(CultureInfo.InvariantCulture)
                             + (source.AuthorVerified ? "" : " author_verified=false")
                           : "")
                       + (checkedBlueprint.ScriptsKept > 0 ? " scripts_kept=" + checkedBlueprint.ScriptsKept : "")
                       + (checkedBlueprint.ScriptsRemoved > 0 ? " scripts_removed=" + checkedBlueprint.ScriptsRemoved : "")
                       + (checkedBlueprint.ProjectionsRemoved > 0 ? " projections_removed=" + checkedBlueprint.ProjectionsRemoved : ""));

            if (checkedBlueprint.ScriptsRemoved > 0)
                reply += "\n" + checkedBlueprint.ScriptsRemoved + " programmable block script(s) were left out of the design. "
                         + "Keeping them takes the Scripter role on this server.";
            if (source != null && source.AuthorSteamId != 0)
                reply += "\nCredited to the workshop author" + (string.IsNullOrEmpty(source.AuthorName) ? "" : " " + source.AuthorName) + ".";
            return reply;
        }
    }
}
