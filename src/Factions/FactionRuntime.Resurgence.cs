using System;
using System.Collections.Generic;
using Factions.Core;

namespace Factions
{
    /// <summary>The host half of <see cref="Resurgence"/> (FAC-632): runs the lifecycle step with its
    /// resurgence hooks, writes what happened to the DecisionLog, and hands the station of every node
    /// that turned to its new owner. Game thread only.</summary>
    public sealed partial class FactionRuntime
    {
        private void StepLifecycle(string conqueredPrefix)
        {
            FactionLifecycle.Step(_states, _world, _tuning,
                tag =>
                {
                    _log.Write(conqueredPrefix + " CONQUERED " + tag + " -> dormant");
                    if (_newsDesk != null) _newsInputs.OnConquered(tag);
                },
                OnResurgence, ResurgenceHullPool);
            LogShipEvacuations();
        }

        /// <summary>Bridge verb <c>factions resurgence</c>: <see cref="Resurgence.Describe"/>.</summary>
        internal string DescribeResurgence()
        {
            if (_world == null) return "resurgence: no session loaded.";
            return Resurgence.Describe(_states, _world, _tuning);
        }

        private IList<string> ResurgenceHullPool(string factionTag)
        {
            Func<string, string, IList<string>> picker = _shipyardManager.PrefabListPicker;
            return picker == null ? null : picker("Raid", factionTag);
        }

        private void OnResurgence(ResurgenceEvent e)
        {
            _log.Write("t" + _simTick + " " + e.Line);
            if (_newsDesk != null) _newsInputs.OnResurgence(e);
            if (e.NodeId == null
                || (e.Kind != ResurgenceEventKind.TurnedPirate && e.Kind != ResurgenceEventKind.Mutinied)) return;
            FactionState owner = null;
            for (int i = 0; i < _states.Count; i++)
                if (_states[i] != null && string.Equals(_states[i].Tag, e.Tag, StringComparison.OrdinalIgnoreCase))
                {
                    owner = _states[i];
                    break;
                }
            RenameStationForNewOwner(e.NodeId, owner, "STATION_TURNED_PIRATE");
        }
    }
}
