using System;
using System.Collections.Generic;
using Factions.Core;

namespace Factions
{
    /// <summary>
    /// The host half of the news desk (docs/news-broadcasts.md, Architecture and persistence): owns the
    /// <see cref="NewsDesk"/>, collects its <see cref="NewsInputs"/> from the places that clear them,
    /// steps it once per global pass, writes one <c>NEWS_PUBLISHED</c> DecisionLog line per broadcast,
    /// hands each broadcast to <see cref="NewsPublished"/>, and keeps <c>news.json</c>.
    ///
    /// <para>The runtime exists only on a server that simulates (Standalone or Authority), so the desk
    /// never runs on a Nexus agent. Game thread only.</para>
    /// </summary>
    public sealed partial class FactionRuntime
    {
        /// <summary><c>factions debug news</c>: every candidate the desk queues, merges, holds for want
        /// of a token or rejects, to the DecisionLog. Off by default; per-process.</summary>
        public static bool DebugNews;

        private NewsDesk _newsDesk;
        private readonly NewsInputs _newsInputs = new NewsInputs();
        private long _newsSavedRevision;
        private long _newsSavedDigestRevision;
        private NewsVoiceOverrides _newsVoiceOverrides;

        /// <summary>Per-tag outlet and voice overrides from <c>news_voices.json</c>; applied to the desk now
        /// if it exists, and when it is created otherwise.</summary>
        public void SetNewsVoiceOverrides(NewsVoiceOverrides overrides)
        {
            _newsVoiceOverrides = overrides;
            if (_newsDesk != null) _newsDesk.SetVoiceOverrides(overrides);
        }

        /// <summary>Called once per broadcast, in publication order, after its log line: the host's chat
        /// delivery. Null for none.</summary>
        public Action<NewsItem> NewsPublished { get; set; }

        /// <summary>Called with each digest that has something to tell, at its scheduled time. Null for
        /// none.</summary>
        public Action<NewsDigest> NewsDigestReady { get; set; }

        /// <summary>The desk; null before the first <see cref="Load"/>.</summary>
        public NewsDesk News { get { return _newsDesk; } }

        /// <summary>Creates the desk from <c>news.json</c> on the first <see cref="Load"/> only. A registry
        /// reload rebuilds the world but leaves the desk as it is: the file is only as fresh as the last
        /// flush, and reading it back would drop every broadcast since.</summary>
        private void LoadNewsOnce()
        {
            if (_newsDesk != null) return;
            _newsDesk = new NewsDesk();
            NewsDoc doc = null;
            try { doc = _store.LoadNews(); }
            catch (Exception ex) { FactionsPlugin.Log.Warn(ex, "news.json could not be read; the news desk starts empty."); }
            _newsDesk.Load(doc, _tuning);
            if (_newsVoiceOverrides != null) _newsDesk.SetVoiceOverrides(_newsVoiceOverrides);
            _newsSavedRevision = _newsDesk.Revision;
            FactionsPlugin.Log.Info("News desk loaded: " + _newsDesk.Ring.Count + " broadcast(s), "
                                    + _newsDesk.Stories.Count + " stor" + (_newsDesk.Stories.Count == 1 ? "y" : "ies")
                                    + ", seq " + _newsDesk.Seq + (doc == null ? " (no news.json)" : "") + ".");
        }

        /// <summary>Copies the world's pending events into the desk's inputs. Called immediately before
        /// each <see cref="FactionEventLog.Drain"/>, which clears them.</summary>
        private void CaptureNewsInputs()
        {
            if (_newsDesk != null && _world != null && _world.PendingEvents.Count > 0)
                _newsInputs.CapturePending(_world);
        }

        /// <summary>One desk step, on the global pass after the lifecycle step. A failure is logged and
        /// skipped: the desk only reads the simulation, so the pass goes on without it.</summary>
        private void StepNews()
        {
            if (_newsDesk == null || _world == null) return;
            IList<NewsItem> published;
            try
            {
                _newsDesk.Trace = DebugNews ? (Action<string>)(line => _log.Write(line)) : null;
                published = _newsDesk.Step(_states, _world, _tuning, _newsInputs);
            }
            catch (Exception ex)
            {
                _newsInputs.Clear();
                FactionsPlugin.Log.Warn(ex, "News desk step failed; skipped.");
                return;
            }
            Action<NewsItem> sink = NewsPublished;
            foreach (NewsItem item in published)
            {
                _log.Write(NewsReport.PublishedLine(item));
                if (sink == null) continue;
                try { sink(item); }
                catch (Exception ex) { FactionsPlugin.Log.Warn(ex, "News delivery for broadcast " + item.Id + " failed."); }
            }
            StepNewsDigest();
        }

        /// <summary>Hands out the digest when one is due. The window is saved first, so a restart right
        /// after it does not send the same digest again.</summary>
        private void StepNewsDigest()
        {
            try
            {
                NewsDigest digest = _newsDesk.TakeDigest(_world.UtcNow);
                if (digest == null) return;
                SaveNewsIfMoved();
                _log.Write(NewsReport.DigestLine(digest));
                Action<NewsDigest> sink = NewsDigestReady;
                if (sink != null && digest.Lines.Count > 0) sink(digest);
            }
            catch (Exception ex) { FactionsPlugin.Log.Warn(ex, "News digest failed; skipped."); }
        }

        /// <summary>Hands the desk a candidate for every shock notice that is news
        /// (<see cref="ShockStories.FromNotice"/>); it is queued on the desk's next step. The engine
        /// produces no notice for a dry shock, so a dry shock never reaches the desk.</summary>
        private void SubmitShockNotices(IList<ShockNotice> notices)
        {
            if (_newsDesk == null || notices == null || notices.Count == 0) return;
            try { ShockStories.Submit(_newsDesk, notices, _states); }
            catch (Exception ex) { FactionsPlugin.Log.Warn(ex, "Shock notices could not be submitted to the news desk; skipped."); }
        }

        /// <summary>Writes <c>news.json</c> when the desk's or the digest's revision moved since the last write. On the
        /// flush cadence, beside <c>central_bank_state.json</c>.</summary>
        private void SaveNewsIfMoved()
        {
            if (_newsDesk == null || (_newsDesk.Revision == _newsSavedRevision
                                      && _newsDesk.Digest.Revision == _newsSavedDigestRevision)) return;
            try
            {
                _store.SaveNews(_newsDesk.ToDoc());
                _newsSavedRevision = _newsDesk.Revision;
                _newsSavedDigestRevision = _newsDesk.Digest.Revision;
            }
            catch (Exception ex) { FactionsPlugin.Log.Warn(ex, "news.json could not be written; retried on the next flush."); }
        }

        /// <summary>Bridge verb <c>factions news</c>.</summary>
        internal string DescribeNews()
        {
            if (_world == null) return "news: no session loaded.";
            return NewsReport.Describe(_newsDesk, _world.UtcNow, _tuning);
        }

        /// <summary>Bridge verb <c>factions news digest</c>.</summary>
        internal string DescribeNewsDigest()
        {
            if (_world == null) return "news: no session loaded.";
            return NewsReport.DescribeDigest(_newsDesk, _world.UtcNow);
        }
    }
}
